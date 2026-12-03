// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Data;

namespace Blueprint.Database.LockFactory
{
    /// <summary>Stores lease ownership and expiry in the shared SQL Server database.</summary>
    internal sealed class SqlDatabaseLock
    {
        private const string CREATE_TABLE = """
            IF OBJECT_ID(N'dbo.blueprint_database_locks', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.blueprint_database_locks
                (
                    [LockKey] nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL PRIMARY KEY,
                    [OwnerToken] uniqueidentifier NOT NULL,
                    [LeaseUntilUTC] datetime2(7) NOT NULL
                );
            END;
            """;
        private const string ACQUIRE = """
            DECLARE @acquired bit = 0;
            UPDATE dbo.blueprint_database_locks
            SET [OwnerToken] = @ownerToken,
                [LeaseUntilUTC] = DATEADD(millisecond, @leaseMilliseconds, SYSUTCDATETIME())
            WHERE [LockKey] = @key AND [LeaseUntilUTC] <= SYSUTCDATETIME();

            IF @@ROWCOUNT = 1
                SET @acquired = 1;
            ELSE IF NOT EXISTS (SELECT 1 FROM dbo.blueprint_database_locks WHERE [LockKey] = @key)
            BEGIN
                BEGIN TRY
                    INSERT dbo.blueprint_database_locks ([LockKey], [OwnerToken], [LeaseUntilUTC])
                    VALUES (@key, @ownerToken, DATEADD(millisecond, @leaseMilliseconds, SYSUTCDATETIME()));
                    SET @acquired = 1;
                END TRY
                BEGIN CATCH
                    IF ERROR_NUMBER() NOT IN (2601, 2627)
                        THROW;
                END CATCH;
            END;

            SELECT @acquired;
            """;
        private const string RENEW = """
            UPDATE dbo.blueprint_database_locks
            SET [LeaseUntilUTC] = DATEADD(millisecond, @leaseMilliseconds, SYSUTCDATETIME())
            WHERE [LockKey] = @key AND [OwnerToken] = @ownerToken AND [LeaseUntilUTC] > SYSUTCDATETIME();
            SELECT CAST(@@ROWCOUNT AS bit);
            """;
        private const string RELEASE = """
            DELETE dbo.blueprint_database_locks
            WHERE [LockKey] = @key AND [OwnerToken] = @ownerToken;
            SELECT CAST(@@ROWCOUNT AS bit);
            """;
        private readonly string fConnectionString;

        /// <summary>Uses the shared database without enlisting standalone commands in application transactions.</summary>
        /// <param name="connectionString">The normalized SQL Server database settings.</param>
        internal SqlDatabaseLock(string connectionString)
        {
            SqlConnectionStringBuilder settings = new SqlConnectionStringBuilder(connectionString) { Enlist = false };
            fConnectionString = settings.ConnectionString;
        }

        /// <summary>Creates the lease table as part of the existing schema synchronization transaction.</summary>
        /// <param name="context">The context used for SQL schema initialization.</param>
        /// <exception cref="SqlException">The lease table could not be initialized.</exception>
        internal static void Initialize(BlueprintDatabaseContext context)
        {
            context.Database.ExecuteSqlRaw(CREATE_TABLE);
        }

        /// <summary>Tries once to insert a lease or take over an expired lease.</summary>
        /// <param name="key">The lock name.</param>
        /// <param name="ownerToken">The new owner's token.</param>
        /// <param name="leaseMilliseconds">The duration of the lease.</param>
        /// <returns>True when this token acquired the lock.</returns>
        /// <exception cref="SqlException">SQL Server rejected the operation.</exception>
        internal Task<bool> TryAcquireAsync(string key, Guid ownerToken, int leaseMilliseconds)
        {
            return ExecuteAsync(ACQUIRE, key, ownerToken, leaseMilliseconds, CancellationToken.None);
        }

        /// <summary>Renews a lease only while its token is still current and unexpired.</summary>
        /// <param name="key">The lock name.</param>
        /// <param name="ownerToken">The token to verify.</param>
        /// <param name="leaseMilliseconds">The renewed duration.</param>
        /// <param name="cancellationToken">A token that cancels the SQL operation.</param>
        /// <returns>True when the token still owns the lease and it was renewed.</returns>
        /// <exception cref="SqlException">SQL Server rejected the operation.</exception>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        internal Task<bool> TryRenewAsync(string key, Guid ownerToken, int leaseMilliseconds, CancellationToken cancellationToken)
        {
            return ExecuteAsync(RENEW, key, ownerToken, leaseMilliseconds, cancellationToken);
        }

        /// <summary>Removes the lease row only if it still has the supplied token.</summary>
        /// <param name="key">The lock name.</param>
        /// <param name="ownerToken">The token to release.</param>
        /// <returns>True when the matching lease was removed.</returns>
        /// <exception cref="SqlException">SQL Server rejected the operation.</exception>
        internal Task<bool> ReleaseAsync(string key, Guid ownerToken)
        {
            return ExecuteAsync(RELEASE, key, ownerToken, null, CancellationToken.None);
        }

        /// <summary>Renews ownership on the protected transaction, keeping the row protected until it commits or rolls back.</summary>
        /// <param name="context">The context executing the protected transaction.</param>
        /// <param name="key">The lock name.</param>
        /// <param name="ownerToken">The token to verify.</param>
        /// <param name="leaseMilliseconds">The renewed duration.</param>
        /// <returns>True when the transaction still owns a valid lease.</returns>
        /// <exception cref="InvalidOperationException">No active SQL transaction was found.</exception>
        /// <exception cref="SqlException">SQL Server rejected the operation.</exception>
        internal static bool TryRenewInTransaction(BlueprintDatabaseContext context, string key, Guid ownerToken, int leaseMilliseconds)
        {
            IDbContextTransaction transaction = context.Database.CurrentTransaction ?? throw new InvalidOperationException("Lock validation requires an active Blueprint transaction.");
            SqlConnection connection = (SqlConnection)context.Database.GetDbConnection();
            using (SqlCommand command = CreateCommand(connection, RENEW, key, ownerToken, leaseMilliseconds))
            {
                command.Transaction = (SqlTransaction)transaction.GetDbTransaction();
                command.CommandTimeout = context.Database.GetCommandTimeout() ?? command.CommandTimeout;
                return command.ExecuteScalar() is true;
            }
        }

        /// <summary>Runs a short autocommit SQL batch on an independent connection.</summary>
        /// <param name="sql">The lease statement.</param>
        /// <param name="key">The lock name.</param>
        /// <param name="ownerToken">The lock owner's token.</param>
        /// <param name="leaseMilliseconds">The requested lease duration, if the statement uses it.</param>
        /// <param name="cancellationToken">A token that cancels the connection or command.</param>
        /// <returns>The success flag returned by SQL Server.</returns>
        /// <exception cref="SqlException">The connection or command failed.</exception>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        private async Task<bool> ExecuteAsync(string sql, string key, Guid ownerToken, int? leaseMilliseconds, CancellationToken cancellationToken)
        {
            using (SqlConnection connection = new SqlConnection(fConnectionString))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                using (SqlCommand command = CreateCommand(connection, sql, key, ownerToken, leaseMilliseconds))
                {
                    return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
                }
            }
        }

        /// <summary>Creates a parameterized command shared by independent and transactional lease operations.</summary>
        /// <param name="connection">The connection where the command will run.</param>
        /// <param name="sql">The lease statement.</param>
        /// <param name="key">The lock name.</param>
        /// <param name="ownerToken">The lock owner's token.</param>
        /// <param name="leaseMilliseconds">The requested lease duration, if the statement uses it.</param>
        /// <returns>The configured SQL Server command.</returns>
        private static SqlCommand CreateCommand(SqlConnection connection, string sql, string key, Guid ownerToken, int? leaseMilliseconds)
        {
            SqlCommand command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.Add("@key", SqlDbType.NVarChar, 255).Value = key;
            command.Parameters.Add("@ownerToken", SqlDbType.UniqueIdentifier).Value = ownerToken;
            if (leaseMilliseconds.HasValue)
            {
                command.Parameters.Add("@leaseMilliseconds", SqlDbType.Int).Value = leaseMilliseconds.Value;
            }
            return command;
        }
    }
}

// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Microsoft.Data.SqlClient;
using System.Data;

namespace Blueprint.Sessions.Stores
{
    /// <summary>
    /// Shares sessions through a dedicated table in an existing SQL Server database.
    /// </summary>
    public sealed class SqlSessionStore : AbstractSessionStore
    {
        private readonly string fConnectionString;
        private readonly string fTable;
        private readonly object fInitializationLock = new object();
        private Task? fInitialization;

        /// <summary>
        /// Selects the database and table. Initialization runs on first use or through InitializeAsync.
        /// </summary>
        /// <param name="sqlConnectionString">Connection string for SQL Server.</param>
        /// <param name="databaseName">Optional database overriding the initial catalog.</param>
        /// <param name="tableName">Unqualified table in dbo. Use a dedicated table for Blueprint sessions.</param>
        /// <exception cref="ArgumentException">The server, database or table name is invalid.</exception>
        public SqlSessionStore(string sqlConnectionString, string? databaseName = null, string tableName = "BlueprintSessions")
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sqlConnectionString);
            ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
            SqlConnectionStringBuilder settings = new SqlConnectionStringBuilder(sqlConnectionString)
            {
                Enlist = false
            };
            if (databaseName != null)
            {
                settings.InitialCatalog = databaseName;
            }

            string catalog = settings.InitialCatalog;
            ArgumentException.ThrowIfNullOrWhiteSpace(catalog, nameof(databaseName));
            if (string.IsNullOrWhiteSpace(settings.DataSource) || !string.IsNullOrEmpty(settings.AttachDBFilename) ||
                catalog.Length > 128 || catalog.Trim() != catalog || catalog.Any(char.IsControl) ||
                new[] { "master", "model", "msdb", "tempdb" }.Contains(catalog, StringComparer.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Specify a SQL Server and a user database without AttachDBFilename.", nameof(sqlConnectionString));
            }

            if (tableName.Length > 128 || tableName.Trim() != tableName || tableName.Any(char.IsControl))
            {
                throw new ArgumentException("Use a trimmed table name of up to 128 characters.", nameof(tableName));
            }

            fConnectionString = settings.ConnectionString;
            fTable = "[dbo].[" + tableName.Replace("]", "]]") + "]";
        }

        /// <summary>
        /// Creates the table and expiration index if absent. Concurrent callers share the initialization task.
        /// </summary>
        /// <param name="cancellationToken">Cancels this caller's wait without interrupting other callers.</param>
        /// <returns>A task that completes after the schema is ready.</returns>
        /// <exception cref="SqlException">The database is unavailable or table creation failed.</exception>
        /// <exception cref="OperationCanceledException">The wait was canceled.</exception>
        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (fInitializationLock)
            {
                if (fInitialization == null || fInitialization.IsFaulted || fInitialization.IsCanceled)
                {
                    fInitialization = CreateTableAsync();
                }
                return fInitialization.WaitAsync(cancellationToken);
            }
        }

        /// <summary>
        /// Reads an active snapshot without extending its deadline.
        /// </summary>
        /// <param name="sector">Registered sector name.</param>
        /// <param name="id">Session ID.</param>
        /// <param name="now">Current UTC time.</param>
        /// <param name="cancellationToken">Cancels the read.</param>
        /// <returns>The stored snapshot or null for a missing or expired record.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        /// <exception cref="SqlException">SQL Server could not complete the operation.</exception>
        protected internal override async Task<Snapshot?> ReadAsync(string sector, string id, DateTime now, CancellationToken cancellationToken)
        {
            await InitializeAsync(cancellationToken).ConfigureAwait(false);
            using (SqlConnection connection = new SqlConnection(fConnectionString))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                using (SqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = $"""
                        SELECT [Data], [Version], [CreatedAtUTC], [LastModifiedUTC], [ExpiresAtUTC]
                        FROM {fTable}
                        WHERE [Sector] = @sector AND [ID] = @id AND [ExpiresAtUTC] > @now;
                        """;
                    command.Parameters.Add("@sector", SqlDbType.NVarChar, 128).Value = sector;
                    command.Parameters.Add("@id", SqlDbType.NVarChar, 256).Value = id;
                    command.Parameters.Add("@now", SqlDbType.DateTime2).Value = now;
                    using (SqlDataReader reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false))
                    {
                        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            return null;
                        }

                        return new Snapshot(reader.GetFieldValue<byte[]>(0), reader.GetGuid(1),
                            DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc),
                            DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc),
                            DateTime.SpecifyKind(reader.GetDateTime(4), DateTimeKind.Utc));
                    }
                }
            }
        }

        /// <summary>
        /// Inserts only for an absent or expired key, or replaces an active matching version.
        /// The check and the write must be atomic, including across provider instances.
        /// </summary>
        /// <param name="sector">Registered sector name.</param>
        /// <param name="id">Session ID.</param>
        /// <param name="expectedVersion">Required version, or null to reserve a new key.</param>
        /// <param name="value">New snapshot whose modification time is the operation's UTC time.</param>
        /// <param name="cancellationToken">Cancels the write.</param>
        /// <returns>False for a collision, or if the expected record is missing, expired or changed.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        /// <exception cref="SqlException">SQL Server could not complete the operation.</exception>
        protected internal override async Task<bool> TrySaveAsync(string sector, string id, Guid? expectedVersion, Snapshot value, CancellationToken cancellationToken)
        {
            // A new reservation may reclaim an expired key. The primary key arbitrates simultaneous inserts.
            string sql = expectedVersion.HasValue
                ? $"""
                    UPDATE {fTable}
                    SET [Data] = @data, [Version] = @version, [LastModifiedUTC] = @now, [ExpiresAtUTC] = @expires
                    WHERE [Sector] = @sector AND [ID] = @id AND [Version] = @expected AND [ExpiresAtUTC] > @now;
                    """
                : $"""
                    UPDATE {fTable}
                    SET [Data] = @data, [Version] = @version, [CreatedAtUTC] = @now, [LastModifiedUTC] = @now, [ExpiresAtUTC] = @expires
                    WHERE [Sector] = @sector AND [ID] = @id AND [ExpiresAtUTC] <= @now;
                    IF @@ROWCOUNT = 1
                    BEGIN
                        SELECT 1;
                        RETURN;
                    END;

                    INSERT INTO {fTable} ([Sector], [ID], [Data], [Version], [CreatedAtUTC], [LastModifiedUTC], [ExpiresAtUTC])
                    VALUES (@sector, @id, @data, @version, @now, @now, @expires);
                    """;
            try
            {
                int count = await ExecuteAsync(sql, sector, id, cancellationToken,
                    new SqlParameter("@expected", SqlDbType.UniqueIdentifier) { Value = expectedVersion.GetValueOrDefault() },
                    new SqlParameter("@version", SqlDbType.UniqueIdentifier) { Value = value.Version },
                    new SqlParameter("@now", SqlDbType.DateTime2) { Value = value.LastModifiedUTC },
                    new SqlParameter("@expires", SqlDbType.DateTime2) { Value = value.ExpiresAtUTC },
                    new SqlParameter("@data", SqlDbType.VarBinary, -1) { Value = value.Data }).ConfigureAwait(false);
                return count == 1;
            }
            catch (SqlException exception) when (!expectedVersion.HasValue && exception.Number is 2601 or 2627)
            {
                return false;
            }
        }

        /// <summary>
        /// Extends an unchanged deadline without changing the data version or modification time.
        /// </summary>
        /// <param name="sector">Registered sector name.</param>
        /// <param name="id">Session ID.</param>
        /// <param name="original">The active snapshot read before the refresh.</param>
        /// <param name="expiresAtUTC">The later UTC deadline.</param>
        /// <param name="cancellationToken">Cancels the renewal.</param>
        /// <returns>True when both the version and the previous deadline matched.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        /// <exception cref="SqlException">SQL Server could not complete the operation.</exception>
        protected internal override async Task<bool> TryRefreshAsync(string sector, string id, Snapshot original, DateTime expiresAtUTC, CancellationToken cancellationToken)
        {
            string sql = $"""
                UPDATE {fTable} SET [ExpiresAtUTC] = @expires
                WHERE [Sector] = @sector AND [ID] = @id AND [Version] = @version AND [ExpiresAtUTC] = @previous;
                """;
            int count = await ExecuteAsync(sql, sector, id, cancellationToken,
                new SqlParameter("@version", SqlDbType.UniqueIdentifier) { Value = original.Version },
                new SqlParameter("@previous", SqlDbType.DateTime2) { Value = original.ExpiresAtUTC },
                new SqlParameter("@expires", SqlDbType.DateTime2) { Value = expiresAtUTC }).ConfigureAwait(false);
            return count == 1;
        }

        /// <summary>
        /// Deletes a session only if its version still matches the caller's snapshot.
        /// </summary>
        /// <param name="sector">Registered sector name.</param>
        /// <param name="id">Session ID.</param>
        /// <param name="version">The expected data version.</param>
        /// <param name="cancellationToken">Cancels deletion.</param>
        /// <returns>True when the requested version was deleted.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        /// <exception cref="SqlException">SQL Server could not complete the operation.</exception>
        protected internal override async Task<bool> TryDeleteAsync(string sector, string id, Guid version, CancellationToken cancellationToken)
        {
            string sql = $"DELETE FROM {fTable} WHERE [Sector] = @sector AND [ID] = @id AND [Version] = @version;";
            int count = await ExecuteAsync(sql, sector, id, cancellationToken,
                new SqlParameter("@version", SqlDbType.UniqueIdentifier) { Value = version }).ConfigureAwait(false);
            return count == 1;
        }

        /// <summary>
        /// Removes expired entries belonging to one registered sector.
        /// </summary>
        /// <param name="sector">Registered sector name.</param>
        /// <param name="now">Inclusive expiration cutoff in UTC.</param>
        /// <param name="cancellationToken">Cancels cleanup.</param>
        /// <returns>The number of deleted records.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        /// <exception cref="SqlException">SQL Server could not complete the operation.</exception>
        protected internal override async Task<int> DeleteExpiredAsync(string sector, DateTime now, CancellationToken cancellationToken)
        {
            const int BATCH_SIZE = 1000;
            string sql = $"DELETE TOP (@batchSize) FROM {fTable} WHERE [Sector] = @sector AND [ExpiresAtUTC] <= @now;";
            int total = 0;
            int count;
            do
            {
                count = await ExecuteAsync(sql, sector, null, cancellationToken,
                    new SqlParameter("@batchSize", SqlDbType.Int) { Value = BATCH_SIZE },
                    new SqlParameter("@now", SqlDbType.DateTime2) { Value = now }).ConfigureAwait(false);
                total += count;
            }
            while (count == BATCH_SIZE);
            return total;
        }

        /// <summary>
        /// Executes a parameterized mutation and reads the affected count regardless of NOCOUNT settings.
        /// </summary>
        /// <param name="sql">Provider-owned SQL ending in a mutation.</param>
        /// <param name="sector">Registered sector name.</param>
        /// <param name="id">Session ID, or null for a sector-wide cleanup.</param>
        /// <param name="cancellationToken">Cancels the database command.</param>
        /// <param name="parameters">Values specific to the operation.</param>
        /// <returns>The number of affected rows.</returns>
        /// <exception cref="SqlException">The command failed.</exception>
        /// <exception cref="OperationCanceledException">The command was canceled.</exception>
        private async Task<int> ExecuteAsync(string sql, string sector, string? id, CancellationToken cancellationToken, params SqlParameter[] parameters)
        {
            await InitializeAsync(cancellationToken).ConfigureAwait(false);
            using (SqlConnection connection = new SqlConnection(fConnectionString))
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                using (SqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = sql + " SELECT @@ROWCOUNT;";
                    command.Parameters.Add("@sector", SqlDbType.NVarChar, 128).Value = sector;
                    if (id != null)
                    {
                        command.Parameters.Add("@id", SqlDbType.NVarChar, 256).Value = id;
                    }
                    command.Parameters.AddRange(parameters);
                    return (int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
                }
            }
        }

        /// <summary>
        /// Installs a case-sensitive composite primary key and a sector-scoped expiration index together.
        /// </summary>
        /// <returns>A task that completes after successful initialization.</returns>
        /// <exception cref="SqlException">The database cannot be reached or the schema could not be created.</exception>
        private async Task CreateTableAsync()
        {
            const int MAX_ATTEMPTS = 3;
            using (SqlConnection connection = new SqlConnection(fConnectionString))
            {
                await connection.OpenAsync().ConfigureAwait(false);
                for (int attempt = 1; ; attempt++)
                {
                    using (SqlTransaction transaction = (SqlTransaction)await connection.BeginTransactionAsync().ConfigureAwait(false))
                    {
                        using (SqlCommand command = connection.CreateCommand())
                        {
                            command.Transaction = transaction;
                            command.Parameters.Add("@table", SqlDbType.NVarChar, 300).Value = fTable;
                            command.CommandText = $"""
                                IF OBJECT_ID(@table, N'U') IS NULL
                                BEGIN
                                    CREATE TABLE {fTable}
                                    (
                                        [Sector] nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
                                        [ID] nvarchar(256) COLLATE Latin1_General_100_BIN2 NOT NULL,
                                        [Data] varbinary(max) NOT NULL,
                                        [Version] uniqueidentifier NOT NULL,
                                        [CreatedAtUTC] datetime2(7) NOT NULL,
                                        [LastModifiedUTC] datetime2(7) NOT NULL,
                                        [ExpiresAtUTC] datetime2(7) NOT NULL,
                                        PRIMARY KEY ([Sector], [ID])
                                    );
                                    CREATE INDEX [IX_Sector_ExpiresAtUTC] ON {fTable} ([Sector], [ExpiresAtUTC]);
                                END;
                                """;
                            try
                            {
                                await command.ExecuteNonQueryAsync().ConfigureAwait(false);
                            }
                            catch (SqlException exception) when (attempt < MAX_ATTEMPTS && exception.Number is 1205 or 2714 or 1913)
                            {
                                // A concurrent startup can create the same objects between the check and DDL.
                                continue;
                            }
                        }
                        await transaction.CommitAsync().ConfigureAwait(false);
                        return;
                    }
                }
            }
        }
    }
}

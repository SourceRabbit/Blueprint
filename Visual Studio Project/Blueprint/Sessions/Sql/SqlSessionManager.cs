// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Microsoft.Data.SqlClient;
using System.Data;

namespace Blueprint.Sessions.Sql
{
    /// <summary>
    /// Stores shared sessions in a dedicated dbo table in an existing SQL Server database.
    /// </summary>
    public sealed class SqlSessionManager : BlueprintSessionManager
    {
        private const int MAX_INITIALIZATION_ATTEMPTS = 3;
        // Split long durations so each DATEADD argument fits in an int.
        private const string DEADLINE_SQL = """
            DECLARE @now datetime2(0) = SYSUTCDATETIME();
            DECLARE @expires datetime2(0) = DATEADD(SECOND, @timeoutSeconds % 86400, DATEADD(DAY, @timeoutSeconds / 86400, @now));
            """;
        private readonly string fConnectionString;
        private readonly string fDatabaseName;
        private readonly string fTableName;
        private readonly string fTable;
        private readonly long fTimeoutSeconds;
        private readonly long fRefreshSeconds;

        /// <summary>
        /// Configures a reusable SQL Server manager. Initialization creates the table if missing.
        /// Fractional timeout and refresh durations round up to whole seconds for SQL operations.
        /// </summary>
        /// <param name="sqlConnectionString">SQL Server connection string.</param>
        /// <param name="databaseName">Optional override for Initial Catalog.</param>
        /// <param name="tableName">Unqualified table name in the dbo schema.</param>
        /// <param name="sessionTimeout">Idle timeout. Defaults to thirty minutes.</param>
        /// <param name="refreshInterval">Minimum interval between read renewals.</param>
        /// <exception cref="ArgumentException">The connection, database or table name is invalid.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The timeout or refresh interval is invalid.</exception>
        public SqlSessionManager(string sqlConnectionString, string? databaseName = null, string tableName = "BlueprintSessions",
            TimeSpan? sessionTimeout = null, TimeSpan? refreshInterval = null)
            : base(sessionTimeout, refreshInterval)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sqlConnectionString);
            SqlConnectionStringBuilder builder = new SqlConnectionStringBuilder(sqlConnectionString)
            {
                Enlist = false
            };
            if (string.IsNullOrWhiteSpace(builder.DataSource) || !string.IsNullOrEmpty(builder.AttachDBFilename))
            {
                throw new ArgumentException("Specify a server without AttachDBFilename.", nameof(sqlConnectionString));
            }

            fDatabaseName = databaseName ?? builder.InitialCatalog;
            ValidateIdentifier(fDatabaseName, nameof(databaseName));
            string[] systemDatabases = ["master", "model", "msdb", "tempdb"];
            if (systemDatabases.Contains(fDatabaseName, StringComparer.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Specify a user database for sessions.", nameof(databaseName));
            }
            ValidateIdentifier(tableName, nameof(tableName));
            builder.InitialCatalog = fDatabaseName;
            fConnectionString = builder.ConnectionString;
            fTimeoutSeconds = GetWholeSeconds(SessionTimeout);
            fRefreshSeconds = GetWholeSeconds(RefreshInterval);
            fTableName = tableName;
            fTable = "[dbo].[" + tableName.Replace("]", "]]") + "]";
        }

        /// <inheritdoc/>
        protected override async Task InitializeStorageAsync()
        {
            string sql = $"""
                DECLARE @objectID int = OBJECT_ID(@table, N'U');
                IF @objectID IS NULL
                BEGIN
                    CREATE TABLE {fTable}
                    (
                        [SessionID] uniqueidentifier NOT NULL PRIMARY KEY,
                        [Data] varbinary(max) NOT NULL,
                        [DataVersion] bigint NOT NULL,
                        [CreatedAtUTC] datetime2(0) NOT NULL,
                        [ExpiresAtUTC] datetime2(0) NOT NULL,
                        INDEX [IX_ExpiresAtUTC] NONCLUSTERED ([ExpiresAtUTC])
                    );
                END
                ELSE IF (SELECT COUNT(*) FROM sys.columns
                         WHERE object_id = @objectID AND is_nullable = 0 AND is_computed = 0
                           AND ((name = N'SessionID' AND system_type_id = TYPE_ID(N'uniqueidentifier'))
                             OR (name = N'Data' AND system_type_id = TYPE_ID(N'varbinary') AND max_length = -1)
                             OR (name = N'DataVersion' AND system_type_id = TYPE_ID(N'bigint'))
                             OR (name IN (N'CreatedAtUTC', N'ExpiresAtUTC') AND system_type_id = TYPE_ID(N'datetime2') AND scale = 0))) <> 5
                     OR NOT EXISTS (SELECT 1 FROM sys.indexes
                                    WHERE object_id = @objectID AND is_primary_key = 1
                                      AND INDEX_COL(@table, index_id, 1) = N'SessionID'
                                      AND INDEX_COL(@table, index_id, 2) IS NULL)
                BEGIN
                    THROW 50001, 'The existing table is incompatible with Blueprint sessions.', 1;
                END;
                """;

            // Another host can create the same table between the metadata check and CREATE TABLE.
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    await ExecuteScalarAsync(sql, CancellationToken.None,
                        new SqlParameter("@table", SqlDbType.NVarChar, 264) { Value = fTable }).ConfigureAwait(false);
                    return;
                }
                catch (SqlException exception) when (attempt < MAX_INITIALIZATION_ATTEMPTS && exception.Number is 2714 or 1205)
                {
                    continue;
                }
            }
        }

        /// <inheritdoc/>
        protected override async Task<(DateTime CreatedAtUTC, DateTime ExpiresAtUTC)?> CreateSessionAsync(
            Guid sessionID, CancellationToken cancellationToken)
        {
            string sql = $"""
                {DEADLINE_SQL}
                INSERT INTO {fTable} ([SessionID], [Data], [DataVersion], [CreatedAtUTC], [ExpiresAtUTC])
                OUTPUT INSERTED.[CreatedAtUTC], INSERTED.[ExpiresAtUTC]
                VALUES (@id, 0x, 0, @now, @expires);
                """;
            try
            {
                return await ReadSessionResultAsync(sql, sessionID, cancellationToken,
                    static reader => (ReadUtc(reader, 0), ReadUtc(reader, 1))).ConfigureAwait(false);
            }
            catch (SqlException exception) when (exception.Number is 2627 or 2601)
            {
                return null;
            }
        }

        /// <inheritdoc/>
        protected override async Task<(byte[] Data, long Version, DateTime CreatedAtUTC, DateTime ExpiresAtUTC)?> LoadSessionAsync(
            Guid sessionID, CancellationToken cancellationToken)
        {
            // Keep normal reads read-only. Re-read only if another request won the renewal race.
            string sql = $"""
                SET NOCOUNT ON;
                {DEADLINE_SQL}
                DECLARE @refreshBefore datetime2(0) = DATEADD(SECOND, -(@refreshSeconds % 86400), DATEADD(DAY, -(@refreshSeconds / 86400), @expires));
                DECLARE @data varbinary(max), @version bigint, @created datetime2(0), @previous datetime2(0);
                SELECT @data = [Data], @version = [DataVersion], @created = [CreatedAtUTC], @previous = [ExpiresAtUTC]
                FROM {fTable}
                WHERE [SessionID] = @id AND [ExpiresAtUTC] > @now;

                IF @previous IS NULL RETURN;
                IF @previous <= @refreshBefore AND @previous < @expires
                BEGIN
                    UPDATE {fTable} SET [ExpiresAtUTC] = @expires
                    WHERE [SessionID] = @id AND [DataVersion] = @version AND [ExpiresAtUTC] = @previous;

                    IF @@ROWCOUNT = 0
                    BEGIN
                        SELECT [Data], [DataVersion], [CreatedAtUTC], [ExpiresAtUTC]
                        FROM {fTable}
                        WHERE [SessionID] = @id AND [ExpiresAtUTC] > @now;
                        RETURN;
                    END;
                    SET @previous = @expires;
                END;
                SELECT @data, @version, @created, @previous;
                """;

            return await ReadSessionResultAsync(sql, sessionID, cancellationToken,
                static reader => (reader.GetFieldValue<byte[]>(0), reader.GetInt64(1), ReadUtc(reader, 2), ReadUtc(reader, 3)),
                new SqlParameter("@refreshSeconds", SqlDbType.BigInt) { Value = fRefreshSeconds }).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        protected override async Task<(long DataVersion, DateTime ExpiresAtUTC)?> CommitSessionAsync(
            Guid sessionID, long expectedVersion, byte[] data, CancellationToken cancellationToken)
        {
            string sql = $"""
                {DEADLINE_SQL}
                UPDATE {fTable}
                SET [Data] = @data, [DataVersion] = [DataVersion] + 1, [ExpiresAtUTC] = @expires
                OUTPUT INSERTED.[DataVersion], INSERTED.[ExpiresAtUTC]
                WHERE [SessionID] = @id AND [DataVersion] = @version AND [ExpiresAtUTC] > @now;
                """;
            return await ReadSessionResultAsync(sql, sessionID, cancellationToken,
                static reader => (reader.GetInt64(0), ReadUtc(reader, 1)),
                new SqlParameter("@version", SqlDbType.BigInt) { Value = expectedVersion },
                new SqlParameter("@data", SqlDbType.VarBinary, -1) { Value = data }).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        protected override async Task<bool> DeleteSessionAsync(Guid sessionID, CancellationToken cancellationToken)
        {
            string sql = $"DELETE FROM {fTable} WHERE [SessionID] = @id; SELECT @@ROWCOUNT;";
            object? deleted = await ExecuteScalarAsync(sql, cancellationToken,
                new SqlParameter("@id", SqlDbType.UniqueIdentifier) { Value = sessionID }).ConfigureAwait(false);
            return deleted is 1;
        }

        /// <inheritdoc/>
        protected override async Task<long> DeleteExpiredSessionsCoreAsync(CancellationToken cancellationToken)
        {
            string sql = $"""
                SET NOCOUNT ON;
                DECLARE @now datetime2(0) = SYSUTCDATETIME();
                DECLARE @total bigint = 0, @deleted int = 1000;
                WHILE @deleted = 1000
                BEGIN
                    DELETE TOP (1000) FROM {fTable} WHERE [ExpiresAtUTC] <= @now;
                    SET @deleted = @@ROWCOUNT;
                    SET @total += @deleted;
                END;
                SELECT @total;
                """;
            object? count = await ExecuteScalarAsync(sql, cancellationToken).ConfigureAwait(false);
            return (long)count!;
        }

        /// <summary>
        /// Executes a session batch and returns its optional scalar result.
        /// </summary>
        /// <param name="sql">Batch with a quoted table identifier and parameterized values.</param>
        /// <param name="cancellationToken">Cancellation for opening and executing the command.</param>
        /// <param name="parameters">Typed SQL values.</param>
        /// <returns>The first value, or null when the batch returned no row.</returns>
        /// <exception cref="SqlException">SQL Server could not complete the operation.</exception>
        private async Task<object?> ExecuteScalarAsync(string sql, CancellationToken cancellationToken, params SqlParameter[] parameters)
        {
            using (SqlConnection connection = new SqlConnection(fConnectionString))
            {
                using (SqlCommand command = new SqlCommand(sql, connection))
                {
                    command.Parameters.AddRange(parameters);
                    await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                    return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Reads the result of a session operation using the SQL Server clock and the configured timeout.
        /// </summary>
        /// <typeparam name="T">Session data or metadata returned by the batch.</typeparam>
        /// <param name="sql">Batch returning at most one row.</param>
        /// <param name="sessionID">Identifier to reserve, load or update.</param>
        /// <param name="cancellationToken">Cancellation of the database operation.</param>
        /// <param name="read">Maps a buffered row to the result.</param>
        /// <param name="parameters">Additional parameters for this operation.</param>
        /// <returns>The returned row or null when the operation found no matching session.</returns>
        /// <exception cref="SqlException">The SQL operation failed.</exception>
        private async Task<T?> ReadSessionResultAsync<T>(string sql, Guid sessionID, CancellationToken cancellationToken,
            Func<SqlDataReader, T> read, params SqlParameter[] parameters) where T : struct
        {
            using (SqlConnection connection = new SqlConnection(fConnectionString))
            {
                using (SqlCommand command = new SqlCommand(sql, connection))
                {
                    command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = sessionID;
                    command.Parameters.Add("@timeoutSeconds", SqlDbType.BigInt).Value = fTimeoutSeconds;
                    command.Parameters.AddRange(parameters);
                    await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                    using (SqlDataReader reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false))
                    {
                        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            return null;
                        }
                        return read(reader);
                    }
                }
            }
        }

        /// <summary>
        /// Rounds up so a positive timeout always spans at least one stored second.
        /// </summary>
        /// <param name="duration">Validated nonnegative interval.</param>
        /// <returns>The interval in whole seconds.</returns>
        private static long GetWholeSeconds(TimeSpan duration)
        {
            return duration == TimeSpan.Zero ? 0 : 1 + (duration.Ticks - 1) / TimeSpan.TicksPerSecond;
        }

        /// <summary>
        /// Marks a datetime2 value returned by the session table as UTC.
        /// </summary>
        /// <param name="reader">Current result row.</param>
        /// <param name="ordinal">Timestamp column index.</param>
        /// <returns>The UTC timestamp without a time zone conversion.</returns>
        private static DateTime ReadUtc(SqlDataReader reader, int ordinal)
        {
            return DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc);
        }

        /// <summary>
        /// Validates a SQL Server identifier before quoting it.
        /// </summary>
        /// <param name="name">Database or table name.</param>
        /// <param name="parameterName">Constructor argument name.</param>
        /// <exception cref="ArgumentException">The name is empty, oversized or contains invalid whitespace.</exception>
        private static void ValidateIdentifier(string name, string parameterName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name, parameterName);
            if (name.Length > 128 || name != name.Trim() || name.Any(char.IsControl))
            {
                throw new ArgumentException("Specify a valid SQL Server identifier of up to 128 characters.", parameterName);
            }
        }

        /// <summary>
        /// Gets the database containing the session table.
        /// </summary>
        public string DatabaseName
        {
            get
            {
                return fDatabaseName;
            }
        }

        /// <summary>
        /// Gets the unqualified session table name.
        /// </summary>
        public string TableName
        {
            get
            {
                return fTableName;
            }
        }
    }
}

// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Microsoft.Data.SqlClient;
using System.Data;

namespace Blueprint.Sessions.Sql
{
    /// <summary>
    /// Creates the session table and validates the schema of an existing table without changing it.
    /// </summary>
    internal static class SqlSessionManagerInitializer
    {
        /// <summary>
        /// Serializes schema initialization across application instances using the same database.
        /// </summary>
        /// <param name="connectionString">The connection string for the session database.</param>
        /// <param name="quotedTable">The validated and quoted table identifier including the dbo schema.</param>
        /// <returns>A task that completes when the session table is ready.</returns>
        /// <exception cref="SqlException">The schema is incompatible or SQL Server could not initialize the table.</exception>
        internal static async Task InitializeAsync(string connectionString, string quotedTable)
        {
            // The transaction owns the lock until the table and expiration index are ready.
            string sql = $"""
                SET XACT_ABORT ON;
                BEGIN TRANSACTION;
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource = N'Blueprint.Sessions.Schema',
                    @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
                IF @result < 0
                    THROW 50000, 'Could not acquire the Blueprint session schema lock.', 1;

                DECLARE @objectID int = OBJECT_ID(@table, N'U');
                IF @objectID IS NULL
                BEGIN
                    CREATE TABLE {quotedTable}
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
                         WHERE object_id = @objectID AND is_nullable = 0 AND is_computed = 0 AND is_identity = 0
                           AND ((name = N'SessionID' AND system_type_id = TYPE_ID(N'uniqueidentifier'))
                             OR (name = N'Data' AND system_type_id = TYPE_ID(N'varbinary') AND max_length = -1)
                             OR (name = N'DataVersion' AND system_type_id = TYPE_ID(N'bigint'))
                             OR (name IN (N'CreatedAtUTC', N'ExpiresAtUTC') AND system_type_id = TYPE_ID(N'datetime2') AND scale = 0))) <> 5
                     OR NOT EXISTS (SELECT 1 FROM sys.indexes
                                    WHERE object_id = @objectID AND is_primary_key = 1 AND is_disabled = 0
                                      AND INDEX_COL(@table, index_id, 1) = N'SessionID'
                                      AND INDEX_COL(@table, index_id, 2) IS NULL)
                BEGIN
                    THROW 50001, 'The existing table is incompatible with Blueprint sessions.', 1;
                END;
                COMMIT TRANSACTION;
                """;

            using (SqlConnection connection = new SqlConnection(connectionString))
            {
                using (SqlCommand command = new SqlCommand(sql, connection))
                {
                    command.Parameters.Add("@table", SqlDbType.NVarChar, 264).Value = quotedTable;
                    await connection.OpenAsync().ConfigureAwait(false);
                    await command.ExecuteNonQueryAsync().ConfigureAwait(false);
                }
            }
        }
    }
}

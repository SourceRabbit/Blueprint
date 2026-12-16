// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Microsoft.Data.SqlClient;

namespace Blueprint.Sessions.Sql.Queries
{
    /// <summary>
    /// Removes expired sessions in batches of up to 1,000 rows.
    /// </summary>
    internal sealed class Query_DeleteExpiredSessions : SqlSessionManagerQuery
    {
        private readonly string fSqlStatement;

        /// <summary>
        /// Builds the cleanup query once for the configured session table.
        /// </summary>
        /// <param name="sqlSessionManager">The manager providing the connection and session table.</param>
        /// <exception cref="ArgumentNullException">The session manager is null.</exception>
        internal Query_DeleteExpiredSessions(SqlSessionManager sqlSessionManager) : base(sqlSessionManager)
        {
            // Use one cutoff for all batches so sessions that expire during this pass wait for the next one.
            fSqlStatement = $"""
                SET NOCOUNT ON;
                DECLARE @now datetime2(0) = SYSUTCDATETIME();
                DECLARE @total bigint = 0, @deleted int = 1000;

                WHILE @deleted = 1000
                BEGIN
                    DELETE TOP (1000) FROM {fMySqlSessionManager.QuotedTableName} WHERE [ExpiresAtUTC] <= @now;
                    SET @deleted = @@ROWCOUNT;
                    SET @total += @deleted;
                END;
                SELECT @total;
                """;
        }

        /// <summary>
        /// Deletes expired sessions from the underlying store.
        /// </summary>
        /// <param name="cancellationToken">Cancels the cleanup operation.</param>
        /// <returns>The number of deleted sessions.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        /// <exception cref="SqlException">SQL Server could not remove expired sessions.</exception>
        internal async Task<long> RunAsync(CancellationToken cancellationToken = default)
        {
            using (SqlConnection connection = GetSqlConnection())
            {
                using (SqlCommand command = new SqlCommand(fSqlStatement, connection))
                {
                    await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

                    object? count = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                    return (long)count!;
                }
            }
        }
    }
}

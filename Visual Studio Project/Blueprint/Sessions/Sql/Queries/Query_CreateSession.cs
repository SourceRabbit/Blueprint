// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Microsoft.Data.SqlClient;
using System.Data;

namespace Blueprint.Sessions.Sql.Queries
{
    /// <summary>
    /// Reserves a new session identifier with empty data and version zero.
    /// </summary>
    internal sealed class Query_CreateSession : SqlSessionManagerQuery
    {
        private readonly string fSqlStatement;

        /// <summary>
        /// Builds the parameterized insert once for the configured session table.
        /// </summary>
        /// <param name="sqlSessionManager">The manager providing the connection, table and idle timeout.</param>
        /// <exception cref="ArgumentNullException">The session manager is null.</exception>
        internal Query_CreateSession(SqlSessionManager sqlSessionManager) : base(sqlSessionManager)
        {
            fSqlStatement = $"""
                {DEADLINE_SQL}
                INSERT INTO {fMySqlSessionManager.QuotedTableName} ([SessionID], [Data], [DataVersion], [CreatedAtUTC], [ExpiresAtUTC])
                OUTPUT INSERTED.[CreatedAtUTC], INSERTED.[ExpiresAtUTC]
                VALUES (@id, 0x, 0, @now, @expires);
                """;
        }

        /// <summary>
        /// Inserts an empty session and reads its timestamps from SQL Server in the same round trip.
        /// </summary>
        /// <param name="sessionID">The new identifier to reserve.</param>
        /// <param name="cancellationToken">Cancels the database operation.</param>
        /// <returns>The stored UTC timestamps, or <see langword="null"/> if the identifier already exists.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        /// <exception cref="SqlException">SQL Server could not insert the session.</exception>
        internal async Task<(DateTime CreatedAtUTC, DateTime ExpiresAtUTC)?> RunAsync(Guid sessionID, CancellationToken cancellationToken = default)
        {
            using (SqlConnection connection = GetSqlConnection())
            {
                using (SqlCommand command = new SqlCommand(fSqlStatement, connection))
                {
                    command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = sessionID;
                    command.Parameters.Add("@timeoutSeconds", SqlDbType.BigInt).Value = fMySqlSessionManager.SessionTimeoutSeconds;
                    await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

                    try
                    {
                        using (SqlDataReader reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false))
                        {
                            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                            {
                                return null;
                            }

                            DateTime createdAtUTC = DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc);
                            DateTime expiresAtUTC = DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc);
                            return (createdAtUTC, expiresAtUTC);
                        }
                    }
                    catch (SqlException exception) when (exception.Number is 2627 or 2601)
                    {
                        // The manager can retry with a new identifier without changing the existing row.
                        return null;
                    }
                }
            }
        }
    }
}

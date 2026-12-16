// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Microsoft.Data.SqlClient;
using System.Data;

namespace Blueprint.Sessions.Sql.Queries
{
    /// <summary>
    /// Deletes a single session by its identifier.
    /// </summary>
    internal sealed class Query_DeleteSession : SqlSessionManagerQuery
    {
        private readonly string fSqlStatement;

        /// <summary>
        /// Builds the parameterized delete once for the configured session table.
        /// </summary>
        /// <param name="sqlSessionManager">The manager providing the connection and session table.</param>
        /// <exception cref="ArgumentNullException">The session manager is null.</exception>
        internal Query_DeleteSession(SqlSessionManager sqlSessionManager) : base(sqlSessionManager)
        {
            fSqlStatement = $"""
                DELETE FROM {fMySqlSessionManager.QuotedTableName} WHERE [SessionID] = @id;
                SELECT @@ROWCOUNT;
                """;
        }

        /// <summary>
        /// Deletes a session by its identifier regardless of its data version.
        /// </summary>
        /// <param name="sessionID">The identifier of the session to delete.</param>
        /// <param name="cancellationToken">Cancels the deletion.</param>
        /// <returns><see langword="true"/> if the provider deleted a session, otherwise <see langword="false"/>.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        /// <exception cref="SqlException">The provider could not delete the session.</exception>
        internal async Task<bool> RunAsync(Guid sessionID, CancellationToken cancellationToken = default)
        {
            using (SqlConnection connection = GetSqlConnection())
            {
                using (SqlCommand command = new SqlCommand(fSqlStatement, connection))
                {
                    command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = sessionID;
                    await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

                    object? deleted = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                    return deleted is 1;
                }
            }
        }
    }
}

// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Microsoft.Data.SqlClient;
using System.Data;

namespace Blueprint.Sessions.Sql.Queries
{
    /// <summary>
    /// Saves the complete session snapshot only if its version still matches.
    /// </summary>
    internal sealed class Query_CommitSession : SqlSessionManagerQuery
    {
        private readonly string fSqlStatement;

        /// <summary>
        /// Builds the conditional update once for the configured session table.
        /// </summary>
        /// <param name="sqlSessionManager">The manager providing the connection and session table settings.</param>
        /// <exception cref="ArgumentNullException">The session manager is null.</exception>
        internal Query_CommitSession(SqlSessionManager sqlSessionManager) : base(sqlSessionManager)
        {
            fSqlStatement = $"""
                {DEADLINE_SQL}
                UPDATE {fMySqlSessionManager.QuotedTableName}
                SET [Data] = @data, [DataVersion] = [DataVersion] + 1, [ExpiresAtUTC] = @expires
                OUTPUT INSERTED.[DataVersion], INSERTED.[ExpiresAtUTC]
                WHERE [SessionID] = @id AND [DataVersion] = @version AND [ExpiresAtUTC] > @now;
                """;
        }

        /// <summary>
        /// Atomically replaces the data, increments the version and renews expiration only when
        /// the session is still active and its stored version matches the expected version.
        /// </summary>
        /// <param name="sessionID">The identifier of the session to update.</param>
        /// <param name="expectedVersion">The version read from storage.</param>
        /// <param name="data">The complete serialized session data.</param>
        /// <param name="cancellationToken">Cancels the update.</param>
        /// <returns>The new version and UTC expiration, or <see langword="null"/> if the session changed, expired or was deleted.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        /// <exception cref="SqlException">The provider could not update the session.</exception>
        internal async Task<(long DataVersion, DateTime ExpiresAtUTC)?> RunAsync(Guid sessionID, long expectedVersion, byte[] data, CancellationToken cancellationToken = default)
        {
            using (SqlConnection connection = GetSqlConnection())
            {
                using (SqlCommand command = new SqlCommand(fSqlStatement, connection))
                {
                    command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = sessionID;
                    command.Parameters.Add("@timeoutSeconds", SqlDbType.BigInt).Value = fMySqlSessionManager.SessionTimeoutSeconds;
                    command.Parameters.Add("@version", SqlDbType.BigInt).Value = expectedVersion;
                    command.Parameters.Add("@data", SqlDbType.VarBinary, -1).Value = data;
                    await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

                    using (SqlDataReader reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false))
                    {
                        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            return null;
                        }

                        long version = reader.GetInt64(0);
                        DateTime expiresAtUTC = DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc);
                        return (version, expiresAtUTC);
                    }
                }
            }
        }
    }
}

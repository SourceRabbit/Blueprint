// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Microsoft.Data.SqlClient;
using System.Data;

namespace Blueprint.Sessions.Sql.Queries
{
    /// <summary>
    /// Reads an active session and renews its expiration without changing the data version.
    /// </summary>
    internal sealed class Query_LoadSession : SqlSessionManagerQuery
    {
        private readonly string fSqlStatement;

        /// <summary>
        /// Builds the parameterized read and conditional renewal for the configured session table.
        /// </summary>
        /// <param name="sqlSessionManager">The manager providing the connection, table and expiration settings.</param>
        /// <exception cref="ArgumentNullException">The session manager is null.</exception>
        internal Query_LoadSession(SqlSessionManager sqlSessionManager) : base(sqlSessionManager)
        {
            fSqlStatement = $"""
                SET NOCOUNT ON;
                {DEADLINE_SQL}
                DECLARE @refreshBefore datetime2(0) = DATEADD(SECOND, -(@refreshSeconds % 86400), DATEADD(DAY, -(@refreshSeconds / 86400), @expires));
                DECLARE @data varbinary(max), @version bigint, @created datetime2(0), @previous datetime2(0);

                SELECT @data = [Data], @version = [DataVersion], @created = [CreatedAtUTC], @previous = [ExpiresAtUTC]
                FROM {fMySqlSessionManager.QuotedTableName}
                WHERE [SessionID] = @id AND [ExpiresAtUTC] > @now;

                IF @previous IS NULL RETURN;
                IF @previous <= @refreshBefore AND @previous < @expires
                BEGIN
                    UPDATE {fMySqlSessionManager.QuotedTableName} SET [ExpiresAtUTC] = @expires
                    WHERE [SessionID] = @id AND [DataVersion] = @version AND [ExpiresAtUTC] = @previous;

                    -- Another request changed, renewed or deleted this session. Read its current state.
                    IF @@ROWCOUNT = 0
                    BEGIN
                        SELECT [Data], [DataVersion], [CreatedAtUTC], [ExpiresAtUTC]
                        FROM {fMySqlSessionManager.QuotedTableName}
                        WHERE [SessionID] = @id AND [ExpiresAtUTC] > @now;
                        RETURN;
                    END;
                    SET @previous = @expires;
                END;
                SELECT @data AS [Data], @version AS [DataVersion], @created AS [CreatedAtUTC], @previous AS [ExpiresAtUTC];
                """;
        }

        /// <summary>
        /// Loads a session and extends its expiration when the refresh interval has elapsed.
        /// </summary>
        /// <param name="sessionID">The identifier of the session to load.</param>
        /// <param name="cancellationToken">Cancels the read and any renewal.</param>
        /// <returns>The data, version and UTC timestamps, or <see langword="null"/> for a missing or expired session.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        /// <exception cref="SqlException">SQL Server could not load or renew the session.</exception>
        internal async Task<(byte[] Data, long Version, DateTime CreatedAtUTC, DateTime ExpiresAtUTC)?> RunAsync(Guid sessionID, CancellationToken cancellationToken = default)
        {
            using (SqlConnection connection = GetSqlConnection())
            {
                using (SqlCommand command = new SqlCommand(fSqlStatement, connection))
                {
                    command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = sessionID;
                    command.Parameters.Add("@timeoutSeconds", SqlDbType.BigInt).Value = fMySqlSessionManager.SessionTimeoutSeconds;
                    command.Parameters.Add("@refreshSeconds", SqlDbType.BigInt).Value = fMySqlSessionManager.RefreshIntervalSeconds;
                    await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

                    using (SqlDataReader reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false))
                    {
                        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            return null;
                        }

                        byte[] data = reader.GetFieldValue<byte[]>(0);
                        long version = reader.GetInt64(1);
                        DateTime createdAtUTC = DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc);
                        DateTime expiresAtUTC = DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc);
                        return (data, version, createdAtUTC, expiresAtUTC);
                    }
                }
            }
        }
    }
}

// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Microsoft.Data.SqlClient;

namespace Blueprint.Sessions.Sql.Queries
{
    /// <summary>
    /// Provides access to the session database for SQL Server session queries.
    /// </summary>
    internal abstract class SqlSessionManagerQuery
    {
        // Split long durations so each DATEADD argument fits in an int.
        protected const string DEADLINE_SQL = """
            DECLARE @now datetime2(0) = SYSUTCDATETIME();
            DECLARE @expires datetime2(0) = DATEADD(SECOND, @timeoutSeconds % 86400, DATEADD(DAY, @timeoutSeconds / 86400, @now));
            """;

        protected readonly SqlSessionManager fMySqlSessionManager;

        /// <summary>
        /// Associates this query with the manager that owns its session table.
        /// </summary>
        /// <param name="sqlSessionManager">The manager that supplies the database connections.</param>
        /// <exception cref="ArgumentNullException">The session manager is null.</exception>
        protected SqlSessionManagerQuery(SqlSessionManager sqlSessionManager)
        {
            ArgumentNullException.ThrowIfNull(sqlSessionManager);
            fMySqlSessionManager = sqlSessionManager;
        }

        /// <summary>
        /// Requests a connection from the session manager for one query execution.
        /// </summary>
        /// <returns>A new, closed connection that the query must open and dispose.</returns>
        protected SqlConnection GetSqlConnection()
        {
            return fMySqlSessionManager.GetSqlConnection();
        }
    }
}

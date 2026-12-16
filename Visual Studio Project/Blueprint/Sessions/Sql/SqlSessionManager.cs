// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Sessions.Sql.Queries;
using Microsoft.Data.SqlClient;
using System.Collections.ObjectModel;
using System.Data;
using System.Security.Cryptography;
using System.Text;

namespace Blueprint.Sessions.Sql
{
    /// <summary>
    /// Stores shared sessions in a dedicated dbo table in an existing SQL Server database.
    /// </summary>
    public sealed class SqlSessionManager : BlueprintSessionManager
    {
        private const byte FORMAT_VERSION = 1;
        private const int MAX_CREATION_ATTEMPTS = 3;
        private static readonly UTF8Encoding fEncoding = new UTF8Encoding(false, true);
        private static readonly TimeSpan fDefaultSessionTimeout = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan fDefaultRefreshInterval = TimeSpan.FromMinutes(5);

        private readonly string fConnectionString;
        private readonly string fDatabaseName;
        private readonly string fTableName;
        private readonly string fTable;
        private readonly long fTimeoutSeconds;
        private readonly long fRefreshSeconds;
        private readonly Query_CreateSession fCreateSessionQuery;
        private readonly Query_LoadSession fLoadSessionQuery;
        private readonly Query_CommitSession fCommitSessionQuery;
        private readonly Query_DeleteSession fDeleteSessionQuery;
        private readonly Query_DeleteExpiredSessions fDeleteExpiredSessionsQuery;

        /// <summary>
        /// Configures a reusable SQL Server manager. Initialization creates the table if missing.
        /// Fractional timeout and refresh durations round up to whole seconds for SQL operations.
        /// </summary>
        /// <param name="sqlConnectionString">SQL Server connection string.</param>
        /// <param name="databaseName">Optional override for Initial Catalog.</param>
        /// <param name="tableName">Unqualified table name in the dbo schema.</param>
        /// <param name="sessionTimeout">Idle timeout. Defaults to thirty minutes.</param>
        /// <param name="refreshInterval">Minimum interval between read renewals. Defaults to five minutes, or zero for timeouts of five minutes or less.</param>
        /// <exception cref="ArgumentException">The connection, database or table name is invalid.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The timeout or refresh interval is invalid.</exception>
        public SqlSessionManager(string sqlConnectionString, string? databaseName = null, string tableName = "BlueprintSessions", TimeSpan? sessionTimeout = null, TimeSpan? refreshInterval = null) : base(sessionTimeout ?? fDefaultSessionTimeout, refreshInterval ?? GetDefaultRefreshInterval(sessionTimeout))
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

            string[] systemDatabases = new string[] { "master", "model", "msdb", "tempdb" };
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

            // Initialize Queries
            fCreateSessionQuery = new Query_CreateSession(this);
            fLoadSessionQuery = new Query_LoadSession(this);
            fCommitSessionQuery = new Query_CommitSession(this);
            fDeleteSessionQuery = new Query_DeleteSession(this);
            fDeleteExpiredSessionsQuery = new Query_DeleteExpiredSessions(this);
        }

        /// <summary>
        /// Creates a connection to the configured session database.
        /// </summary>
        /// <returns>A new, closed connection that the caller must open and dispose.</returns>
        internal SqlConnection GetSqlConnection()
        {
            return new SqlConnection(fConnectionString);
        }

        /// <summary>
        /// Prepares the provider's session store for use by this manager.
        /// </summary>
        /// <returns>A task that completes when storage is ready.</returns>
        /// <exception cref="SqlException">Storage initialization failed.</exception>
        protected override Task InitializeStorageAsync()
        {
            return SqlSessionManagerInitializer.InitializeAsync(fConnectionString, fTable);
        }

        /// <summary>
        /// Inserts an empty session, retrying only when the generated identifier is already in use.
        /// </summary>
        /// <param name="cancellationToken">Cancels this request without canceling shared initialization.</param>
        /// <returns>A new session with the timestamps assigned by SQL Server.</returns>
        /// <exception cref="ObjectDisposedException">The manager has been disposed.</exception>
        /// <exception cref="OperationCanceledException">The request was canceled.</exception>
        /// <exception cref="InvalidOperationException">No unique identifier could be reserved.</exception>
        /// <exception cref="SqlException">SQL Server could not create the session.</exception>
        public override async Task<BlueprintSession> StartSessionAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await InitializeAsync().WaitAsync(cancellationToken).ConfigureAwait(false);

            for (int attempt = 0; attempt < MAX_CREATION_ATTEMPTS; attempt++)
            {
                Guid sessionID = new Guid(RandomNumberGenerator.GetBytes(16));
                if (sessionID == Guid.Empty)
                {
                    continue;
                }

                (DateTime CreatedAtUTC, DateTime ExpiresAtUTC)? created = await fCreateSessionQuery.RunAsync(sessionID, cancellationToken).ConfigureAwait(false);
                if (created.HasValue)
                {
                    return CreateWorkingCopy(sessionID, created.Value.CreatedAtUTC, created.Value.ExpiresAtUTC, true, 0, ReadOnlyDictionary<string, object>.Empty);
                }
            }

            throw new InvalidOperationException("Could not reserve a unique session identifier.");
        }

        /// <summary>
        /// Loads a live session and renews its expiration when due. Missing or expired sessions receive a new ID.
        /// </summary>
        /// <param name="sessionID">The identifier previously issued to the host.</param>
        /// <param name="cancellationToken">Cancels this request without canceling shared initialization.</param>
        /// <returns>The resumed session or a new empty session.</returns>
        /// <exception cref="ObjectDisposedException">The manager has been disposed.</exception>
        /// <exception cref="OperationCanceledException">The request was canceled.</exception>
        /// <exception cref="InvalidOperationException">No unique identifier could be reserved.</exception>
        /// <exception cref="InvalidDataException">The stored session data is invalid.</exception>
        /// <exception cref="SqlException">SQL Server could not open the session.</exception>
        public override async Task<BlueprintSession> StartSessionAsync(Guid sessionID, CancellationToken cancellationToken = default)
        {
            if (sessionID != Guid.Empty)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await InitializeAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
                (byte[] Data, long Version, DateTime CreatedAtUTC, DateTime ExpiresAtUTC)? loaded = await fLoadSessionQuery.RunAsync(sessionID, cancellationToken).ConfigureAwait(false);
                if (loaded.HasValue)
                {
                    return CreateWorkingCopy(sessionID, loaded.Value.CreatedAtUTC, loaded.Value.ExpiresAtUTC, false, loaded.Value.Version, Deserialize(loaded.Value.Data));
                }
            }

            return await StartSessionAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Saves pending edits using a version-checked SQL update.
        /// </summary>
        /// <param name="session">The working copy opened by this manager.</param>
        /// <param name="cancellationToken">Cancels the write.</param>
        /// <returns>A task that completes after the session reflects the confirmed version and expiration.</returns>
        /// <exception cref="ArgumentNullException">The session is null.</exception>
        /// <exception cref="ArgumentException">Another manager opened the working copy.</exception>
        /// <exception cref="ObjectDisposedException">The manager or session has been disposed.</exception>
        /// <exception cref="InvalidOperationException">A commit is already in progress.</exception>
        /// <exception cref="OperationCanceledException">The write was canceled.</exception>
        /// <exception cref="DBConcurrencyException">The stored session changed, expired or was deleted.</exception>
        /// <exception cref="EncoderFallbackException">A string contains invalid UTF-16.</exception>
        /// <exception cref="SqlException">SQL Server could not save the session.</exception>
        public override Task CommitSessionAsync(BlueprintSession session, CancellationToken cancellationToken = default)
        {
            return CommitChangesAsync(session, SaveSnapshotAsync, cancellationToken);
        }

        /// <summary>
        /// Deletes the stored session regardless of its version.
        /// </summary>
        /// <param name="sessionID">The identifier of the session to delete.</param>
        /// <param name="cancellationToken">Cancels the deletion.</param>
        /// <returns>True when SQL Server deleted a row, otherwise false.</returns>
        /// <exception cref="ObjectDisposedException">The manager has been disposed.</exception>
        /// <exception cref="OperationCanceledException">The deletion was canceled.</exception>
        /// <exception cref="SqlException">SQL Server could not delete the session.</exception>
        public override async Task<bool> DestroySessionAsync(Guid sessionID, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await InitializeAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            return sessionID != Guid.Empty && await fDeleteSessionQuery.RunAsync(sessionID, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Replaces the payload only if the stored row is live and still has the expected version.
        /// </summary>
        /// <param name="sessionID">The identifier of the session to update.</param>
        /// <param name="expectedVersion">The version read or last committed by this working copy.</param>
        /// <param name="values">Values to publish together.</param>
        /// <param name="cancellationToken">Cancels the write.</param>
        /// <returns>The new version and expiration confirmed by SQL Server.</returns>
        /// <exception cref="DBConcurrencyException">The stored session changed, expired or was deleted.</exception>
        /// <exception cref="OperationCanceledException">The write was canceled.</exception>
        /// <exception cref="EncoderFallbackException">A string contains invalid UTF-16.</exception>
        /// <exception cref="SqlException">SQL Server could not save the session.</exception>
        private async Task<(long DataVersion, DateTime ExpiresAtUTC)> SaveSnapshotAsync(Guid sessionID, long expectedVersion, IReadOnlyDictionary<string, object> values, CancellationToken cancellationToken)
        {
            byte[] data = Serialize(values);
            (long DataVersion, DateTime ExpiresAtUTC)? committed = await fCommitSessionQuery.RunAsync(sessionID, expectedVersion, data, cancellationToken).ConfigureAwait(false);
            if (!committed.HasValue)
            {
                throw new DBConcurrencyException("The session changed, expired or was destroyed. Reload before applying further changes.");
            }

            return committed.Value;
        }

        /// <summary>
        /// Deletes expired sessions from the underlying store.
        /// </summary>
        /// <param name="cancellationToken">Cancels the cleanup operation.</param>
        /// <returns>The number of deleted sessions.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        /// <exception cref="SqlException">SQL Server could not remove expired sessions.</exception>
        protected override Task<long> DeleteExpiredSessionsCoreAsync(CancellationToken cancellationToken)
        {
            return fDeleteExpiredSessionsQuery.RunAsync(cancellationToken);
        }

        /// <summary>
        /// Encodes the format version followed by key, type and value records.
        /// </summary>
        /// <param name="values">Values from the working copy.</param>
        /// <returns>Binary data, or an empty array for an empty session.</returns>
        /// <exception cref="InvalidDataException">A value has no supported encoding.</exception>
        /// <exception cref="EncoderFallbackException">A string contains invalid UTF-16.</exception>
        private static byte[] Serialize(IReadOnlyDictionary<string, object> values)
        {
            if (values.Count == 0)
            {
                return Array.Empty<byte>();
            }

            using (MemoryStream stream = new MemoryStream())
            {
                using (BinaryWriter writer = new BinaryWriter(stream, fEncoding, leaveOpen: true))
                {
                    writer.Write(FORMAT_VERSION);
                    foreach (KeyValuePair<string, object> pair in values)
                    {
                        writer.Write(pair.Key);
                        switch (pair.Value)
                        {
                            case string text:
                                writer.Write((byte)TypeCode.String);
                                writer.Write(text);
                                break;
                            case int number:
                                writer.Write((byte)TypeCode.Int32);
                                writer.Write(number);
                                break;
                            case long largeNumber:
                                writer.Write((byte)TypeCode.Int64);
                                writer.Write(largeNumber);
                                break;
                            case bool flag:
                                writer.Write((byte)TypeCode.Boolean);
                                writer.Write(flag);
                                break;
                            case decimal amount:
                                writer.Write((byte)TypeCode.Decimal);
                                writer.Write(amount);
                                break;
                            default:
                                throw new InvalidDataException("Unsupported session value type.");
                        }
                    }
                }
                return stream.ToArray();
            }
        }

        /// <summary>
        /// Restores exact types and rejects invalid records before returning the working copy.
        /// </summary>
        /// <param name="data">Payload returned by the provider.</param>
        /// <returns>Case-sensitive session values.</returns>
        /// <exception cref="InvalidDataException">The format or contents are invalid.</exception>
        private static IReadOnlyDictionary<string, object> Deserialize(byte[] data)
        {
            if (data.Length == 0)
            {
                return ReadOnlyDictionary<string, object>.Empty;
            }

            Dictionary<string, object> values = new Dictionary<string, object>(StringComparer.Ordinal);
            try
            {
                using (MemoryStream stream = new MemoryStream(data, writable: false))
                {
                    using (BinaryReader reader = new BinaryReader(stream, fEncoding))
                    {
                        if (reader.ReadByte() != FORMAT_VERSION)
                        {
                            throw new InvalidDataException("Unsupported session format.");
                        }
                        while (stream.Position < stream.Length)
                        {
                            string key = reader.ReadString();
                            object value;
                            switch ((TypeCode)reader.ReadByte())
                            {
                                case TypeCode.String:
                                    value = reader.ReadString();
                                    break;
                                case TypeCode.Int32:
                                    value = reader.ReadInt32();
                                    break;
                                case TypeCode.Int64:
                                    value = reader.ReadInt64();
                                    break;
                                case TypeCode.Boolean:
                                    byte flag = reader.ReadByte();
                                    if (flag > 1)
                                    {
                                        throw new InvalidDataException("Invalid Boolean value.");
                                    }
                                    value = flag == 1;
                                    break;
                                case TypeCode.Decimal:
                                    value = reader.ReadDecimal();
                                    break;
                                default:
                                    throw new InvalidDataException("Unknown session value type.");
                            }
                            if (string.IsNullOrWhiteSpace(key) || !values.TryAdd(key, value))
                            {
                                throw new InvalidDataException("Missing or duplicate session key.");
                            }
                        }
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or FormatException or ArgumentException)
            {
                throw new InvalidDataException("Invalid session payload.", exception);
            }
            return values;
        }

        /// <summary>
        /// Allows renewal on each read when the normal refresh interval would outlast the session.
        /// </summary>
        /// <param name="sessionTimeout">The specified timeout, or null for the default timeout.</param>
        /// <returns>The interval to use when the caller did not specify one.</returns>
        private static TimeSpan GetDefaultRefreshInterval(TimeSpan? sessionTimeout)
        {
            return (sessionTimeout ?? fDefaultSessionTimeout) <= fDefaultRefreshInterval ? TimeSpan.Zero : fDefaultRefreshInterval;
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
        /// The validated session table name with the schema and identifier quoting for SQL statements.
        /// </summary>
        internal string QuotedTableName
        {
            get
            {
                return fTable;
            }
        }

        /// <summary>
        /// The idle timeout rounded up to whole seconds for SQL Server.
        /// </summary>
        internal long SessionTimeoutSeconds
        {
            get
            {
                return fTimeoutSeconds;
            }
        }

        /// <summary>
        /// The minimum time between read renewals, rounded up to whole seconds for SQL Server.
        /// </summary>
        internal long RefreshIntervalSeconds
        {
            get
            {
                return fRefreshSeconds;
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

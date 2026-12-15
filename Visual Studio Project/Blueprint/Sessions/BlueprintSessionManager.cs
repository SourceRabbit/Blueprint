// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using System.Collections.ObjectModel;
using System.Data;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Blueprint.Sessions
{
    /// <summary>
    /// Creates independent session scopes over a shared store. The host owns the session ID between calls.
    /// </summary>
    public abstract class BlueprintSessionManager : IDisposable
    {
        private const byte FORMAT_VERSION = 1;
        private const int MAX_CREATION_ATTEMPTS = 3;
        private static readonly UTF8Encoding fEncoding = new UTF8Encoding(false, true);
        private static readonly TimeSpan fCleanupInterval = TimeSpan.FromSeconds(30);
        private readonly TimeSpan fSessionTimeout;
        private readonly TimeSpan fRefreshInterval;
        private readonly CancellationTokenSource fCleanupStop = new CancellationTokenSource();
        private readonly object fInitializationLock = new object();
        private Task? fInitialization;
        private Thread? fCleanupThread;
        // Working copies check disposal before committing outside the initialization lock.
        private volatile bool fDisposed;

        /// <summary>
        /// Configures the idle deadline and minimum time between read renewals.
        /// </summary>
        /// <param name="sessionTimeout">Idle timeout. Defaults to 30 minutes.</param>
        /// <param name="refreshInterval">Defaults to five minutes, or zero for timeouts of five minutes or less.</param>
        /// <exception cref="ArgumentOutOfRangeException">The timeout or refresh interval is invalid.</exception>
        protected BlueprintSessionManager(TimeSpan? sessionTimeout = null, TimeSpan? refreshInterval = null)
        {
            fSessionTimeout = sessionTimeout ?? TimeSpan.FromMinutes(30);
            TimeSpan defaultInterval = TimeSpan.FromMinutes(5);
            fRefreshInterval = refreshInterval ?? (fSessionTimeout > defaultInterval ? defaultInterval : TimeSpan.Zero);

            if (fSessionTimeout <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(sessionTimeout));
            }
            if (fRefreshInterval < TimeSpan.Zero || fRefreshInterval >= fSessionTimeout)
            {
                throw new ArgumentOutOfRangeException(nameof(refreshInterval));
            }
        }

        /// <summary>
        /// Shares one initialization attempt across callers and starts cleanup once storage is ready.
        /// Failed attempts can be retried.
        /// </summary>
        /// <param name="cancellationToken">Cancels this caller's wait without canceling other callers.</param>
        /// <returns>A task that completes when storage and the cleanup thread are ready.</returns>
        /// <exception cref="ObjectDisposedException">The session manager has been disposed.</exception>
        /// <exception cref="OperationCanceledException">The caller canceled the wait.</exception>
        /// <exception cref="System.Data.Common.DbException">The provider could not initialize storage.</exception>
        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (fInitializationLock)
            {
                ObjectDisposedException.ThrowIf(fDisposed, this);
                if (fInitialization == null || fInitialization.IsCanceled || fInitialization.IsFaulted)
                {
                    fInitialization = InitializeManagerAsync();
                }
                return fInitialization.WaitAsync(cancellationToken);
            }
        }

        /// <summary>
        /// Reserves an empty session with a new random identifier.
        /// </summary>
        /// <param name="cancellationToken">Cancellation of the operation.</param>
        /// <returns>A disposable working copy of the new session.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        /// <exception cref="InvalidOperationException">No unique identifier could be reserved.</exception>
        /// <exception cref="ObjectDisposedException">The session manager has been disposed.</exception>
        /// <exception cref="System.Data.Common.DbException">Storage failed.</exception>
        public Task<BlueprintSession> SessionStartAsync(CancellationToken cancellationToken = default)
        {
            return SessionStartAsync(null, cancellationToken);
        }

        /// <summary>
        /// Opens a working copy. An unrecognized client identifier is never reused for creation.
        /// </summary>
        /// <param name="sessionID">Previously issued identifier, or null for a new session.</param>
        /// <param name="cancellationToken">Cancellation of the operation.</param>
        /// <returns>The resumed or newly reserved session.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        /// <exception cref="InvalidOperationException">No unique identifier could be reserved.</exception>
        /// <exception cref="InvalidDataException">The stored payload is invalid.</exception>
        /// <exception cref="ObjectDisposedException">The session manager has been disposed.</exception>
        /// <exception cref="System.Data.Common.DbException">Storage failed.</exception>
        public async Task<BlueprintSession> SessionStartAsync(string? sessionID, CancellationToken cancellationToken = default)
        {
            await InitializeAsync(cancellationToken).ConfigureAwait(false);
            if (sessionID?.Length == 36 && Guid.TryParseExact(sessionID, "D", out Guid id) && id != Guid.Empty)
            {
                (byte[] Data, long Version, DateTime CreatedAtUTC, DateTime ExpiresAtUTC)? loaded =
                    await LoadSessionAsync(id, cancellationToken).ConfigureAwait(false);
                if (loaded.HasValue)
                {
                    return new BlueprintSession(id.ToString("D"), loaded.Value.CreatedAtUTC, loaded.Value.ExpiresAtUTC,
                        false, loaded.Value.Version, Deserialize(loaded.Value.Data), CommitAsync);
                }
            }

            for (int attempt = 0; attempt < MAX_CREATION_ATTEMPTS; attempt++)
            {
                Guid candidate = GenerateSessionID();
                (DateTime CreatedAtUTC, DateTime ExpiresAtUTC)? created =
                    await CreateSessionAsync(candidate, cancellationToken).ConfigureAwait(false);
                if (created.HasValue)
                {
                    return new BlueprintSession(candidate.ToString("D"), created.Value.CreatedAtUTC, created.Value.ExpiresAtUTC, true, 0,
                        ReadOnlyDictionary<string, object>.Empty, CommitAsync);
                }
            }
            throw new InvalidOperationException("Could not reserve a unique session identifier.");
        }

        /// <summary>
        /// Revokes the identifier. Older working copies can no longer commit.
        /// </summary>
        /// <param name="sessionID">Identifier to revoke.</param>
        /// <param name="cancellationToken">Cancellation of the operation.</param>
        /// <returns>False for malformed or missing identifiers, otherwise the deletion result.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        /// <exception cref="ObjectDisposedException">The session manager has been disposed.</exception>
        /// <exception cref="System.Data.Common.DbException">Storage failed.</exception>
        public async Task<bool> SessionDestroyAsync(string sessionID, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(fDisposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (sessionID?.Length != 36 || !Guid.TryParseExact(sessionID, "D", out Guid id) || id == Guid.Empty)
            {
                return false;
            }
            await InitializeAsync(cancellationToken).ConfigureAwait(false);
            return await DeleteSessionAsync(id, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Removes sessions whose deadline has been reached.
        /// </summary>
        /// <param name="cancellationToken">Cancellation of the operation.</param>
        /// <returns>The number of deleted records.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        /// <exception cref="ObjectDisposedException">The session manager has been disposed.</exception>
        /// <exception cref="System.Data.Common.DbException">Storage failed.</exception>
        internal async Task<long> DeleteExpiredSessionsAsync(CancellationToken cancellationToken = default)
        {
            await InitializeAsync(cancellationToken).ConfigureAwait(false);
            return await DeleteExpiredSessionsCoreAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Stops cleanup, cancels any current pass and waits for the background thread to exit.
        /// </summary>
        public void Dispose()
        {
            Thread? thread;
            lock (fInitializationLock)
            {
                if (fDisposed)
                {
                    return;
                }
                fDisposed = true;
                thread = fCleanupThread;
            }

            try
            {
                fCleanupStop.Cancel();
            }
            finally
            {
                if (thread != null && thread != Thread.CurrentThread)
                {
                    thread.Join();
                }
                fCleanupStop.Dispose();
            }
        }

        /// <summary>
        /// Prepares the provider's storage. Concurrent managers must be able to initialize the same store.
        /// </summary>
        /// <returns>A task that completes when the store is ready.</returns>
        /// <exception cref="System.Data.Common.DbException">Storage initialization failed.</exception>
        protected abstract Task InitializeStorageAsync();

        /// <summary>
        /// Atomically inserts an empty payload at version zero. Never overwrite another session.
        /// </summary>
        /// <param name="sessionID">New random identifier.</param>
        /// <param name="cancellationToken">Cancellation of the insert.</param>
        /// <returns>Creation and expiration from the storage clock, or null for a duplicate identifier.</returns>
        protected abstract Task<(DateTime CreatedAtUTC, DateTime ExpiresAtUTC)?> CreateSessionAsync(
            Guid sessionID, CancellationToken cancellationToken);

        /// <summary>
        /// Checks expiration using the storage clock and renews after RefreshInterval in the same call.
        /// A renewal must preserve the data version and never shorten the deadline.
        /// </summary>
        /// <param name="sessionID">Identifier to look up.</param>
        /// <param name="cancellationToken">Cancellation of the read.</param>
        /// <returns>Payload, version, creation and effective expiration in UTC, or null for an absent or expired session.</returns>
        protected abstract Task<(byte[] Data, long Version, DateTime CreatedAtUTC, DateTime ExpiresAtUTC)?> LoadSessionAsync(
            Guid sessionID, CancellationToken cancellationToken);

        /// <summary>
        /// Atomically updates only a matching, unexpired row and advances its version. Never insert on a miss.
        /// </summary>
        /// <param name="sessionID">Identifier to update.</param>
        /// <param name="expectedVersion">Required stored version.</param>
        /// <param name="data">Complete, opaque payload.</param>
        /// <param name="cancellationToken">Cancellation of the write.</param>
        /// <returns>The stored version and UTC deadline, or null when the row changed, expired or was deleted.</returns>
        protected abstract Task<(long DataVersion, DateTime ExpiresAtUTC)?> CommitSessionAsync(
            Guid sessionID, long expectedVersion, byte[] data, CancellationToken cancellationToken);

        /// <summary>
        /// Deletes a row by identifier regardless of its version.
        /// </summary>
        /// <param name="sessionID">Identifier to delete.</param>
        /// <param name="cancellationToken">Cancellation of the deletion.</param>
        /// <returns>True if the row existed.</returns>
        protected abstract Task<bool> DeleteSessionAsync(Guid sessionID, CancellationToken cancellationToken);

        /// <summary>
        /// Deletes rows that reached their deadline according to the storage clock.
        /// </summary>
        /// <param name="cancellationToken">Cancellation of the cleanup.</param>
        /// <returns>Number of deleted rows.</returns>
        protected abstract Task<long> DeleteExpiredSessionsCoreAsync(CancellationToken cancellationToken);

        /// <summary>
        /// Prepares storage before starting the manager's single cleanup thread.
        /// </summary>
        /// <returns>The shared initialization attempt.</returns>
        /// <exception cref="ObjectDisposedException">Shutdown began while storage was initializing.</exception>
        /// <exception cref="System.Data.Common.DbException">Storage initialization failed.</exception>
        private async Task InitializeManagerAsync()
        {
            await InitializeStorageAsync().ConfigureAwait(false);
            lock (fInitializationLock)
            {
                ObjectDisposedException.ThrowIf(fDisposed, this);
                Thread thread = new Thread(CleanupLoop)
                {
                    IsBackground = true,
                    Name = "Blueprint session cleanup"
                };
                // Lazy initialization can run inside a request. Do not retain its execution context.
                thread.UnsafeStart();
                fCleanupThread = thread;
            }
        }

        /// <summary>
        /// Waits between passes and serializes asynchronous cleanup on the dedicated background thread.
        /// </summary>
        private void CleanupLoop()
        {
            CancellationToken stop = fCleanupStop.Token;
            while (!stop.IsCancellationRequested && !stop.WaitHandle.WaitOne(fCleanupInterval))
            {
                try
                {
                    // Only this dedicated thread waits for SQL. The next delay starts after completion.
                    DeleteExpiredSessionsAsync(stop).GetAwaiter().GetResult();
                }
                catch (Exception exception)
                {
                    if (stop.IsCancellationRequested)
                    {
                        return;
                    }
                    Trace.TraceError("Session cleanup failed. The next pass will retry. {0}", exception);
                }
            }
        }

        /// <summary>
        /// Connects the working copy's commit delegate to the provider's conditional write.
        /// </summary>
        /// <param name="sessionID">Session identifier issued by this manager.</param>
        /// <param name="expectedVersion">Version observed by the caller.</param>
        /// <param name="values">Values to publish together.</param>
        /// <param name="cancellationToken">Cancellation of the write.</param>
        /// <returns>The next version and renewed deadline.</returns>
        /// <exception cref="DBConcurrencyException">The row changed, expired or was deleted.</exception>
        /// <exception cref="OperationCanceledException">The write was canceled.</exception>
        private async Task<(long DataVersion, DateTime ExpiresAtUTC)> CommitAsync(string sessionID, long expectedVersion,
            IReadOnlyDictionary<string, object> values, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(fDisposed, this);
            byte[] data = Serialize(values);
            (long DataVersion, DateTime ExpiresAtUTC)? committed =
                await CommitSessionAsync(Guid.ParseExact(sessionID, "D"), expectedVersion, data, cancellationToken).ConfigureAwait(false);
            if (!committed.HasValue)
            {
                throw new DBConcurrencyException("The session changed, expired or was destroyed. Reload before applying further changes.");
            }
            return committed.Value;
        }

        /// <summary>
        /// Generates a random identifier that fits a SQL Server uniqueidentifier.
        /// </summary>
        /// <returns>A new identifier with 128 random bits.</returns>
        private static Guid GenerateSessionID()
        {
            return new Guid(RandomNumberGenerator.GetBytes(16));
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
        /// Fixed thirty-second delay before the first cleanup and between completed passes.
        /// </summary>
        public TimeSpan CleanupInterval
        {
            get
            {
                return fCleanupInterval;
            }
        }

        /// <summary>
        /// Idle lifetime granted on creation, renewal and successful writes.
        /// </summary>
        public TimeSpan SessionTimeout
        {
            get
            {
                return fSessionTimeout;
            }
        }

        /// <summary>
        /// Minimum time between read renewals. Zero allows renewal on every read.
        /// </summary>
        public TimeSpan RefreshInterval
        {
            get
            {
                return fRefreshInterval;
            }
        }
    }
}

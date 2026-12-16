// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using System.Diagnostics;

namespace Blueprint.Sessions
{
    /// <summary>
    /// Creates independent session scopes over a shared store. The host owns the session ID between calls.
    /// </summary>
    public abstract class BlueprintSessionManager : IDisposable
    {
        private readonly TimeSpan fSessionTimeout;
        private readonly TimeSpan fRefreshInterval;
        private readonly TimeSpan fCleanupInterval = TimeSpan.FromSeconds(30);
        private readonly CancellationTokenSource fCleanupCancellationTokenSource;
        private readonly object fCleanupLock = new object();
        private Task? fInitializationTask;
        private Task? fCleanupTask;
        private bool fDisposed;

        /// <summary>
        /// Initializes the session manager with the specified idle timeout and refresh interval.
        /// </summary>
        /// <param name="sessionTimeout">The maximum time a session can remain idle before it expires.</param>
        /// <param name="refreshInterval">The minimum time between renewals triggered by reads. Use <see cref="TimeSpan.Zero"/> to allow renewal on every read.</param>
        /// <exception cref="ArgumentOutOfRangeException">
        /// <paramref name="sessionTimeout"/> is zero or negative, or <paramref name="refreshInterval"/> is negative
        /// or greater than or equal to <paramref name="sessionTimeout"/>.
        /// </exception>
        public BlueprintSessionManager(TimeSpan sessionTimeout, TimeSpan refreshInterval)
        {
            fSessionTimeout = sessionTimeout;
            fRefreshInterval = refreshInterval;

            if (fSessionTimeout <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(sessionTimeout));
            }
            if (fRefreshInterval < TimeSpan.Zero || fRefreshInterval >= fSessionTimeout)
            {
                throw new ArgumentOutOfRangeException(nameof(refreshInterval));
            }

            fCleanupCancellationTokenSource = new CancellationTokenSource();
        }

        /// <summary>
        /// Initializes the session store and starts cleanup once. Concurrent callers share the
        /// same attempt. A later call can retry if initialization fails.
        /// </summary>
        /// <returns>A task that completes when the store is ready and cleanup has started.</returns>
        /// <exception cref="ObjectDisposedException">The manager has been disposed.</exception>
        /// <exception cref="System.Data.Common.DbException">The provider could not initialize storage.</exception>
        public Task InitializeAsync()
        {
            lock (fCleanupLock)
            {
                ObjectDisposedException.ThrowIf(fDisposed, this);
                if (fInitializationTask == null || fInitializationTask.IsFaulted || fInitializationTask.IsCanceled)
                {
                    fInitializationTask = InitializeManagerAsync();
                }

                return fInitializationTask;
            }
        }

        /// <summary>
        /// Prepares the provider's session store for use by this manager.
        /// </summary>
        /// <returns>A task that completes when storage is ready.</returns>
        /// <exception cref="System.Data.Common.DbException">Storage initialization failed.</exception>
        protected abstract Task InitializeStorageAsync();

        /// <summary>
        /// Reserves a new empty session with a provider-generated identifier.
        /// </summary>
        /// <param name="cancellationToken">Cancels the request.</param>
        /// <returns>A new working copy with an identifier already reserved in storage.</returns>
        /// <exception cref="ObjectDisposedException">The manager has been disposed.</exception>
        /// <exception cref="OperationCanceledException">The request was canceled.</exception>
        /// <exception cref="InvalidOperationException">The provider could not reserve a unique identifier.</exception>
        /// <exception cref="System.Data.Common.DbException">The provider could not create the session.</exception>
        public abstract Task<BlueprintSession> StartSessionAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Resumes a live session. An empty, missing or expired identifier starts a new session with a fresh ID.
        /// </summary>
        /// <param name="sessionID">The identifier previously issued to the host.</param>
        /// <param name="cancellationToken">Cancels the request.</param>
        /// <returns>An independent working copy of the resumed or newly created session.</returns>
        /// <exception cref="ObjectDisposedException">The manager has been disposed.</exception>
        /// <exception cref="OperationCanceledException">The request was canceled.</exception>
        /// <exception cref="InvalidOperationException">The provider could not reserve a unique identifier.</exception>
        /// <exception cref="InvalidDataException">The stored session data is invalid.</exception>
        /// <exception cref="System.Data.Common.DbException">The provider could not open the session.</exception>
        public abstract Task<BlueprintSession> StartSessionAsync(Guid sessionID, CancellationToken cancellationToken = default);

        /// <summary>
        /// Publishes pending edits from a session opened by this manager. Clean copies skip storage.
        /// </summary>
        /// <param name="session">The working copy to save.</param>
        /// <param name="cancellationToken">Cancels the write.</param>
        /// <returns>A task that completes when the session reflects the confirmed version and expiration.</returns>
        /// <exception cref="ArgumentNullException">The session is null.</exception>
        /// <exception cref="ArgumentException">Another manager opened the working copy.</exception>
        /// <exception cref="ObjectDisposedException">The manager or session has been disposed.</exception>
        /// <exception cref="InvalidOperationException">A commit is already in progress.</exception>
        /// <exception cref="OperationCanceledException">The write was canceled.</exception>
        /// <exception cref="System.Data.DBConcurrencyException">The stored session changed, expired or was deleted.</exception>
        /// <exception cref="System.Data.Common.DbException">The provider could not save the session.</exception>
        public abstract Task CommitSessionAsync(BlueprintSession session, CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes the session regardless of its data version.
        /// </summary>
        /// <param name="sessionID">The identifier of the session to delete.</param>
        /// <param name="cancellationToken">Cancels the deletion.</param>
        /// <returns>True if the session existed and was deleted, otherwise false.</returns>
        /// <exception cref="ObjectDisposedException">The manager has been disposed.</exception>
        /// <exception cref="OperationCanceledException">The deletion was canceled.</exception>
        /// <exception cref="System.Data.Common.DbException">The provider could not delete the session.</exception>
        public abstract Task<bool> DestroySessionAsync(Guid sessionID, CancellationToken cancellationToken = default);

        /// <summary>
        /// Creates a working copy bound to the provider that opened it.
        /// </summary>
        /// <param name="sessionID">The non-empty identifier stored by the provider.</param>
        /// <param name="createdAtUTC">Creation time in UTC.</param>
        /// <param name="expiresAtUTC">Current expiration time in UTC.</param>
        /// <param name="isNew">Whether this request created the session.</param>
        /// <param name="dataVersion">The version used to detect conflicting writes.</param>
        /// <param name="values">Values read from storage.</param>
        /// <returns>An independent session for the current request.</returns>
        /// <exception cref="ArgumentNullException">The values collection is null.</exception>
        /// <exception cref="ArgumentException">The identifier, a key or a value is invalid.</exception>
        protected BlueprintSession CreateWorkingCopy(Guid sessionID, DateTime createdAtUTC, DateTime expiresAtUTC, bool isNew, long dataVersion, IReadOnlyDictionary<string, object> values)
        {
            return new BlueprintSession(this, sessionID, createdAtUTC, expiresAtUTC, isNew, dataVersion, values);
        }

        /// <summary>
        /// Saves a complete snapshot only if the stored version still matches.
        /// </summary>
        /// <param name="sessionID">Identifier of the session to update.</param>
        /// <param name="expectedVersion">Version read from storage.</param>
        /// <param name="values">Values to publish together.</param>
        /// <param name="cancellationToken">Cancellation of the write.</param>
        /// <returns>The version and UTC expiration confirmed by storage.</returns>
        /// <exception cref="System.Data.DBConcurrencyException">The session changed, expired or was deleted.</exception>
        protected internal delegate Task<(long DataVersion, DateTime ExpiresAtUTC)> CommitHandler(Guid sessionID, long expectedVersion, IReadOnlyDictionary<string, object> values, CancellationToken cancellationToken);

        /// <summary>
        /// Runs the provider's write against a snapshot and updates the working copy only on success.
        /// </summary>
        /// <param name="session">A working copy opened by this manager.</param>
        /// <param name="commit">The provider's conditional write.</param>
        /// <param name="cancellationToken">Cancels the write.</param>
        /// <returns>A task that completes after pending edits have been published.</returns>
        /// <exception cref="ArgumentNullException">The session or callback is null.</exception>
        /// <exception cref="ArgumentException">Another manager opened the working copy.</exception>
        /// <exception cref="ObjectDisposedException">The manager or session has been disposed.</exception>
        /// <exception cref="InvalidOperationException">A commit is already in progress.</exception>
        /// <exception cref="OperationCanceledException">The write was canceled.</exception>
        /// <exception cref="System.Data.DBConcurrencyException">The stored session changed, expired or was deleted.</exception>
        /// <exception cref="System.Data.Common.DbException">The provider could not save the session.</exception>
        protected Task CommitChangesAsync(BlueprintSession session, CommitHandler commit, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(session);
            ArgumentNullException.ThrowIfNull(commit);
            if (session.Manager != this)
            {
                throw new ArgumentException("Commit the session with the manager that opened it.", nameof(session));
            }

            lock (fCleanupLock)
            {
                ObjectDisposedException.ThrowIf(fDisposed, this);
            }

            return session.CommitChangesAsync(commit, cancellationToken);
        }

        /// <summary>
        /// Starts cleanup only after the provider has successfully initialized storage.
        /// </summary>
        /// <returns>The shared initialization task.</returns>
        /// <exception cref="ObjectDisposedException">The manager was disposed during initialization.</exception>
        /// <exception cref="System.Data.Common.DbException">Storage initialization failed.</exception>
        private async Task InitializeManagerAsync()
        {
            await InitializeStorageAsync().ConfigureAwait(false);
            StartCleanup();
        }

        /// <summary>
        /// Starts a single cleanup loop. Call this after the session store is ready.
        /// </summary>
        /// <exception cref="ObjectDisposedException">The manager has been disposed.</exception>
        protected void StartCleanup()
        {
            lock (fCleanupLock)
            {
                ObjectDisposedException.ThrowIf(fDisposed, this);
                if (fCleanupTask == null)
                {
                    // Initialization may run inside a request. Avoid retaining its execution context.
                    using (ExecutionContext.SuppressFlow())
                    {
                        fCleanupTask = CleanupLoopAsync(fCleanupCancellationTokenSource.Token);
                    }
                }
            }
        }

        /// <summary>
        /// Waits before the first cleanup and after each completed pass.
        /// </summary>
        /// <param name="cancellationToken">Stops the delay or the current cleanup pass.</param>
        /// <returns>A task that completes when cleanup stops.</returns>
        private async Task CleanupLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(fCleanupInterval, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    // Call the DeleteExpiredSessionsCoreAsync
                    await DeleteExpiredSessionsCoreAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    Trace.TraceError("Session cleanup failed. The next pass will retry. {0}", exception);
                }
            }
        }

        /// <summary>
        /// Deletes expired sessions from the underlying store.
        /// </summary>
        /// <param name="cancellationToken">Cancels the cleanup operation.</param>
        /// <returns>The number of deleted sessions.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        protected abstract Task<long> DeleteExpiredSessionsCoreAsync(CancellationToken cancellationToken);

        /// <summary>
        /// Cancels cleanup and waits for any active pass to finish before releasing resources.
        /// </summary>
        public void Dispose()
        {
            Task? cleanupTask;
            lock (fCleanupLock)
            {
                if (fDisposed)
                {
                    return;
                }

                fDisposed = true;
                cleanupTask = fCleanupTask;
            }

            // Cancellation callbacks must run outside the lifecycle lock.
            try
            {
                fCleanupCancellationTokenSource.Cancel();
                cleanupTask?.GetAwaiter().GetResult();
            }
            finally
            {
                fCleanupCancellationTokenSource.Dispose();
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

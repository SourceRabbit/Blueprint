// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.BackgroundTasks;
using Blueprint.BackgroundTasks.Schedule;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using Snapshot = Blueprint.Sessions.Stores.AbstractSessionStore.Snapshot;

namespace Blueprint.Sessions
{
    /// <summary>
    /// Registers independent sectors and creates or loads sessions without an HTTP or global user context.
    /// </summary>
    public sealed class BlueprintSessionManager
    {
        private const int MAX_ID_LENGTH = 256;
        private const int MAX_CREATION_ATTEMPTS = 3;
        private readonly ConcurrentDictionary<string, BlueprintSessionSector> fSectors = new ConcurrentDictionary<string, BlueprintSessionSector>(StringComparer.Ordinal);
        private readonly TimeProvider fClock;

        /// <summary>
        /// Creates an independent session manager.
        /// </summary>
        /// <param name="timeProvider">UTC time source. Defaults to the system clock.</param>
        public BlueprintSessionManager(TimeProvider? timeProvider = null)
        {
            fClock = timeProvider ?? TimeProvider.System;
        }

        /// <summary>
        /// Registers one sector for the lifetime of this manager.
        /// </summary>
        /// <param name="sector">Immutable storage and expiration policy.</param>
        /// <exception cref="ArgumentNullException">The sector is null.</exception>
        /// <exception cref="InvalidOperationException">The name is already registered.</exception>
        public void RegisterSector(BlueprintSessionSector sector)
        {
            ArgumentNullException.ThrowIfNull(sector);
            if (!fSectors.TryAdd(sector.Name, sector))
            {
                throw new InvalidOperationException($"Session sector '{sector.Name}' is already registered.");
            }
        }

        /// <summary>
        /// Checks for a registered case-sensitive sector name.
        /// </summary>
        /// <param name="name">Name to look up.</param>
        /// <returns>True when the sector is registered.</returns>
        /// <exception cref="ArgumentNullException">The name is null.</exception>
        public bool ContainsSector(string name)
        {
            return fSectors.ContainsKey(name);
        }

        /// <summary>
        /// Atomically reserves an empty session. A collision never opens another caller's session.
        /// </summary>
        /// <param name="sectorName">Registered sector name.</param>
        /// <param name="id">A trusted application ID, or null to generate a random 128-bit ID.</param>
        /// <param name="cancellationToken">Cancels creation.</param>
        /// <returns>The new handle with a persistent ID and no pending edits.</returns>
        /// <exception cref="ArgumentException">The sector name is null or the supplied ID is invalid.</exception>
        /// <exception cref="KeyNotFoundException">The sector is not registered.</exception>
        /// <exception cref="InvalidOperationException">The supplied ID is active or random reservations repeatedly failed.</exception>
        /// <exception cref="OperationCanceledException">Creation was canceled.</exception>
        public async Task<BlueprintSession> CreateSessionAsync(string sectorName, string? id = null, CancellationToken cancellationToken = default)
        {
            BlueprintSessionSector sector = getSector(sectorName);
            if (id != null)
            {
                BlueprintSessionSector.ValidateKey(id, MAX_ID_LENGTH, nameof(id));
            }

            for (int attempt = 0; attempt < MAX_CREATION_ATTEMPTS; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string candidate = id ?? new Guid(RandomNumberGenerator.GetBytes(16)).ToString("D");
                DateTime now = fClock.GetUtcNow().UtcDateTime;
                Snapshot snapshot = new Snapshot(Array.Empty<byte>(), Guid.NewGuid(), now, now, sector.CalculateExpiration(now, now));
                if (await sector.Store.TrySaveAsync(sector.Name, candidate, null, snapshot, cancellationToken).ConfigureAwait(false))
                {
                    return new BlueprintSession(sector, candidate, fClock, snapshot, true);
                }

                if (id != null)
                {
                    throw new InvalidOperationException("This sector already has an active session with the supplied ID.");
                }
            }

            throw new InvalidOperationException("Unable to reserve a unique session ID.");
        }

        /// <summary>
        /// Loads an existing session, renewing its idle deadline only when the refresh interval has elapsed.
        /// </summary>
        /// <param name="sectorName">Registered sector name.</param>
        /// <param name="id">Case-sensitive ID to look up.</param>
        /// <param name="cancellationToken">Cancels the read or renewal.</param>
        /// <returns>A local working copy, or null when the key is missing or expired.</returns>
        /// <exception cref="ArgumentException">The sector name is null or the ID is invalid.</exception>
        /// <exception cref="KeyNotFoundException">The sector is not registered.</exception>
        /// <exception cref="InvalidDataException">The stored payload is invalid.</exception>
        /// <exception cref="OperationCanceledException">The read or renewal was canceled.</exception>
        public async Task<BlueprintSession?> LoadSessionAsync(string sectorName, string id, CancellationToken cancellationToken = default)
        {
            BlueprintSessionSector sector = getSector(sectorName);
            BlueprintSessionSector.ValidateKey(id, MAX_ID_LENGTH, nameof(id));
            DateTime now = fClock.GetUtcNow().UtcDateTime;
            Snapshot? snapshot = await sector.Store.ReadAsync(sector.Name, id, now, cancellationToken).ConfigureAwait(false);
            if (snapshot == null)
            {
                return null;
            }

            DateTime deadline = sector.CalculateExpiration(snapshot.CreatedAtUTC, now);
            TimeSpan remaining = snapshot.ExpiresAtUTC - now;
            if (deadline > snapshot.ExpiresAtUTC && remaining <= sector.IdleTimeout - sector.RefreshInterval)
            {
                if (await sector.Store.TryRefreshAsync(sector.Name, id, snapshot, deadline, cancellationToken).ConfigureAwait(false))
                {
                    snapshot = snapshot.WithExpiration(deadline);
                }
                else
                {
                    // Another request renewed, saved or deleted this snapshot between our read and renewal.
                    snapshot = await sector.Store.ReadAsync(sector.Name, id, fClock.GetUtcNow().UtcDateTime, cancellationToken).ConfigureAwait(false);
                    if (snapshot == null)
                    {
                        return null;
                    }
                }
            }

            return new BlueprintSession(sector, id, fClock, snapshot, false);
        }

        /// <summary>
        /// Removes expired sessions from the sectors registered with this manager.
        /// </summary>
        /// <param name="cancellationToken">Cancels the current cleanup.</param>
        /// <returns>The total number of removed records.</returns>
        /// <exception cref="OperationCanceledException">Cleanup was canceled.</exception>
        public async Task<long> DeleteExpiredAsync(CancellationToken cancellationToken = default)
        {
            DateTime now = fClock.GetUtcNow().UtcDateTime;
            long total = 0;
            foreach (BlueprintSessionSector sector in fSectors.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                total += await sector.Store.DeleteExpiredAsync(sector.Name, now, cancellationToken).ConfigureAwait(false);
            }
            return total;
        }

        /// <summary>
        /// Schedules recurring cleanup on the application's own background task manager.
        /// </summary>
        /// <param name="tasks">The started manager owned by the application.</param>
        /// <param name="interval">Positive interval between runs.</param>
        /// <param name="name">Unique task registration name.</param>
        /// <exception cref="ArgumentException">The manager, name or interval is invalid.</exception>
        /// <exception cref="InvalidOperationException">Registration failed or the background manager is unavailable.</exception>
        public void RegisterCleanupTask(BlueprintBackgroundTaskManager tasks, TimeSpan interval, string name = "Blueprint.Sessions.Cleanup")
        {
            ArgumentNullException.ThrowIfNull(tasks);
            tasks.RegisterTask(new CleanupTask(this, interval, name));
        }

        /// <summary>
        /// Looks up a registered sector by its exact name.
        /// </summary>
        /// <param name="name">Case-sensitive name.</param>
        /// <returns>The registered sector instance.</returns>
        /// <exception cref="ArgumentNullException">The name is null.</exception>
        /// <exception cref="KeyNotFoundException">The sector is not registered.</exception>
        public BlueprintSessionSector getSector(string name)
        {
            return fSectors[name];
        }

        /// <summary>
        /// Adapts the asynchronous cleanup to Blueprint's synchronous task lifecycle.
        /// </summary>
        private sealed class CleanupTask : BlueprintBackgroundTask
        {
            private readonly BlueprintSessionManager fManager;

            /// <summary>
            /// Creates an interval task without starting a separate timer.
            /// </summary>
            /// <param name="manager">Manager whose sectors are cleaned.</param>
            /// <param name="interval">Positive cleanup interval.</param>
            /// <param name="name">Task registration name.</param>
            /// <exception cref="ArgumentException">The name or interval is invalid.</exception>
            internal CleanupTask(BlueprintSessionManager manager, TimeSpan interval, string name)
                : base(name, "Remove expired Blueprint sessions.", new IntervalSchedule(interval))
            {
                fManager = manager;
            }

            /// <summary>
            /// Finishes each cleanup before the scheduler can run this task again.
            /// </summary>
            /// <exception cref="Exception">A registered store failed to clean up its sessions.</exception>
            public override void Run()
            {
                fManager.DeleteExpiredAsync().GetAwaiter().GetResult();
            }
        }
    }
}

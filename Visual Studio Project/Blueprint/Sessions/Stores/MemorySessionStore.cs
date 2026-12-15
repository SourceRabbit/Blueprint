// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.Sessions.Stores
{
    /// <summary>
    /// Keeps independent session snapshots in this provider instance for local applications and tests.
    /// </summary>
    public sealed class MemorySessionStore : AbstractSessionStore
    {
        private readonly object fSyncRoot = new object();
        private readonly Dictionary<(string Sector, string ID), Snapshot> fSessions = new Dictionary<(string Sector, string ID), Snapshot>();

        /// <summary>
        /// Reads an active snapshot without extending its deadline.
        /// </summary>
        /// <param name="sector">Registered sector name.</param>
        /// <param name="id">Session ID.</param>
        /// <param name="now">Current UTC time.</param>
        /// <param name="cancellationToken">Cancels the read.</param>
        /// <returns>The stored snapshot or null for a missing or expired record.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        protected internal override Task<Snapshot?> ReadAsync(string sector, string id, DateTime now, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (fSyncRoot)
            {
                fSessions.TryGetValue((sector, id), out Snapshot? value);
                return Task.FromResult(value != null && value.ExpiresAtUTC > now ? value : null);
            }
        }

        /// <summary>
        /// Inserts only for an absent or expired key, or replaces an active matching version.
        /// The check and the write must be atomic, including across provider instances.
        /// </summary>
        /// <param name="sector">Registered sector name.</param>
        /// <param name="id">Session ID.</param>
        /// <param name="expectedVersion">Required version, or null to reserve a new key.</param>
        /// <param name="value">New snapshot whose modification time is the operation's UTC time.</param>
        /// <param name="cancellationToken">Cancels the write.</param>
        /// <returns>False for a collision, or if the expected record is missing, expired or changed.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        protected internal override Task<bool> TrySaveAsync(string sector, string id, Guid? expectedVersion, Snapshot value, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (fSyncRoot)
            {
                fSessions.TryGetValue((sector, id), out Snapshot? current);
                bool active = current != null && current.ExpiresAtUTC > value.LastModifiedUTC;
                if (expectedVersion.HasValue ? !active || current!.Version != expectedVersion.Value : active)
                {
                    return Task.FromResult(false);
                }

                fSessions[(sector, id)] = value;
                return Task.FromResult(true);
            }
        }

        /// <summary>
        /// Extends an unchanged deadline without changing the data version or modification time.
        /// </summary>
        /// <param name="sector">Registered sector name.</param>
        /// <param name="id">Session ID.</param>
        /// <param name="original">The active snapshot read before the refresh.</param>
        /// <param name="expiresAtUTC">The later UTC deadline.</param>
        /// <param name="cancellationToken">Cancels the renewal.</param>
        /// <returns>True when both the version and the previous deadline matched.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        protected internal override Task<bool> TryRefreshAsync(string sector, string id, Snapshot original, DateTime expiresAtUTC, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (fSyncRoot)
            {
                if (!fSessions.TryGetValue((sector, id), out Snapshot? current) ||
                    current.Version != original.Version || current.ExpiresAtUTC != original.ExpiresAtUTC)
                {
                    return Task.FromResult(false);
                }

                fSessions[(sector, id)] = current.WithExpiration(expiresAtUTC);
                return Task.FromResult(true);
            }
        }

        /// <summary>
        /// Deletes a session only if its version still matches the caller's snapshot.
        /// </summary>
        /// <param name="sector">Registered sector name.</param>
        /// <param name="id">Session ID.</param>
        /// <param name="version">The expected data version.</param>
        /// <param name="cancellationToken">Cancels deletion.</param>
        /// <returns>True when the requested version was deleted.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        protected internal override Task<bool> TryDeleteAsync(string sector, string id, Guid version, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (fSyncRoot)
            {
                bool matches = fSessions.TryGetValue((sector, id), out Snapshot? current) && current.Version == version;
                return Task.FromResult(matches && fSessions.Remove((sector, id)));
            }
        }

        /// <summary>
        /// Removes expired entries belonging to one registered sector.
        /// </summary>
        /// <param name="sector">Registered sector name.</param>
        /// <param name="now">Inclusive expiration cutoff in UTC.</param>
        /// <param name="cancellationToken">Cancels cleanup.</param>
        /// <returns>The number of deleted records.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        protected internal override Task<int> DeleteExpiredAsync(string sector, DateTime now, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (fSyncRoot)
            {
                int count = 0;
                foreach (KeyValuePair<(string Sector, string ID), Snapshot> pair in fSessions)
                {
                    if (pair.Key.Sector == sector && pair.Value.ExpiresAtUTC <= now)
                    {
                        fSessions.Remove(pair.Key);
                        count++;
                    }
                }
                return Task.FromResult(count);
            }
        }
    }
}

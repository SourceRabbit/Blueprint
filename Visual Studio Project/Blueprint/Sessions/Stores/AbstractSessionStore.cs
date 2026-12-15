// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.Sessions.Stores
{
    /// <summary>
    /// Defines atomic storage operations for independent (sector name, session ID) pairs.
    /// Providers compare identifiers ordinally and treat deadlines equal to the current time as expired.
    /// </summary>
    public abstract class AbstractSessionStore
    {
        /// <summary>
        /// Reads an active snapshot without extending its deadline.
        /// </summary>
        /// <param name="sector">Registered sector name.</param>
        /// <param name="id">Session ID.</param>
        /// <param name="now">Current UTC time.</param>
        /// <param name="cancellationToken">Cancels the read.</param>
        /// <returns>The stored snapshot or null for a missing or expired record.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        protected internal abstract Task<Snapshot?> ReadAsync(string sector, string id, DateTime now, CancellationToken cancellationToken);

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
        protected internal abstract Task<bool> TrySaveAsync(string sector, string id, Guid? expectedVersion, Snapshot value, CancellationToken cancellationToken);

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
        protected internal abstract Task<bool> TryRefreshAsync(string sector, string id, Snapshot original, DateTime expiresAtUTC, CancellationToken cancellationToken);

        /// <summary>
        /// Deletes a session only if its version still matches the caller's snapshot.
        /// </summary>
        /// <param name="sector">Registered sector name.</param>
        /// <param name="id">Session ID.</param>
        /// <param name="version">The expected data version.</param>
        /// <param name="cancellationToken">Cancels deletion.</param>
        /// <returns>True when the requested version was deleted.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        protected internal abstract Task<bool> TryDeleteAsync(string sector, string id, Guid version, CancellationToken cancellationToken);

        /// <summary>
        /// Removes expired entries belonging to one registered sector.
        /// </summary>
        /// <param name="sector">Registered sector name.</param>
        /// <param name="now">Inclusive expiration cutoff in UTC.</param>
        /// <param name="cancellationToken">Cancels cleanup.</param>
        /// <returns>The number of deleted records.</returns>
        /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
        protected internal abstract Task<int> DeleteExpiredAsync(string sector, DateTime now, CancellationToken cancellationToken);

        /// <summary>
        /// Carries the persisted data across the provider boundary. Providers treat the payload as opaque, immutable bytes.
        /// </summary>
        protected internal sealed class Snapshot
        {
            private readonly byte[] fData;
            private readonly Guid fVersion;
            private readonly DateTime fCreatedAtUTC;
            private readonly DateTime fLastModifiedUTC;
            private readonly DateTime fExpiresAtUTC;

            /// <summary>
            /// Reconstructs one version of a session.
            /// </summary>
            /// <param name="data">The serialized values.</param>
            /// <param name="version">A fresh token on each creation and data write.</param>
            /// <param name="createdAtUTC">Original creation time.</param>
            /// <param name="lastModifiedUTC">Time of the last data write.</param>
            /// <param name="expiresAtUTC">Current expiration deadline.</param>
            public Snapshot(byte[] data, Guid version, DateTime createdAtUTC, DateTime lastModifiedUTC, DateTime expiresAtUTC)
            {
                fData = data;
                fVersion = version;
                fCreatedAtUTC = createdAtUTC;
                fLastModifiedUTC = lastModifiedUTC;
                fExpiresAtUTC = expiresAtUTC;
            }

            /// <summary>
            /// Copies the metadata for an idle renewal and retains the original payload.
            /// </summary>
            /// <param name="expiresAtUTC">The new expiration deadline.</param>
            /// <returns>The renewed snapshot.</returns>
            public Snapshot WithExpiration(DateTime expiresAtUTC)
            {
                return new Snapshot(fData, fVersion, fCreatedAtUTC, fLastModifiedUTC, expiresAtUTC);
            }

            /// <summary>
            /// Gets the serialized values.
            /// </summary>
            public byte[] Data
            {
                get
                {
                    return fData;
                }
            }

            /// <summary>
            /// Gets the optimistic concurrency token.
            /// </summary>
            public Guid Version
            {
                get
                {
                    return fVersion;
                }
            }

            /// <summary>
            /// Gets the creation time.
            /// </summary>
            public DateTime CreatedAtUTC
            {
                get
                {
                    return fCreatedAtUTC;
                }
            }

            /// <summary>
            /// Gets the time of the last data write.
            /// </summary>
            public DateTime LastModifiedUTC
            {
                get
                {
                    return fLastModifiedUTC;
                }
            }

            /// <summary>
            /// Gets the expiration deadline.
            /// </summary>
            public DateTime ExpiresAtUTC
            {
                get
                {
                    return fExpiresAtUTC;
                }
            }
        }
    }
}

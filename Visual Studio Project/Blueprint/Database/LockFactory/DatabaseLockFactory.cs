// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database.Sql;

namespace Blueprint.Database.LockFactory
{
    /// <summary>Acquires named, renewable locks shared by callers in the same SQL Server database.</summary>
    public sealed class DatabaseLockFactory
    {
        private const int MAX_KEY_LENGTH = 255;
        private readonly BlueprintDatabase fDatabase;

        /// <summary>Associates the factory with the database that owns its locks.</summary>
        /// <param name="database">The database for all acquisitions through this factory.</param>
        internal DatabaseLockFactory(BlueprintDatabase database)
        {
            fDatabase = database;
        }

        /// <summary>Waits for the named lock and starts renewing its lease before returning.</summary>
        /// <param name="key">The case-sensitive lock name, up to 255 characters without surrounding whitespace.</param>
        /// <param name="leaseDurationMilliseconds">The positive lease duration in milliseconds.</param>
        /// <returns>The held lock. Dispose it at the end of the protected work.</returns>
        /// <exception cref="ArgumentException">The lock name is invalid.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The lease duration is zero or negative.</exception>
        /// <exception cref="NotSupportedException">The current database provider does not support shared locks.</exception>
        /// <exception cref="InvalidOperationException">Acquisition was requested from within a database operation or ambient transaction.</exception>
        /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
        /// <exception cref="System.Data.Common.DbException">The database could not execute the acquisition.</exception>
        public DatabaseLock Acquire(string key, int leaseDurationMilliseconds)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            if (key.Length > MAX_KEY_LENGTH || key != key.Trim())
            {
                throw new ArgumentException("Lock names must contain at most 255 characters without surrounding whitespace.", nameof(key));
            }

            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(leaseDurationMilliseconds);

            fDatabase.EnsureLockAcquisitionAllowed();
            if (fDatabase is not SqlDatabase)
            {
                throw new NotSupportedException("Shared database locks are supported by SqlDatabase.");
            }

            return WaitForLeaseAsync(key, leaseDurationMilliseconds).GetAwaiter().GetResult();
        }

        /// <summary>Retries contention on independent connections without reserving an entity context.</summary>
        /// <param name="key">The validated lock name.</param>
        /// <param name="leaseMilliseconds">The validated lease duration in milliseconds.</param>
        /// <returns>The automatically renewed lock after successful acquisition.</returns>
        /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
        /// <exception cref="System.Data.Common.DbException">A SQL command or connection failed.</exception>
        private async Task<DatabaseLock> WaitForLeaseAsync(string key, int leaseMilliseconds)
        {
            SqlDatabaseLock store = new SqlDatabaseLock(fDatabase.ConnectionString);
            Guid ownerToken = Guid.NewGuid();
            while (true)
            {
                fDatabase.EnsureLockAcquisitionAllowed();
                if (await store.TryAcquireAsync(key, ownerToken, leaseMilliseconds).ConfigureAwait(false))
                {
                    return new DatabaseLock(fDatabase, store, key, ownerToken, leaseMilliseconds);
                }

                await Task.Delay(Random.Shared.Next(200, 301)).ConfigureAwait(false);
            }
        }
    }
}

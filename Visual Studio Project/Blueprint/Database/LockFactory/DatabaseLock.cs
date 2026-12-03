// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database.TransactionFactory;
using System.Data.Common;

namespace Blueprint.Database.LockFactory
{
    /// <summary>A held database lock that renews its lease until it is lost or disposed.</summary>
    public sealed class DatabaseLock : IDisposable
    {
        private readonly BlueprintDatabase fDatabase;
        private readonly SqlDatabaseLock fStore;
        private readonly string fKey;
        private readonly Guid fOwnerToken;
        private readonly int fLeaseMilliseconds;
        private readonly CancellationTokenSource fStopRenewal = new CancellationTokenSource();
        private readonly Task fRenewal;
        private volatile Exception? fLeaseLoss;
        private int fDisposed;

        /// <summary>Starts renewal of an already acquired lease.</summary>
        /// <param name="database">The database that owns the lock.</param>
        /// <param name="store">The SQL operations for the lease.</param>
        /// <param name="key">The acquired lock name.</param>
        /// <param name="ownerToken">The unique token of this acquisition.</param>
        /// <param name="leaseMilliseconds">The duration extended by each renewal.</param>
        internal DatabaseLock(BlueprintDatabase database, SqlDatabaseLock store, string key, Guid ownerToken, int leaseMilliseconds)
        {
            fDatabase = database;
            fStore = store;
            fKey = key;
            fOwnerToken = ownerToken;
            fLeaseMilliseconds = leaseMilliseconds;
            fRenewal = RenewUntilStoppedAsync(fStopRenewal.Token);
        }

        /// <summary>Requires a valid lease before a Blueprint transaction can commit.</summary>
        /// <param name="transaction">The transaction whose writes must be protected by this lease.</param>
        /// <remarks>
        /// The transaction rolls back if the lease is lost. Await transaction completion before disposing the lock.
        /// Transactions and other operations that do not use this guard must stop their own work on lease loss.
        /// </remarks>
        /// <exception cref="ArgumentNullException">No transaction was provided.</exception>
        /// <exception cref="ObjectDisposedException">The lock has been disposed.</exception>
        /// <exception cref="InvalidOperationException">The lease was lost or the transaction can no longer be changed.</exception>
        public void Protect(DatabaseTransaction transaction)
        {
            ArgumentNullException.ThrowIfNull(transaction);
            EnsureHeld();
            transaction.AddValidation(ValidateBeforeCommit);
        }

        /// <summary>Stops renewal and releases the lock if this token still owns it.</summary>
        /// <remarks>If the release fails, the lease expires on the server at the last successful renewal's expiry time.</remarks>
        /// <exception cref="DbException">The release command could not reach or update the database.</exception>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref fDisposed, 1) != 0)
            {
                return;
            }

            using (fStopRenewal)
            {
                fStopRenewal.Cancel();
                try
                {
                    fRenewal.GetAwaiter().GetResult();
                }
                finally
                {
                    fStore.ReleaseAsync(fKey, fOwnerToken).GetAwaiter().GetResult();
                }
            }
        }

        /// <summary>Renews the lease periodically and records an observed loss of ownership.</summary>
        /// <param name="cancellationToken">The signal to stop renewing when the lock is disposed.</param>
        /// <returns>A task that completes when renewal stops.</returns>
        private async Task RenewUntilStoppedAsync(CancellationToken cancellationToken)
        {
            try
            {
                while (true)
                {
                    await Task.Delay(Math.Max(1, fLeaseMilliseconds / 3), cancellationToken).ConfigureAwait(false);
                    if (!await fStore.TryRenewAsync(fKey, fOwnerToken, fLeaseMilliseconds, cancellationToken).ConfigureAwait(false))
                    {
                        fLeaseLoss = new InvalidOperationException($"The lease for database lock '{fKey}' expired or changed owners.");
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (DbException exception)
            {
                fLeaseLoss = exception;
            }
        }

        /// <summary>Renews the lease on the same connection and transaction as the protected writes.</summary>
        /// <exception cref="ObjectDisposedException">The lock has been disposed.</exception>
        /// <exception cref="InvalidOperationException">The lease does not belong to this acquisition or the transaction is on another database.</exception>
        /// <exception cref="DbException">SQL Server could not verify the lease.</exception>
        private void ValidateBeforeCommit()
        {
            EnsureHeld();
            if (!fDatabase.IsExecutingOperation)
            {
                throw new InvalidOperationException("The protected transaction must use the database that owns the lock.");
            }

            bool renewed = fDatabase.ExecuteOperation(context =>
            {
                return SqlDatabaseLock.TryRenewInTransaction(context, fKey, fOwnerToken, fLeaseMilliseconds);
            });
            if (!renewed)
            {
                fLeaseLoss = new InvalidOperationException($"The lease for database lock '{fKey}' expired or changed owners.");
                throw fLeaseLoss;
            }
        }

        /// <summary>Rejects use after disposal or after renewal has detected lease loss.</summary>
        /// <exception cref="ObjectDisposedException">The lock has been disposed.</exception>
        /// <exception cref="InvalidOperationException">The lease could not be renewed.</exception>
        private void EnsureHeld()
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref fDisposed) != 0, this);
            Exception? loss = fLeaseLoss;
            if (loss != null)
            {
                throw new InvalidOperationException($"The lease for database lock '{fKey}' was lost.", loss);
            }
        }

        /// <summary>Whether renewal has detected a lost lease. Use Protect to check ownership at commit time.</summary>
        public bool IsLost
        {
            get
            {
                return fLeaseLoss != null;
            }
        }
    }
}

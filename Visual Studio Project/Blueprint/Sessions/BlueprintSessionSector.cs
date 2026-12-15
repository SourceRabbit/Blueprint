// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Sessions.Stores;

namespace Blueprint.Sessions
{
    /// <summary>
    /// Groups session IDs under one case-sensitive name, storage provider and expiration policy.
    /// </summary>
    public sealed class BlueprintSessionSector
    {
        private readonly string fName;
        private readonly AbstractSessionStore fStore;
        private readonly TimeSpan fIdleTimeout;
        private readonly TimeSpan? fAbsoluteLifetime;
        private readonly TimeSpan fRefreshInterval;

        /// <summary>
        /// Defines an immutable policy shared by all sessions in a sector.
        /// </summary>
        /// <param name="name">The unique sector name, up to 128 characters.</param>
        /// <param name="store">The provider that owns the session records.</param>
        /// <param name="idleTimeout">Time allowed since the last persisted activity.</param>
        /// <param name="absoluteLifetime">Maximum time from creation, or null for no absolute limit.</param>
        /// <param name="refreshInterval">Minimum time between read renewals. Zero renews on each later read.</param>
        /// <exception cref="ArgumentNullException">The name or store is null.</exception>
        /// <exception cref="ArgumentException">The name is invalid.</exception>
        /// <exception cref="ArgumentOutOfRangeException">A lifetime is not positive, or the interval is negative or reaches the idle timeout.</exception>
        public BlueprintSessionSector(string name, AbstractSessionStore store, TimeSpan idleTimeout, TimeSpan? absoluteLifetime = null, TimeSpan refreshInterval = default)
        {
            ValidateKey(name, 128, nameof(name));
            ArgumentNullException.ThrowIfNull(store);
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(idleTimeout, TimeSpan.Zero);
            if (absoluteLifetime <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(absoluteLifetime));
            }
            if (refreshInterval < TimeSpan.Zero || refreshInterval >= idleTimeout)
            {
                throw new ArgumentOutOfRangeException(nameof(refreshInterval));
            }

            fName = name;
            fStore = store;
            fIdleTimeout = idleTimeout;
            fAbsoluteLifetime = absoluteLifetime;
            fRefreshInterval = refreshInterval;
        }

        /// <summary>
        /// Applies the same identifier rules to SQL and in-memory lookups.
        /// </summary>
        /// <param name="key">The sector name or session ID.</param>
        /// <param name="maxLength">Maximum number of UTF-16 code units.</param>
        /// <param name="parameterName">Name of the caller's argument.</param>
        /// <exception cref="ArgumentNullException">The key is null.</exception>
        /// <exception cref="ArgumentException">The key is blank, untrimmed, too long or contains a control character.</exception>
        internal static void ValidateKey(string key, int maxLength, string parameterName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key, parameterName);
            if (key.Length > maxLength || key.Trim() != key || key.Any(char.IsControl))
            {
                throw new ArgumentException($"Use a trimmed identifier up to {maxLength} characters without control characters.", parameterName);
            }
        }

        /// <summary>
        /// Computes the idle deadline without extending the original absolute lifetime.
        /// </summary>
        /// <param name="createdAtUTC">Original creation time.</param>
        /// <param name="now">Current UTC time.</param>
        /// <returns>The earliest applicable deadline, capped at the last representable UTC instant.</returns>
        internal DateTime CalculateExpiration(DateTime createdAtUTC, DateTime now)
        {
            TimeSpan remaining = DateTime.MaxValue - now;
            if (fAbsoluteLifetime.HasValue)
            {
                TimeSpan absoluteRemaining = fAbsoluteLifetime.Value - (now - createdAtUTC);
                if (absoluteRemaining < remaining)
                {
                    remaining = absoluteRemaining;
                }
            }

            return now + (remaining < fIdleTimeout ? remaining : fIdleTimeout);
        }

        /// <summary>
        /// Gets the case-sensitive sector name.
        /// </summary>
        public string Name
        {
            get
            {
                return fName;
            }
        }

        /// <summary>
        /// Gets the provider shared by this sector.
        /// </summary>
        public AbstractSessionStore Store
        {
            get
            {
                return fStore;
            }
        }

        /// <summary>
        /// Gets the sliding lifetime after a persisted activity.
        /// </summary>
        public TimeSpan IdleTimeout
        {
            get
            {
                return fIdleTimeout;
            }
        }

        /// <summary>
        /// Gets the maximum lifetime from creation, if configured.
        /// </summary>
        public TimeSpan? AbsoluteLifetime
        {
            get
            {
                return fAbsoluteLifetime;
            }
        }

        /// <summary>
        /// Gets the minimum interval between read renewals.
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

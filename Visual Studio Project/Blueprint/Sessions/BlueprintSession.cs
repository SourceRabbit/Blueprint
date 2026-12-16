namespace Blueprint.Sessions
{
    /// <summary>
    /// Holds a private working copy of a session. Only an explicit commit publishes edits.
    /// </summary>
    /// <remarks>
    /// Use one instance per editing scope. Dispose never saves changes or destroys the stored session.
    /// Finish a commit before editing or leaving the scope.
    /// </remarks>
    public sealed class BlueprintSession : IDisposable
    {
        private readonly BlueprintSessionManager fManager;
        private readonly Guid fSessionID;
        private readonly DateTime fCreatedAtUTC;
        private readonly Dictionary<string, object> fValues;
        private DateTime fExpiresAtUTC;
        private long fDataVersion;
        private bool fIsNew;
        private bool fIsModified;
        private bool fCommitting;
        private bool fDisposed;

        /// <summary>
        /// Opens a working copy of a session created or loaded by the manager.
        /// </summary>
        /// <param name="manager">The manager responsible for saving this working copy.</param>
        /// <param name="sessionID">Stable, non-empty session identifier.</param>
        /// <param name="createdAtUTC">Creation time in UTC.</param>
        /// <param name="expiresAtUTC">Current expiration time in UTC.</param>
        /// <param name="isNew">Whether the manager created this session.</param>
        /// <param name="dataVersion">Version used to detect conflicting updates.</param>
        /// <param name="values">Initial values, keyed by case-sensitive names.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        /// <exception cref="ArgumentException">The identifier is empty, a key is blank or a value has an unsupported type.</exception>
        internal BlueprintSession(BlueprintSessionManager manager, Guid sessionID, DateTime createdAtUTC, DateTime expiresAtUTC, bool isNew, long dataVersion, IReadOnlyDictionary<string, object> values)
        {
            ArgumentNullException.ThrowIfNull(manager);
            ArgumentNullException.ThrowIfNull(values);
            if (sessionID == Guid.Empty)
            {
                throw new ArgumentException("A session requires a non-empty identifier.", nameof(sessionID));
            }

            fManager = manager;
            fSessionID = sessionID;
            fCreatedAtUTC = createdAtUTC;
            fExpiresAtUTC = expiresAtUTC;
            fIsNew = isNew;
            fDataVersion = dataVersion;
            fValues = new Dictionary<string, object>(values.Count, StringComparer.Ordinal);
            foreach (KeyValuePair<string, object> pair in values)
            {
                ValidateEntry(pair.Key, pair.Value);
                fValues.Add(pair.Key, pair.Value);
            }
        }

        /// <summary>
        /// Checks whether the working copy contains a key.
        /// </summary>
        /// <param name="key">Case-sensitive name.</param>
        /// <returns>True when the key exists.</returns>
        /// <exception cref="ArgumentException">The key is null or blank.</exception>
        /// <exception cref="ObjectDisposedException">The scope has ended.</exception>
        public bool ContainsKey(string key)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            lock (fValues)
            {
                ObjectDisposedException.ThrowIf(fDisposed, this);
                return fValues.ContainsKey(key);
            }
        }

        /// <summary>
        /// Removes a value from the working copy.
        /// </summary>
        /// <param name="key">Case-sensitive name.</param>
        /// <returns>True when the key was present.</returns>
        /// <exception cref="ArgumentException">The key is null or blank.</exception>
        /// <exception cref="ObjectDisposedException">The scope has ended.</exception>
        /// <exception cref="InvalidOperationException">A commit is in progress.</exception>
        public bool Remove(string key)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            lock (fValues)
            {
                EnsureWritable();
                bool removed = fValues.Remove(key);
                fIsModified |= removed;
                return removed;
            }
        }

        /// <summary>
        /// Removes all local values while keeping the session identifier.
        /// </summary>
        /// <exception cref="ObjectDisposedException">The scope has ended.</exception>
        /// <exception cref="InvalidOperationException">A commit is in progress.</exception>
        public void Clear()
        {
            lock (fValues)
            {
                EnsureWritable();
                if (fValues.Count > 0)
                {
                    fValues.Clear();
                    fIsModified = true;
                }
            }
        }

        /// <summary>
        /// Publishes all edits in one write. A clean session skips storage and a failed write keeps its edits.
        /// </summary>
        /// <param name="cancellationToken">Cancellation of the write.</param>
        /// <returns>A task that completes when the manager confirms the new version.</returns>
        /// <exception cref="ObjectDisposedException">The manager or session has been disposed.</exception>
        /// <exception cref="InvalidOperationException">A commit is in progress.</exception>
        /// <exception cref="OperationCanceledException">The write was canceled.</exception>
        /// <exception cref="System.Data.DBConcurrencyException">The stored session changed, expired or was deleted.</exception>
        /// <exception cref="System.Data.Common.DbException">The provider could not save the session.</exception>
        public Task CommitAsync(CancellationToken cancellationToken = default)
        {
            return fManager.CommitSessionAsync(this, cancellationToken);
        }

        /// <summary>
        /// Publishes a snapshot and keeps pending edits available if the provider rejects the write.
        /// </summary>
        /// <param name="commit">The provider's conditional write.</param>
        /// <param name="cancellationToken">Cancels the write.</param>
        /// <returns>A task that completes when the working copy reflects the confirmed version.</returns>
        /// <exception cref="ObjectDisposedException">The scope has ended.</exception>
        /// <exception cref="InvalidOperationException">A commit is in progress.</exception>
        /// <exception cref="OperationCanceledException">The write was canceled.</exception>
        /// <exception cref="System.Data.DBConcurrencyException">The stored session changed, expired or was deleted.</exception>
        /// <exception cref="System.Data.Common.DbException">The provider could not save the session.</exception>
        internal async Task CommitChangesAsync(BlueprintSessionManager.CommitHandler commit, CancellationToken cancellationToken)
        {
            Dictionary<string, object> snapshot;
            lock (fValues)
            {
                EnsureWritable();
                if (!fIsModified)
                {
                    return;
                }

                cancellationToken.ThrowIfCancellationRequested();
                snapshot = new Dictionary<string, object>(fValues, StringComparer.Ordinal);
                fCommitting = true;
            }

            try
            {
                (long DataVersion, DateTime ExpiresAtUTC) result = await commit(fSessionID, fDataVersion, snapshot, cancellationToken).ConfigureAwait(false);
                lock (fValues)
                {
                    fDataVersion = result.DataVersion;
                    fExpiresAtUTC = result.ExpiresAtUTC;
                    fIsNew = false;
                    fIsModified = false;
                }
            }
            finally
            {
                lock (fValues)
                {
                    fCommitting = false;
                }
            }
        }

        /// <summary>
        /// Discards the working copy. A write already submitted to the manager can still complete.
        /// </summary>
        public void Dispose()
        {
            lock (fValues)
            {
                if (!fDisposed)
                {
                    fDisposed = true;
                    fValues.Clear();
                    fIsModified = false;
                }
            }
        }

        /// <summary>
        /// Prevents a local edit from being lost during an outstanding write.
        /// </summary>
        /// <exception cref="ObjectDisposedException">The scope has ended.</exception>
        /// <exception cref="InvalidOperationException">A commit is in progress.</exception>
        private void EnsureWritable()
        {
            ObjectDisposedException.ThrowIf(fDisposed, this);
            if (fCommitting)
            {
                throw new InvalidOperationException("Wait for the current session commit to finish.");
            }
        }

        /// <summary>
        /// Limits entries to immutable values supported by the typed accessors.
        /// </summary>
        /// <param name="key">Case-sensitive name.</param>
        /// <param name="value">Value to store.</param>
        /// <exception cref="ArgumentNullException">The value is null.</exception>
        /// <exception cref="ArgumentException">The key is null or blank, or the value type is unsupported.</exception>
        private static void ValidateEntry(string key, object value)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            ArgumentNullException.ThrowIfNull(value);
            if (value is not (string or int or long or bool or decimal))
            {
                throw new ArgumentException("Expected a string, int, long, bool or decimal.", nameof(value));
            }
        }

        /// <summary>
        /// Stages a value until the next successful commit.
        /// </summary>
        /// <param name="key">Case-sensitive name.</param>
        /// <param name="value">A string, int, long, bool or decimal.</param>
        /// <exception cref="ArgumentNullException">The value is null.</exception>
        /// <exception cref="ArgumentException">The key is null or blank, or the value type is unsupported.</exception>
        /// <exception cref="ObjectDisposedException">The scope has ended.</exception>
        /// <exception cref="InvalidOperationException">A commit is in progress.</exception>
        public void setValue(string key, object value)
        {
            ValidateEntry(key, value);
            lock (fValues)
            {
                EnsureWritable();
                if (!fValues.TryGetValue(key, out object? current) || !Equals(current, value))
                {
                    fValues[key] = value;
                    fIsModified = true;
                }
            }
        }

        /// <summary>
        /// Reads an exact type without converting values or accessing storage.
        /// </summary>
        /// <typeparam name="T">Expected value type.</typeparam>
        /// <param name="key">Case-sensitive name.</param>
        /// <param name="defaultValue">Result when the key is absent.</param>
        /// <returns>The stored value or the supplied default.</returns>
        /// <exception cref="ArgumentException">The key is null or blank.</exception>
        /// <exception cref="ObjectDisposedException">The scope has ended.</exception>
        /// <exception cref="InvalidCastException">The key holds another type.</exception>
        private T getValue<T>(string key, T defaultValue)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            lock (fValues)
            {
                ObjectDisposedException.ThrowIf(fDisposed, this);
                return fValues.TryGetValue(key, out object? value) ? (T)value : defaultValue;
            }
        }

        /// <summary>
        /// Reads a <see langword="string"/> from the working copy.
        /// </summary>
        /// <param name="key">Case-sensitive name.</param>
        /// <param name="defaultValue">Result when the key is absent.</param>
        /// <returns>The stored value or the supplied default.</returns>
        /// <exception cref="ArgumentException">The key is null or blank.</exception>
        /// <exception cref="ObjectDisposedException">The scope has ended.</exception>
        /// <exception cref="InvalidCastException">The key holds another type.</exception>
        public string getString(string key, string defaultValue = "")
        {
            return getValue(key, defaultValue);
        }

        /// <summary>
        /// Reads a <see langword="int"/> from the working copy.
        /// </summary>
        /// <param name="key">Case-sensitive name.</param>
        /// <param name="defaultValue">Result when the key is absent.</param>
        /// <returns>The stored value or the supplied default.</returns>
        /// <exception cref="ArgumentException">The key is null or blank.</exception>
        /// <exception cref="ObjectDisposedException">The scope has ended.</exception>
        /// <exception cref="InvalidCastException">The key holds another type.</exception>
        public int getInt(string key, int defaultValue = 0)
        {
            return getValue(key, defaultValue);
        }

        /// <summary>
        /// Reads a <see langword="long"/> from the working copy.
        /// </summary>
        /// <param name="key">Case-sensitive name.</param>
        /// <param name="defaultValue">Result when the key is absent.</param>
        /// <returns>The stored value or the supplied default.</returns>
        /// <exception cref="ArgumentException">The key is null or blank.</exception>
        /// <exception cref="ObjectDisposedException">The scope has ended.</exception>
        /// <exception cref="InvalidCastException">The key holds another type.</exception>
        public long getLong(string key, long defaultValue = 0)
        {
            return getValue(key, defaultValue);
        }

        /// <summary>
        /// Reads a <see langword="bool"/> from the working copy.
        /// </summary>
        /// <param name="key">Case-sensitive name.</param>
        /// <param name="defaultValue">Result when the key is absent.</param>
        /// <returns>The stored value or the supplied default.</returns>
        /// <exception cref="ArgumentException">The key is null or blank.</exception>
        /// <exception cref="ObjectDisposedException">The scope has ended.</exception>
        /// <exception cref="InvalidCastException">The key holds another type.</exception>
        public bool getBool(string key, bool defaultValue = false)
        {
            return getValue(key, defaultValue);
        }

        /// <summary>
        /// Reads a <see langword="decimal"/> from the working copy.
        /// </summary>
        /// <param name="key">Case-sensitive name.</param>
        /// <param name="defaultValue">Result when the key is absent.</param>
        /// <returns>The stored value or the supplied default.</returns>
        /// <exception cref="ArgumentException">The key is null or blank.</exception>
        /// <exception cref="ObjectDisposedException">The scope has ended.</exception>
        /// <exception cref="InvalidCastException">The key holds another type.</exception>
        public decimal getDecimal(string key, decimal defaultValue = 0m)
        {
            return getValue(key, defaultValue);
        }

        /// <summary>
        /// Manager that opened this working copy.
        /// </summary>
        internal BlueprintSessionManager Manager
        {
            get
            {
                return fManager;
            }
        }

        /// <summary>
        /// Stable identifier shared across commits.
        /// </summary>
        public Guid SessionID
        {
            get
            {
                return fSessionID;
            }
        }

        /// <summary>
        /// Time the session was created in UTC.
        /// </summary>
        public DateTime CreatedAtUTC
        {
            get
            {
                return fCreatedAtUTC;
            }
        }

        /// <summary>
        /// Expiration time in UTC confirmed by the manager.
        /// </summary>
        public DateTime ExpiresAtUTC
        {
            get
            {
                lock (fValues)
                {
                    return fExpiresAtUTC;
                }
            }
        }

        /// <summary>
        /// True for a newly created session until its first successful write.
        /// </summary>
        public bool IsNew
        {
            get
            {
                lock (fValues)
                {
                    return fIsNew;
                }
            }
        }

        /// <summary>
        /// True when edits are waiting for a commit.
        /// </summary>
        public bool IsModified
        {
            get
            {
                lock (fValues)
                {
                    return fIsModified;
                }
            }
        }

        /// <summary>
        /// Number of values in the working copy.
        /// </summary>
        /// <exception cref="ObjectDisposedException">The scope has ended.</exception>
        public int Count
        {
            get
            {
                lock (fValues)
                {
                    ObjectDisposedException.ThrowIf(fDisposed, this);
                    return fValues.Count;
                }
            }
        }
    }
}

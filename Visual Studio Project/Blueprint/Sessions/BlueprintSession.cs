// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using System.Data;
using System.Text;
using Snapshot = Blueprint.Sessions.Stores.AbstractSessionStore.Snapshot;

namespace Blueprint.Sessions
{
    /// <summary>
    /// Holds the typed values of one session. Each caller edits its own copy and explicitly saves it.
    /// </summary>
    public sealed class BlueprintSession
    {
        private const byte FORMAT_VERSION = 1;
        private static readonly UTF8Encoding fEncoding = new UTF8Encoding(false, true);
        private readonly BlueprintSessionSector fSector;
        private readonly string fID;
        private readonly TimeProvider fClock;
        private readonly Dictionary<string, object> fValues = new Dictionary<string, object>(StringComparer.Ordinal);
        private Snapshot fSnapshot;
        private bool fIsNew;
        private bool fIsModified;
        private bool fIsDeleted;
        private bool fWriteInProgress;

        /// <summary>
        /// Opens a private working copy of a reserved or loaded session.
        /// </summary>
        /// <param name="sector">Registered storage and expiration policy.</param>
        /// <param name="id">Session identifier within the sector.</param>
        /// <param name="clock">Clock used by the manager.</param>
        /// <param name="snapshot">Stored version and values.</param>
        /// <param name="isNew">True when the manager just reserved the key.</param>
        /// <exception cref="InvalidDataException">The payload has an unknown format or invalid values.</exception>
        internal BlueprintSession(BlueprintSessionSector sector, string id, TimeProvider clock, Snapshot snapshot, bool isNew)
        {
            fSector = sector;
            fID = id;
            fClock = clock;
            fSnapshot = snapshot;
            fIsNew = isNew;
            Deserialize(snapshot.Data);
        }

        /// <summary>
        /// Persists all pending edits in one conditional write. A clean session requires no storage access.
        /// </summary>
        /// <param name="cancellationToken">Cancels the write.</param>
        /// <returns>A task that completes after the store accepts the new version.</returns>
        /// <exception cref="DBConcurrencyException">The record changed, expired or was deleted. Pending edits remain available.</exception>
        /// <exception cref="InvalidOperationException">The session was deleted or another write is in progress.</exception>
        /// <exception cref="EncoderFallbackException">A key or value contains invalid UTF-16.</exception>
        /// <exception cref="OperationCanceledException">The write was canceled.</exception>
        public async Task SaveAsync(CancellationToken cancellationToken = default)
        {
            Snapshot next;
            lock (fValues)
            {
                EnsureWritable();
                if (!fIsModified)
                {
                    return;
                }

                cancellationToken.ThrowIfCancellationRequested();
                DateTime now = fClock.GetUtcNow().UtcDateTime;
                DateTime expiration = fSector.CalculateExpiration(fSnapshot.CreatedAtUTC, now);
                if (expiration <= now)
                {
                    throw new DBConcurrencyException("The absolute lifetime of the session has elapsed.");
                }

                next = new Snapshot(Serialize(), Guid.NewGuid(), fSnapshot.CreatedAtUTC, now, expiration);
                fWriteInProgress = true;
            }

            try
            {
                if (!await fSector.Store.TrySaveAsync(fSector.Name, fID, fSnapshot.Version, next, cancellationToken).ConfigureAwait(false))
                {
                    throw new DBConcurrencyException("The session changed, expired or was deleted. Reload before reapplying your edits.");
                }

                fSnapshot = next;
                fIsNew = false;
                fIsModified = false;
            }
            finally
            {
                lock (fValues)
                {
                    fWriteInProgress = false;
                }
            }
        }

        /// <summary>
        /// Permanently removes this version from the store and clears its local values.
        /// </summary>
        /// <param name="cancellationToken">Cancels deletion.</param>
        /// <returns>A task that completes when the session is deleted.</returns>
        /// <exception cref="DBConcurrencyException">Another caller changed or removed this version.</exception>
        /// <exception cref="InvalidOperationException">The session was deleted or another write is in progress.</exception>
        /// <exception cref="OperationCanceledException">Deletion was canceled.</exception>
        public async Task DeleteAsync(CancellationToken cancellationToken = default)
        {
            lock (fValues)
            {
                EnsureWritable();
                fWriteInProgress = true;
            }

            try
            {
                if (!await fSector.Store.TryDeleteAsync(fSector.Name, fID, fSnapshot.Version, cancellationToken).ConfigureAwait(false))
                {
                    throw new DBConcurrencyException("The session changed or was already deleted.");
                }

                lock (fValues)
                {
                    fValues.Clear();
                    fIsModified = false;
                    fIsNew = false;
                    fIsDeleted = true;
                }
            }
            finally
            {
                lock (fValues)
                {
                    fWriteInProgress = false;
                }
            }
        }

        /// <summary>
        /// Checks for a case-sensitive key in the working copy.
        /// </summary>
        /// <param name="key">The key to find.</param>
        /// <returns>True when the key is present.</returns>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        public bool ContainsKey(string key)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            lock (fValues)
            {
                return fValues.ContainsKey(key);
            }
        }

        /// <summary>
        /// Removes a local value and marks an actual removal for the next save.
        /// </summary>
        /// <param name="key">The key to remove.</param>
        /// <returns>True if the key existed.</returns>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        /// <exception cref="InvalidOperationException">The session was deleted or a write is in progress.</exception>
        public bool RemoveValue(string key)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            lock (fValues)
            {
                EnsureWritable();
                bool removed = fValues.Remove(key);
                fIsModified |= removed;
                return removed;
            }
        }

        /// <summary>
        /// Removes all local values while retaining the sector and ID.
        /// </summary>
        /// <exception cref="InvalidOperationException">The session was deleted or a write is in progress.</exception>
        public void Clear()
        {
            lock (fValues)
            {
                EnsureWritable();
                fIsModified |= fValues.Count != 0;
                fValues.Clear();
            }
        }

        /// <summary>
        /// Prevents edits to a deleted session or to a snapshot currently being committed.
        /// </summary>
        /// <exception cref="InvalidOperationException">The handle no longer accepts changes.</exception>
        private void EnsureWritable()
        {
            if (fIsDeleted || fWriteInProgress)
            {
                throw new InvalidOperationException("The session was deleted or a write is in progress.");
            }
        }

        /// <summary>
        /// Serializes the closed set of value types using a format version and an explicit tag per entry.
        /// </summary>
        /// <returns>A binary payload independent of the current culture.</returns>
        /// <exception cref="EncoderFallbackException">The text cannot be encoded as UTF-8.</exception>
        /// <exception cref="InvalidOperationException">An unsupported type was inserted.</exception>
        private byte[] Serialize()
        {
            using (MemoryStream stream = new MemoryStream())
            {
                using (BinaryWriter writer = new BinaryWriter(stream, fEncoding, leaveOpen: true))
                {
                    writer.Write(FORMAT_VERSION);
                    foreach (KeyValuePair<string, object> pair in fValues)
                    {
                        writer.Write(pair.Key);
                        switch (pair.Value)
                        {
                            case string value:
                                writer.Write((byte)EValueType.String);
                                writer.Write(value);
                                break;
                            case int value:
                                writer.Write((byte)EValueType.Int);
                                writer.Write(value);
                                break;
                            case long value:
                                writer.Write((byte)EValueType.Long);
                                writer.Write(value);
                                break;
                            case double value:
                                writer.Write((byte)EValueType.Double);
                                writer.Write(value);
                                break;
                            case decimal value:
                                writer.Write((byte)EValueType.Decimal);
                                writer.Write(value);
                                break;
                            case bool value:
                                writer.Write((byte)EValueType.Bool);
                                writer.Write(value);
                                break;
                            case byte value:
                                writer.Write((byte)EValueType.Byte);
                                writer.Write(value);
                                break;
                            case byte[] value:
                                writer.Write((byte)EValueType.ByteArray);
                                writer.Write(value.Length);
                                writer.Write(value);
                                break;
                            default:
                                throw new InvalidOperationException("Unsupported session value type.");
                        }
                    }
                }
                return stream.ToArray();
            }
        }

        /// <summary>
        /// Reads an empty reservation or a versioned payload without resolving any application types.
        /// </summary>
        /// <param name="data">Stored payload.</param>
        /// <exception cref="InvalidDataException">The version, key, tag or value is invalid.</exception>
        private void Deserialize(byte[] data)
        {
            if (data.Length == 0)
            {
                return;
            }

            using (MemoryStream stream = new MemoryStream(data, writable: false))
            {
                using (BinaryReader reader = new BinaryReader(stream, fEncoding))
                {
                    try
                    {
                        if (reader.ReadByte() != FORMAT_VERSION)
                        {
                            throw new InvalidDataException("Unknown session format.");
                        }

                        while (stream.Position < stream.Length)
                        {
                            string key = reader.ReadString();
                            if (key.Length == 0 || !fValues.TryAdd(key, ReadValue(reader)))
                            {
                                throw new InvalidDataException("Invalid or duplicate session key.");
                            }
                        }
                    }
                    catch (Exception exception) when (exception is EndOfStreamException or ArgumentException or FormatException)
                    {
                        throw new InvalidDataException("Invalid session payload.", exception);
                    }
                }
            }
        }

        /// <summary>
        /// Reads one tagged value and checks lengths before allocating binary buffers.
        /// </summary>
        /// <param name="reader">Reader positioned at a type tag.</param>
        /// <returns>The decoded value in its original type.</returns>
        /// <exception cref="InvalidDataException">A type tag, length or Boolean is invalid.</exception>
        /// <exception cref="IOException">A value is truncated or malformed.</exception>
        private static object ReadValue(BinaryReader reader)
        {
            switch ((EValueType)reader.ReadByte())
            {
                case EValueType.String:
                    return reader.ReadString();
                case EValueType.Int:
                    return reader.ReadInt32();
                case EValueType.Long:
                    return reader.ReadInt64();
                case EValueType.Double:
                    return reader.ReadDouble();
                case EValueType.Decimal:
                    return reader.ReadDecimal();
                case EValueType.Bool:
                    byte flag = reader.ReadByte();
                    if (flag > 1)
                    {
                        throw new InvalidDataException("Invalid Boolean value.");
                    }
                    return flag == 1;
                case EValueType.Byte:
                    return reader.ReadByte();
                case EValueType.ByteArray:
                    int length = reader.ReadInt32();
                    if (length < 0 || length > reader.BaseStream.Length - reader.BaseStream.Position)
                    {
                        throw new InvalidDataException("Invalid byte array length.");
                    }
                    return reader.ReadBytes(length);
                default:
                    throw new InvalidDataException("Unknown session value type.");
            }
        }

        /// <summary>
        /// Updates a local value only when its type or contents change.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <param name="value">One of the supported non-null values.</param>
        /// <exception cref="ArgumentException">The key is null or empty, or the value is null.</exception>
        /// <exception cref="InvalidOperationException">The session was deleted or a write is in progress.</exception>
        private void SetItem(string key, object value)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentNullException.ThrowIfNull(value);
            lock (fValues)
            {
                EnsureWritable();
                fValues.TryGetValue(key, out object? current);
                if (value is byte[] bytes)
                {
                    if (current is byte[] previous && previous.AsSpan().SequenceEqual(bytes))
                    {
                        return;
                    }
                    value = bytes.ToArray();
                }
                else if (value.Equals(current))
                {
                    return;
                }

                fValues[key] = value;
                fIsModified = true;
            }
        }

        /// <summary>
        /// Reads a local value without any implicit conversions.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <returns>The stored object or null when absent.</returns>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        private object? GetItem(string key)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            lock (fValues)
            {
                fValues.TryGetValue(key, out object? value);
                return value;
            }
        }

        /// <summary>
        /// Stages a string value for the next save.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <param name="value">The value to store.</param>
        /// <exception cref="ArgumentException">The key is null or empty, or the value is null.</exception>
        /// <exception cref="InvalidOperationException">The session was deleted or a write is in progress.</exception>
        public void SetValue(string key, string value)
        {
            SetItem(key, value);
        }

        /// <summary>
        /// Stages an int value for the next save.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <param name="value">The value to store.</param>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        /// <exception cref="InvalidOperationException">The session was deleted or a write is in progress.</exception>
        public void SetValue(string key, int value)
        {
            SetItem(key, value);
        }

        /// <summary>
        /// Stages a long value for the next save.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <param name="value">The value to store.</param>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        /// <exception cref="InvalidOperationException">The session was deleted or a write is in progress.</exception>
        public void SetValue(string key, long value)
        {
            SetItem(key, value);
        }

        /// <summary>
        /// Stages a double value for the next save.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <param name="value">The value to store.</param>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        /// <exception cref="InvalidOperationException">The session was deleted or a write is in progress.</exception>
        public void SetValue(string key, double value)
        {
            SetItem(key, value);
        }

        /// <summary>
        /// Stages a decimal value for the next save.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <param name="value">The value to store.</param>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        /// <exception cref="InvalidOperationException">The session was deleted or a write is in progress.</exception>
        public void SetValue(string key, decimal value)
        {
            SetItem(key, value);
        }

        /// <summary>
        /// Stages a bool value for the next save.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <param name="value">The value to store.</param>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        /// <exception cref="InvalidOperationException">The session was deleted or a write is in progress.</exception>
        public void SetValue(string key, bool value)
        {
            SetItem(key, value);
        }

        /// <summary>
        /// Stages a byte value for the next save.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <param name="value">The value to store.</param>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        /// <exception cref="InvalidOperationException">The session was deleted or a write is in progress.</exception>
        public void SetValue(string key, byte value)
        {
            SetItem(key, value);
        }

        /// <summary>
        /// Stages a byte[] value for the next save and copies the input buffer.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <param name="value">The value to store.</param>
        /// <exception cref="ArgumentException">The key is null or empty, or the value is null.</exception>
        /// <exception cref="InvalidOperationException">The session was deleted or a write is in progress.</exception>
        public void SetValue(string key, byte[] value)
        {
            SetItem(key, value);
        }

        /// <summary>
        /// Reads the string value from the working copy.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <returns>The value or null if the key is absent.</returns>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        /// <exception cref="InvalidCastException">The key holds a different type.</exception>
        public string? GetString(string key)
        {
            return (string?)GetItem(key);
        }

        /// <summary>
        /// Reads the int value from the working copy.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <returns>The value or null if the key is absent.</returns>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        /// <exception cref="InvalidCastException">The key holds a different type.</exception>
        public int? GetInt(string key)
        {
            return (int?)GetItem(key);
        }

        /// <summary>
        /// Reads the long value from the working copy.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <returns>The value or null if the key is absent.</returns>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        /// <exception cref="InvalidCastException">The key holds a different type.</exception>
        public long? GetLong(string key)
        {
            return (long?)GetItem(key);
        }

        /// <summary>
        /// Reads the double value from the working copy.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <returns>The value or null if the key is absent.</returns>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        /// <exception cref="InvalidCastException">The key holds a different type.</exception>
        public double? GetDouble(string key)
        {
            return (double?)GetItem(key);
        }

        /// <summary>
        /// Reads the decimal value from the working copy.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <returns>The value or null if the key is absent.</returns>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        /// <exception cref="InvalidCastException">The key holds a different type.</exception>
        public decimal? GetDecimal(string key)
        {
            return (decimal?)GetItem(key);
        }

        /// <summary>
        /// Reads the bool value from the working copy.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <returns>The value or null if the key is absent.</returns>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        /// <exception cref="InvalidCastException">The key holds a different type.</exception>
        public bool? GetBool(string key)
        {
            return (bool?)GetItem(key);
        }

        /// <summary>
        /// Reads the byte value from the working copy.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <returns>The value or null if the key is absent.</returns>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        /// <exception cref="InvalidCastException">The key holds a different type.</exception>
        public byte? GetByte(string key)
        {
            return (byte?)GetItem(key);
        }

        /// <summary>
        /// Reads a copy of the binary value from the working copy.
        /// </summary>
        /// <param name="key">Case-sensitive key.</param>
        /// <returns>The value or null if the key is absent.</returns>
        /// <exception cref="ArgumentException">The key is null or empty.</exception>
        /// <exception cref="InvalidCastException">The key holds a different type.</exception>
        public byte[]? GetByteArray(string key)
        {
            return ((byte[]?)GetItem(key))?.ToArray();
        }

        /// <summary>
        /// Gets the ID unique within this sector.
        /// </summary>
        public string ID
        {
            get
            {
                return fID;
            }
        }

        /// <summary>
        /// Gets the sector that owns the session.
        /// </summary>
        public BlueprintSessionSector Sector
        {
            get
            {
                return fSector;
            }
        }

        /// <summary>
        /// Gets the original creation time in UTC.
        /// </summary>
        public DateTime CreatedAtUTC
        {
            get
            {
                return fSnapshot.CreatedAtUTC;
            }
        }

        /// <summary>
        /// Gets the last persisted data write in UTC.
        /// </summary>
        public DateTime LastModifiedUTC
        {
            get
            {
                return fSnapshot.LastModifiedUTC;
            }
        }

        /// <summary>
        /// Gets the UTC deadline observed by this copy.
        /// </summary>
        public DateTime ExpiresAtUTC
        {
            get
            {
                return fSnapshot.ExpiresAtUTC;
            }
        }

        /// <summary>
        /// True for a new reservation until its first data write.
        /// </summary>
        public bool IsNew
        {
            get
            {
                return fIsNew;
            }
        }

        /// <summary>
        /// True while unsaved changes exist.
        /// </summary>
        public bool IsModified
        {
            get
            {
                return fIsModified;
            }
        }

        /// <summary>
        /// Gets the number of local keys.
        /// </summary>
        public int Count
        {
            get
            {
                lock (fValues)
                {
                    return fValues.Count;
                }
            }
        }

        /// <summary>
        /// Persistent type tags in format version one.
        /// </summary>
        private enum EValueType : byte
        {
            String = 1,
            Int = 2,
            Long = 3,
            Double = 4,
            Decimal = 5,
            Bool = 6,
            Byte = 7,
            ByteArray = 8
        }
    }
}

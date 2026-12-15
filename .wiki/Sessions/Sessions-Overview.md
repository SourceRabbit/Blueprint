# BlueprintSessionManager

Use `Blueprint.Sessions` to keep small sets of named values between calls. Share a manager across callers. Give each caller its own `BlueprintSession`. The host decides when to load a session and how to carry its ID between calls. The library has no HTTP dependency.

| Task | API |
| --- | --- |
| [Configure sectors](#configure-sectors) | `RegisterSector`, `ContainsSector`, `getSector` |
| [Create and load](#create-and-load) | `CreateSessionAsync`, `LoadSessionAsync` |
| [Read and edit values](#read-and-edit-values) | `SetValue`, typed getters, `ContainsKey`, `RemoveValue`, `Clear` |
| [Save and delete](#save-and-delete) | `SaveAsync`, `DeleteAsync` |
| [Control expiration](#expiration-and-cleanup) | `DeleteExpiredAsync`, `RegisterCleanupTask` |
| [Choose a store](#storage-providers) | `MemorySessionStore`, `SqlSessionStore`, `AbstractSessionStore` |

## First session

This standalone .NET 10 console example requires a reference to Blueprint. It stores a guest's language and quantity in memory, loads them in a separate copy and deletes the session. It prints `el` and `2` on separate lines.

```csharp
using System;
using Blueprint.Sessions;
using Blueprint.Sessions.Stores;

MemorySessionStore store = new MemorySessionStore();
BlueprintSessionManager manager = new BlueprintSessionManager();
manager.RegisterSector(new BlueprintSessionSector(
    "Guest", store, TimeSpan.FromMinutes(25),
    absoluteLifetime: TimeSpan.FromHours(8),
    refreshInterval: TimeSpan.FromMinutes(5)));

BlueprintSession guest = await manager.CreateSessionAsync("Guest");
guest.SetValue("Language", "el");
guest.SetValue("Quantity", 2);
await guest.SaveAsync();

BlueprintSession? loaded = await manager.LoadSessionAsync("Guest", guest.ID);
if (loaded != null)
{
    Console.WriteLine(loaded.GetString("Language"));
    Console.WriteLine(loaded.GetInt("Quantity"));
    await loaded.DeleteAsync();
}
```

## Configure sectors

Create a `BlueprintSessionManager` at startup. Its optional `TimeProvider` defaults to `TimeProvider.System`. You can supply a clock for tests. The manager reads UTC time, so synchronize the clocks on hosts that share a store.

Call `RegisterSector(BlueprintSessionSector sector)` once per name. A sector groups sessions by name and defines the storage and expiration policy. Two sectors can use the same store and session ID independently. Duplicate registration throws `InvalidOperationException`. Check with `ContainsSector(string name)` or retrieve the configuration with `getSector(string name)`. An unknown sector raises `KeyNotFoundException` on lookup, creation or load.

| Constructor argument | Read-only property | Rule |
| --- | --- | --- |
| `string name` | `Name` | Case-sensitive name up to 128 UTF-16 code units. |
| `AbstractSessionStore store` | `Store` | Provider instance for this sector. |
| `TimeSpan idleTimeout` | `IdleTimeout` | Positive duration since the last recorded activity. |
| `TimeSpan? absoluteLifetime` | `AbsoluteLifetime` | Positive maximum age from creation. The default `null` leaves the age uncapped. |
| `TimeSpan refreshInterval` | `RefreshInterval` | Minimum time between read renewals. Defaults to zero and must be shorter than the idle timeout. |

Names and IDs must be nonblank and free of control characters and surrounding whitespace. Invalid names and IDs raise `ArgumentException`. Invalid durations, including a negative refresh interval, raise `ArgumentOutOfRangeException`.

## Create and load

- `CreateSessionAsync(string sectorName, string? id = null)` reserves an empty session in the store immediately. By default the manager generates a random 36-character ID and retries a collision up to twice. Supply an explicit ID only when your application controls its assignment. IDs are case-sensitive and limited to 256 UTF-16 code units. A duplicate active ID in the same sector raises `InvalidOperationException`.
- `LoadSessionAsync(string sectorName, string id)` returns a new working copy or `null` if the session is missing or expired. A lookup never creates a session. For an unknown client ID, let the manager generate a fresh ID if a new session is needed.

Both operations return a task. Asynchronous operations accept an optional trailing `CancellationToken`. Pass it by name when omitting the ID on creation.

The session exposes its `ID`, `Sector`, `CreatedAtUTC`, `LastModifiedUTC` and `ExpiresAtUTC`. These timestamps describe the stored state observed by this copy. `IsNew` is true on the original copy until its first successful data write. `IsModified` indicates pending changes. `Count` reports the number of local values.

## Read and edit values

Call `SetValue(string key, T value)` using one of the overloads below. Keys are nonempty and case-sensitive. A new value can replace the existing type. Null values are rejected. Getters return `null` for a missing key and throw `InvalidCastException` for a different stored type.

| Value type | Getter | Return type |
| --- | --- | --- |
| `string` | `GetString(key)` | `string?` |
| `int` | `GetInt(key)` | `int?` |
| `long` | `GetLong(key)` | `long?` |
| `double` | `GetDouble(key)` | `double?` |
| `decimal` | `GetDecimal(key)` | `decimal?` |
| `bool` | `GetBool(key)` | `bool?` |
| `byte` | `GetByte(key)` | `byte?` |
| `byte[]` | `GetByteArray(key)` | `byte[]?` |

Arrays are copied on input and output. Pass an edited array back to `SetValue` to record the change. `ContainsKey(key)` checks for a key. `RemoveValue(key)` returns true if it removed an entry. `Clear()` removes all local values and preserves the session ID. These operations work on the local copy.

## Save and delete

**Call `await session.SaveAsync()` to persist edits.** A clean copy skips the store. A modified copy writes all values together and renews its idle deadline. `await session.DeleteAsync()` removes the stored version immediately and prevents further writes through that copy.

If two callers edit the same version, only the first successful save wins. A stale save or delete throws `System.Data.DBConcurrencyException`. Saving an expired session also fails. To handle a conflict, load the session again, check whether it still exists and reapply only changes that still make sense. The failed save leaves local changes available for review.

Await each save or deletion before further edits to that copy. Editing during a write or after deletion raises `InvalidOperationException`.

## Expiration and cleanup

The earlier of the idle deadline and the absolute deadline determines expiration. A load can extend the idle deadline without changing the data version or `LastModifiedUTC`. A zero refresh interval allows renewal on each later load. A positive interval reduces writes on frequently read sessions.

In the example, a session created at 10:00 expires at 10:25. A load at 10:02 leaves the deadline unchanged. A load at 10:05 moves it to 10:30. When refreshes are throttled, the idle timeout counts from the last recorded activity, so a session can expire sooner than a full idle timeout after the last read.

Expired sessions disappear from lookups immediately. Call `await manager.DeleteExpiredAsync()` to remove expired records from registered sectors and get the total as a `long`. For scheduled cleanup call `manager.RegisterCleanupTask(tasks, TimeSpan.FromHours(1))` on a running [BlueprintBackgroundTaskManager](../BackgroundTasks.md). The optional name defaults to `Blueprint.Sessions.Cleanup`. The host owns the scheduler and can run cleanup on one host for a shared database.

## Storage providers

Use the `Blueprint.Sessions.Stores` namespace.

- `new MemorySessionStore()` keeps data for the lifetime of the instance. Managers in one process can share the same instance. Restarting the process loses the data.
- `new SqlSessionStore(sqlConnectionString, databaseName, tableName)` shares sessions across hosts. Use the same SQL Server database, table, sector name and timeout settings on each host. The optional `databaseName` overrides the connection's catalog. Select an existing user database. System databases and `AttachDBFilename` are rejected. The unqualified table name defaults to `BlueprintSessions` in `dbo`.

The SQL provider prepares the table and expiration index on first use. Call `await store.InitializeAsync()` at startup to check access earlier. The account needs permission to create missing objects and to read, insert, update and delete session rows. Initialization and access errors propagate as `SqlException`. The provider manages its own connections and opts out of ambient transactions.

The SQL primary key is the pair `Sector` and `ID`. Rows contain a binary payload, a version token and three UTC timestamps. Cleanup deletes expired rows in batches of 1,000.

## Implement a store

Derive from [AbstractSessionStore](../../Visual%20Studio%20Project/Blueprint/Sessions/Stores/AbstractSessionStore.cs). In another assembly use `protected override` for each operation. Keep the payload in `Snapshot.Data` opaque and treat it as read-only. Compare and update a record atomically across callers.

| Operation | Required behavior |
| --- | --- |
| `ReadAsync` | Return the active snapshot or `null` at the supplied UTC time. |
| `TrySaveAsync` | A null expected version reserves an absent or expired ID. Otherwise require an active matching version. |
| `TryRefreshAsync` | Match the original version and expiry. Extend only the deadline. |
| `TryDeleteAsync` | Remove only the specified version. |
| `DeleteExpiredAsync` | Remove expired records for the supplied sector and return the count. |

## Related topics

[Sessions index](Sessions.md) · [Session Test](../Tests/Tests.md#session-test) · [Background tasks](../BackgroundTasks.md)

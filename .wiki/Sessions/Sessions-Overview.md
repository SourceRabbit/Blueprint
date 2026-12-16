# BlueprintSessionManager

`Blueprint.Sessions.BlueprintSessionManager` is the abstract base for a shared session manager. A call to `StartSessionAsync` returns an independent [BlueprintSession](../../Visual%20Studio%20Project/Blueprint/Sessions/BlueprintSession.cs) working copy. The host carries the `Guid` returned by `BlueprintSession.SessionID` between requests. Convert to and from text at the host boundary, for example when reading a cookie. The library has no HTTP dependency.

## SQL Server

Create one [SqlSessionManager](../../Visual%20Studio%20Project/Blueprint/Sessions/Sql/SqlSessionManager.cs) per application instance. Point all instances at the same existing SQL Server database and table. Use matching timeout and refresh settings. SQL Server supplies the shared UTC clock.

```csharp
using Blueprint.Sessions.Sql;

using (SqlSessionManager manager = new SqlSessionManager(connectionString, databaseName: "Website"))
{
    await manager.InitializeAsync();
    // Keep the manager alive for the lifetime of the application.
}
```

The optional `databaseName` overrides the connection string's `Initial Catalog`. The default table is `dbo.BlueprintSessions`. Pass an unqualified `tableName` to isolate another application in the same database. The manager opens connections as needed and keeps session changes independent of ambient transactions.

Initialization creates a missing table and its expiration index. The account needs permission to create a table in `dbo` for this step. With a provisioned table, grant the application SELECT, INSERT, UPDATE and DELETE. Initialization checks the required columns and primary key. It leaves existing tables unchanged.

For an existing table with fractional timestamps, coordinate the upgrade across all instances. Drop the expiration index, alter both time columns to `datetime2(0) NOT NULL`, then recreate the index on `ExpiresAtUTC`. The conversion loses fractional seconds.

| Column | SQL Server type | Purpose |
| --- | --- | --- |
| SessionID | uniqueidentifier | Primary key |
| Data | varbinary(max) | Serialized values |
| DataVersion | bigint | Starts at zero and increases on each committed change |
| CreatedAtUTC | datetime2(0) | Creation time |
| ExpiresAtUTC | datetime2(0) | Idle deadline, indexed for cleanup |

Each create, load, commit or cleanup batch reads `SYSUTCDATETIME()` once. Creation and commit return the stored timestamps through `OUTPUT INSERTED` in the same round trip. SQL timestamps use whole UTC seconds. For SQL calculations, fractional timeouts and refresh intervals round up to the next whole second. A zero refresh interval stays zero.

After initialization, opening a live session takes one database round trip, including a renewal when due. A new session takes one insert. A well-formed ID that no longer exists or has expired requires a lookup followed by a new insert. A changed session takes one conditional update. Cleanup deletes expired rows in batches of up to 1,000.

### Connection pooling

**Configure connection pooling in the SQL Server connection string** passed as the `sqlConnectionString` argument to `SqlSessionManager`. The constructor has no separate pool settings. If you omit these options, [Microsoft.Data.SqlClient uses its defaults](https://learn.microsoft.com/en-us/sql/connect/ado-net/sql-server-connection-pooling?view=sql-server-ver17#size-each-pool).

| Connection string option | Default | Effect |
| --- | --- | --- |
| `Pooling` | `True` | Reuses physical connections across session operations. |
| `Min Pool Size` | `0` | Sets how many connections the pool keeps open when idle. |
| `Max Pool Size` | `100` | Limits the number of physical connections in each pool. |

For example, to cap the pool at 50 connections, use the following value for `connectionString` in the SQL Server example above. Replace `sql01` with your server name. This example uses Windows authentication.

```text
Server=sql01;Database=Website;Integrated Security=True;Pooling=True;Min Pool Size=0;Max Pool Size=50;
```

With pooling enabled, each operation returns its connection to the pool when it finishes. Managers in the same process can share a pool when their effective connection strings and authentication settings match. Different `Application Name` values create separate pools.

## Open a session

Supply a concrete manager to the following method. It resumes the previous session when possible, increments a visit counter and returns the ID to keep for the next request.

```csharp
using Blueprint.Sessions;
using System;
using System.Threading;
using System.Threading.Tasks;

public static class VisitCounter
{
    /// <summary>
    /// Records a visit in the current session.
    /// </summary>
    /// <param name="manager">Shared session manager.</param>
    /// <param name="previousID">Previously issued ID, or null on the first visit.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>The session ID to retain.</returns>
    /// <exception cref="System.Data.DBConcurrencyException">Another request changed or destroyed the session.</exception>
    public static async Task<Guid> RecordVisitAsync(BlueprintSessionManager manager, Guid? previousID, CancellationToken cancellationToken)
    {
        using (BlueprintSession session = previousID.HasValue ? await manager.StartSessionAsync(previousID.Value, cancellationToken) : await manager.StartSessionAsync(cancellationToken))
        {
            int visits = session.getInt("Visits");
            session.setValue("Visits", visits + 1);
            await manager.CommitSessionAsync(session, cancellationToken);
            return session.SessionID;
        }
    }
}
```

On the first visit, the counter is 1. Calling the method again with the returned ID reads the committed value and stores 2. A first visit, `Guid.Empty`, an unknown ID or an expired ID produces a new empty session with a fresh ID. Always use the returned `SessionID`.

## Manager operations

| Asynchronous call | Effect |
| --- | --- |
| `InitializeAsync()` | Prepare the store and start one cleanup loop. SQL session operations can initialize the manager on demand. |
| `StartSessionAsync()` | Reserve a new, empty `BlueprintSession` immediately. |
| `StartSessionAsync(Guid sessionID)` | Resume a live session or reserve a new one with a fresh ID. |
| `CommitSessionAsync(BlueprintSession session)` | Save pending edits through the manager that opened the working copy. A different manager throws `ArgumentException`. |
| `DestroySessionAsync(Guid sessionID)` | Delete the stored session. Return false for an empty or missing ID. |

The four session operations accept an optional final `CancellationToken`. `InitializeAsync()` takes no arguments. Canceling a SQL request while it waits for initialization leaves shared initialization running. After a failed initialization, the next call can try again.

## Read and edit values

Keys are case-sensitive and cannot be empty or whitespace. Use `setValue(key, value)` to stage a non-null value of a supported type. The getters accept an optional default for missing keys. Reading an existing key with the wrong type throws `InvalidCastException`.

| Type | Getter | Default |
| --- | --- | --- |
| `string` | `getString` | Empty string |
| `int` | `getInt` | 0 |
| `long` | `getLong` | 0 |
| `bool` | `getBool` | false |
| `decimal` | `getDecimal` | 0 |

`ContainsKey` checks for a key. `Remove` returns true if it removed one. `Clear` removes all local values and preserves the ID. `Count` reports the number of local values.

## Commit and dispose

`manager.CommitSessionAsync(session)` publishes all pending edits in one conditional write. `session.CommitAsync()` calls the same method on the manager that opened the session. A clean copy skips storage. After a successful write, `IsModified` and `IsNew` are false and `ExpiresAtUTC` reflects the new deadline.

If the stored version changed, expired or was deleted, the commit throws `DBConcurrencyException`. A failed commit leaves local edits available for inspection. Reopen the session and check its ID before deciding whether to reapply any changes. Never copy a previous identity into a replacement session.

Finish each commit before editing again. Leaving the `using` block discards uncommitted changes. To end a session, await `DestroySessionAsync(sessionID)` and discard the client identifier.

## Expiration and cleanup

The base constructor accepts `sessionTimeout` and `refreshInterval`. The default idle timeout is 30 minutes. The default refresh interval is five minutes, or zero when the timeout is five minutes or shorter. A specified interval must be nonnegative and shorter than the timeout.

With the defaults, a session created at 10:00 expires at 10:30. Reading it at 10:04 leaves the deadline unchanged. A read at 10:05 extends it to 10:35. The timeout counts from the last recorded activity. Expired sessions are already unavailable before cleanup runs.

### Automatic cleanup

Each manager starts one asynchronous cleanup loop after storage initialization succeeds. Concurrent calls to `InitializeAsync()` share the same initialization and loop. No task registration is required.

The loop waits 30 seconds before its first cleanup and after each completed pass. A failed cleanup is reported through `System.Diagnostics.Trace` and retried after the next delay.

Each application instance runs its own cleanup. Multiple instances sharing a SQL table can delete expired rows in parallel. Every SQL pass uses the database clock and checks the expiration deadline when deleting. Cleanup adds no queries to a session request.

Keep one manager per shared store in each application. Dispose the manager at shutdown after requests have finished. `Dispose()` cancels the delay or active cleanup and waits for the loop to exit. A disposed manager cannot restart.

## Implement a provider

Derive from [BlueprintSessionManager](../../Visual%20Studio%20Project/Blueprint/Sessions/BlueprintSessionManager.cs). Each provider owns its clock and computes deadlines using `SessionTimeout` and `RefreshInterval`. Use the same time source for all operations on the shared store. The provider generates identifiers, serializes values and handles version conflicts.

Override the four public abstract [session operations](#manager-operations). Call `InitializeAsync()` before accessing storage. Use the protected `CreateWorkingCopy` helper to bind each returned session to your manager.

| Public override | Provider responsibility |
| --- | --- |
| `StartSessionAsync()` | Atomically reserve a new non-empty GUID with empty data and version zero. |
| `StartSessionAsync(Guid sessionID)` | Read a live row and renew only when due. Preserve the version. Issue a new ID if the session is unavailable. |
| `CommitSessionAsync(BlueprintSession session)` | Pass a conditional write to `CommitChangesAsync`. Return the new version and UTC deadline from the callback. Throw `DBConcurrencyException` if the version changed or the row expired or disappeared. |
| `DestroySessionAsync(Guid sessionID)` | Remove the ID regardless of version and report whether it existed. |

The base class coordinates initialization and cleanup. Implement the protected `InitializeStorageAsync` to prepare storage safely when multiple hosts start. Implement `DeleteExpiredSessionsCoreAsync` to delete expired rows using the provider's clock and honor cancellation on shutdown.

## Related topics

[Sessions index](Sessions.md) · [Session Manager Test](../Tests/Tests.md#session-manager-test) · [Sessions Performance Test](../Tests/Tests.md#sessions-performance-test) · [Wiki home](../README.md)

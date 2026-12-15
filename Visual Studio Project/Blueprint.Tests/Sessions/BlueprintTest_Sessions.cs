// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Fundamentals;
using Blueprint.Sessions;
using Blueprint.Sessions.Sql;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Diagnostics;
using SessionRow = (byte[] Data, long Version, System.DateTime CreatedAtUTC, System.DateTime ExpiresAtUTC);

namespace Blueprint.Tests.Sessions
{
    /// <summary>
    /// Exercises the public session API with two managers sharing a test store.
    /// </summary>
    public sealed class BlueprintTest_Sessions : BlueprintTest
    {
        /// <summary>
        /// Creates a session test for the server selected in the runner.
        /// </summary>
        /// <param name="connectionString">The runner's SQL Server connection string.</param>
        public BlueprintTest_Sessions(string connectionString) : base(connectionString)
        {
        }

        /// <summary>
        /// Checks the session contract inside the runner's database lifetime.
        /// </summary>
        /// <returns>Test duration in milliseconds, excluding database creation and removal.</returns>
        /// <exception cref="InvalidOperationException">A session contract check failed.</exception>
        /// <exception cref="Microsoft.Data.SqlClient.SqlException">The database operation failed.</exception>
        public override long Run()
        {
            DeleteDB();
            InitializeDB(new List<Type>(), [new BlueprintLanguage(1, string.Empty)]);
            try
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                Task.Run(() => CheckSessionsAsync(ConnectionString, DatabaseName)).GetAwaiter().GetResult();
                stopwatch.Stop();
                return stopwatch.ElapsedMilliseconds;
            }
            finally
            {
                DeleteDB();
            }
        }

        /// <summary>
        /// Checks the public manager API across two instances with independent working copies.
        /// </summary>
        /// <param name="connectionString">SQL Server connection for the test.</param>
        /// <param name="databaseName">Dedicated database created by the runner.</param>
        /// <returns>The completion of the session checks.</returns>
        /// <exception cref="InvalidOperationException">A session contract check failed.</exception>
        private static async Task CheckSessionsAsync(string connectionString, string databaseName)
        {
            await Task.WhenAll(CheckMemorySessionsAsync(), CheckSqlSessionsAsync(connectionString, databaseName));
        }

        /// <summary>
        /// Verifies the in-memory provider with the real cleanup interval and a controlled expiration clock.
        /// </summary>
        /// <returns>The completion of the in-memory checks.</returns>
        private static async Task CheckMemorySessionsAsync()
        {
            TestClock clock = new TestClock();
            Dictionary<Guid, SessionRow> rows = new Dictionary<Guid, SessionRow>();
            using (TestManager first = new TestManager(rows, clock))
            {
                using (TestManager second = new TestManager(rows, clock))
                {
                    await Task.WhenAll(first.InitializeAsync(), first.InitializeAsync());
                    await first.InitializeAsync();
                    Check(first.Initializations == 1, "The manager initialized more than once.");
                    Check(first.SessionTimeout == TimeSpan.FromMinutes(30) && first.RefreshInterval == TimeSpan.FromMinutes(5), "Unexpected defaults.");
                    Check(second.CleanupInterval == TimeSpan.FromSeconds(30), "Unexpected cleanup interval.");
                    await CheckContractAsync(first, second);
                    await CheckExpirationAsync(first, second, clock);
                }
            }
        }

        /// <summary>
        /// Verifies the SQL session contract and automatic cleanup on a shared table.
        /// </summary>
        /// <param name="connectionString">SQL Server connection for the test.</param>
        /// <param name="databaseName">Dedicated database created by the runner.</param>
        /// <returns>The completion of the SQL checks.</returns>
        private static async Task CheckSqlSessionsAsync(string connectionString, string databaseName)
        {
            using (SqlSessionManager sqlFirst = new SqlSessionManager(connectionString, databaseName))
            {
                using (SqlSessionManager sqlSecond = new SqlSessionManager(connectionString, databaseName))
                {
                    await Task.WhenAll(sqlFirst.InitializeAsync(), sqlSecond.InitializeAsync());
                    await CheckContractAsync(sqlFirst, sqlSecond);
                    await CheckSqlStorageAsync(sqlFirst, sqlSecond, connectionString, databaseName);
                    await CheckSqlExpirationAsync(sqlFirst, sqlSecond, connectionString, databaseName);
                }
            }
        }

        /// <summary>
        /// Checks binary payload size, table isolation and reusing a quoted table name.
        /// </summary>
        /// <param name="first">Manager that creates the session.</param>
        /// <param name="second">Other manager using the default table.</param>
        /// <param name="connectionString">SQL Server connection for the test.</param>
        /// <param name="databaseName">Dedicated test database.</param>
        /// <returns>The completion of the SQL storage checks.</returns>
        /// <exception cref="InvalidOperationException">A SQL storage check failed.</exception>
        private static async Task CheckSqlStorageAsync(SqlSessionManager first, SqlSessionManager second,
            string connectionString, string databaseName)
        {
            string payload = new string('λ', 9000);
            using (BlueprintSession original = await first.SessionStartAsync())
            {
                original.setValue("Payload", payload);
                await original.CommitAsync();
                using (BlueprintSession loaded = await second.SessionStartAsync(original.SessionID))
                {
                    Check(loaded.getString("Payload") == payload, "Large session data was truncated.");
                    Check(loaded.CreatedAtUTC == original.CreatedAtUTC && loaded.CreatedAtUTC.Kind == DateTimeKind.Utc &&
                        loaded.ExpiresAtUTC.Kind == DateTimeKind.Utc, "SQL timestamps changed or lost their UTC kind.");
                    Check(loaded.CreatedAtUTC.Ticks % TimeSpan.TicksPerSecond == 0 &&
                        loaded.ExpiresAtUTC.Ticks % TimeSpan.TicksPerSecond == 0, "SQL timestamps contain fractional seconds.");
                }

                using (SqlSessionManager other = new SqlSessionManager(connectionString, databaseName, "Sessions]Other", TimeSpan.FromMilliseconds(1500)))
                {
                    using (BlueprintSession isolated = await other.SessionStartAsync(original.SessionID))
                    {
                        Check(isolated.IsNew && isolated.SessionID != original.SessionID && isolated.Count == 0, "Session crossed tables.");
                        Check(isolated.ExpiresAtUTC - isolated.CreatedAtUTC == TimeSpan.FromSeconds(2), "Fractional timeout did not round up.");
                        using (SqlSessionManager reopened = new SqlSessionManager(connectionString, databaseName, other.TableName))
                        {
                            Check(await reopened.SessionDestroyAsync(isolated.SessionID), "Could not reopen the custom table.");
                        }
                    }
                }
                Check(await first.SessionDestroyAsync(original.SessionID), "Lost the default table session.");
            }
        }

        /// <summary>
        /// Moves only the test row's deadline to exercise renewal and expiry against the database clock.
        /// </summary>
        /// <param name="first">Manager that creates the session.</param>
        /// <param name="second">Other manager using the default table.</param>
        /// <param name="connectionString">SQL Server connection for the test.</param>
        /// <param name="databaseName">Dedicated test database.</param>
        /// <returns>The completion of the SQL expiration checks.</returns>
        /// <exception cref="InvalidOperationException">A deadline or cleanup check failed.</exception>
        /// <exception cref="SqlException">The test database operation failed.</exception>
        private static async Task CheckSqlExpirationAsync(SqlSessionManager first, SqlSessionManager second,
            string connectionString, string databaseName)
        {
            SqlConnectionStringBuilder builder = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = databaseName };
            using (SqlConnection connection = new SqlConnection(builder.ConnectionString))
            {
                await connection.OpenAsync();
                using (SqlCommand schema = connection.CreateCommand())
                {
                    schema.CommandText = """
                        SELECT COUNT(*) FROM sys.columns
                        WHERE object_id = OBJECT_ID(N'dbo.BlueprintSessions')
                          AND name IN (N'CreatedAtUTC', N'ExpiresAtUTC')
                          AND system_type_id = TYPE_ID(N'datetime2') AND scale = 0;
                        """;
                    Check(await schema.ExecuteScalarAsync() is 2, "Both session timestamps must use datetime2(0).");
                }

                using (BlueprintSession original = await first.SessionStartAsync())
                {
                    Check(original.ExpiresAtUTC - original.CreatedAtUTC == first.SessionTimeout, "Incorrect initial timeout.");
                    using (BlueprintSession early = await second.SessionStartAsync(original.SessionID))
                    {
                        Check(early.ExpiresAtUTC == original.ExpiresAtUTC, "SQL renewed too soon.");
                    }

                    using (SqlCommand command = connection.CreateCommand())
                    {
                        command.CommandText = """
                            UPDATE dbo.BlueprintSessions SET ExpiresAtUTC = DATEADD(MINUTE, @minutes, SYSUTCDATETIME())
                            WHERE SessionID = @id;
                            """;
                        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = Guid.Parse(original.SessionID);
                        SqlParameter minutes = command.Parameters.Add("@minutes", SqlDbType.Int);
                        minutes.Value = 1;
                        Check(await command.ExecuteNonQueryAsync() == 1, "Failed to make the session due for renewal.");
                        using (BlueprintSession due = await second.SessionStartAsync(original.SessionID))
                        {
                            Check(!due.IsNew && due.ExpiresAtUTC >= original.ExpiresAtUTC, "SQL renewal failed.");
                        }
                        original.setValue("Key", 1);
                        await original.CommitAsync();
                        using (BlueprintSession saved = await second.SessionStartAsync(original.SessionID))
                        {
                            Check(original.ExpiresAtUTC == saved.ExpiresAtUTC && saved.getInt("Key") == 1, "SQL commit metadata mismatch.");
                        }
                        minutes.Value = 0;
                        Check(await command.ExecuteNonQueryAsync() == 1, "Failed to expire the session.");
                    }

                    original.setValue("Key", 2);
                    await ExpectAsync<DBConcurrencyException>(() => original.CommitAsync());
                    using (BlueprintSession fresh = await second.SessionStartAsync(original.SessionID))
                    {
                        Check(fresh.IsNew && fresh.SessionID != original.SessionID && fresh.Count == 0, "Expired SQL session was reused.");
                        using (SqlCommand remaining = connection.CreateCommand())
                        {
                            remaining.CommandText = "SELECT COUNT(*) FROM dbo.BlueprintSessions WHERE SessionID = @id;";
                            remaining.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = Guid.Parse(original.SessionID);
                            await Task.Delay(first.CleanupInterval);
                            using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                            {
                                while (await remaining.ExecuteScalarAsync(timeout.Token) is 1)
                                {
                                    await Task.Delay(250, timeout.Token);
                                }
                            }
                        }
                        Check(await second.SessionDestroyAsync(fresh.SessionID), "SQL cleanup deleted an active session.");
                    }
                }
            }
        }

        /// <summary>
        /// Applies the same session contract to memory and SQL Server.
        /// </summary>
        /// <param name="first">First manager.</param>
        /// <param name="second">Other manager sharing the store.</param>
        /// <returns>The completion of the shared contract checks.</returns>
        /// <exception cref="InvalidOperationException">A session contract check failed.</exception>
        private static async Task CheckContractAsync(BlueprintSessionManager first, BlueprintSessionManager second)
        {
            string unknown = Guid.NewGuid().ToString("D");
            string id;
            using (BlueprintSession guest = await first.SessionStartAsync(unknown))
            {
                id = guest.SessionID;
                Check(id != unknown && Guid.TryParseExact(id, "D", out _), "The manager adopted a client-supplied ID.");
                Check(guest.IsNew && guest.Count == 0 && !guest.IsModified, "Incorrect initial state.");
                await guest.CommitAsync();
                if (first is TestManager memory)
                {
                    Check(memory.Writes == 0, "A clean copy reached storage.");
                }
                guest.setValue("uncommitted", "discard");
            }

            using (BlueprintSession session = await second.SessionStartAsync(id))
            {
                Check(!session.IsNew && session.SessionID == id && session.Count == 0, "Disposal saved an edit or lost the reservation.");
                Check(session.getInt("UserID") == 0 && session.getString("missing", "default") == "default", "Incorrect defaults.");
                session.setValue("UserID", 152);
                session.setValue("Name", "Καλημέρα 🌍");
                session.setValue("name", string.Empty);
                session.setValue("Number", long.MaxValue);
                session.setValue("Price", 123456789.01234567890123456789m);
                session.setValue("Enabled", true);
                Expect<ArgumentException>(() => session.setValue("bad", new object()));
                Expect<InvalidCastException>(() => session.getLong("UserID"));
                await ExpectAsync<OperationCanceledException>(() => session.CommitAsync(new CancellationToken(true)));
                Check(session.IsModified, "Cancellation lost pending changes.");
                if (second is TestManager beforeWrite)
                {
                    Check(beforeWrite.Writes == 0, "Cancellation changed the stored session.");
                }
                await session.CommitAsync();
                session.setValue("Enabled", true);
                Check(!session.Remove("absent") && !session.IsModified, "No-op edits marked the session dirty.");
                await session.CommitAsync();
                if (second is TestManager afterWrite)
                {
                    Check(afterWrite.Writes == 1, "Expected one write for all values.");
                }
            }

            using (BlueprintSession current = await first.SessionStartAsync(id))
            {
                Check(current.Count == 6 && current.getInt("UserID") == 152, "The ID did not round-trip.");
                Check(current.getString("Name") == "Καλημέρα 🌍" && current.getString("name") == "", "Case-sensitive text mismatch.");
                Check(current.getLong("Number") == long.MaxValue && current.getBool("Enabled"), "Long or Boolean mismatch.");
                Check(current.getDecimal("Price") == 123456789.01234567890123456789m, "Decimal mismatch.");
                Check(current.Remove("Name"), "Removal failed.");
                await current.CommitAsync();
                current.Clear();
                await current.CommitAsync();
            }

            using (BlueprintSession cleared = await first.SessionStartAsync(id))
            {
                Check(cleared.Count == 0 && cleared.SessionID == id, "Clear did not preserve the empty session.");
            }

            await CheckWritersAsync(first, second, id);
            using (BlueprintSession stale = await second.SessionStartAsync(id))
            {
                Check(await first.SessionDestroyAsync(id), "Failed to delete the session.");
                Check(!await second.SessionDestroyAsync(id), "The same session was deleted twice.");
                stale.setValue("UserID", 1);
                await ExpectAsync<DBConcurrencyException>(() => stale.CommitAsync());
                Check(stale.IsModified, "Failed commit lost pending edits.");
            }
            using (BlueprintSession replacement = await first.SessionStartAsync(id))
            {
                Check(replacement.IsNew && replacement.SessionID != id && replacement.Count == 0, "Destroyed session was reused.");
                await first.SessionDestroyAsync(replacement.SessionID);
            }
        }

        /// <summary>
        /// Releases eight callers that loaded the same version before any writer started.
        /// </summary>
        /// <param name="first">First manager.</param>
        /// <param name="second">Other manager sharing the store.</param>
        /// <param name="id">Active session identifier.</param>
        /// <returns>The completion of the writes and the verification read.</returns>
        /// <exception cref="InvalidOperationException">More or fewer than one writer succeeded.</exception>
        private static async Task CheckWritersAsync(BlueprintSessionManager first, BlueprintSessionManager second, string id)
        {
            TaskCompletionSource release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            List<Task<bool>> attempts = new List<Task<bool>>();
            try
            {
                for (int index = 0; index < 8; index++)
                {
                    BlueprintSessionManager manager = index % 2 == 0 ? first : second;
                    BlueprintSession copy = await manager.SessionStartAsync(id);
                    attempts.Add(TryCommitAsync(copy, index, release.Task));
                }
            }
            finally
            {
                release.SetResult();
            }
            bool[] results = await Task.WhenAll(attempts);
            Check(results.Count(success => success) == 1, "The same version was not committed exactly once.");
            using (BlueprintSession saved = await first.SessionStartAsync(id))
            {
                Check(saved.getInt("Writer", -1) == Array.IndexOf(results, true), "The stored writer did not match the winner.");
            }
        }

        /// <summary>
        /// Attempts one write once all working copies are ready.
        /// </summary>
        /// <param name="copy">Independent working copy owned by this writer.</param>
        /// <param name="index">Writer number.</param>
        /// <param name="start">Signal to begin writing.</param>
        /// <returns>True when the version was accepted.</returns>
        private static async Task<bool> TryCommitAsync(BlueprintSession copy, int index, Task start)
        {
            using (BlueprintSession session = copy)
            {
                session.setValue("Writer", index);
                await start;
                try
                {
                    await session.CommitAsync();
                    return true;
                }
                catch (DBConcurrencyException)
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Verifies the renewal threshold, expiration boundary and automatic cleanup.
        /// </summary>
        /// <param name="first">Manager that creates the session.</param>
        /// <param name="second">Manager that reads the session.</param>
        /// <param name="clock">Clock shared by both managers.</param>
        /// <returns>A task that completes after the expiration and cleanup checks.</returns>
        /// <exception cref="InvalidOperationException">A deadline or cleanup count was incorrect.</exception>
        private static async Task CheckExpirationAsync(TestManager first, TestManager second, TestClock clock)
        {
            using (BlueprintSession original = await first.SessionStartAsync())
            {
                DateTime initial = original.ExpiresAtUTC;
                clock.Advance(4);
                using (BlueprintSession early = await second.SessionStartAsync(original.SessionID))
                {
                    Check(early.ExpiresAtUTC == initial, "Renewed too soon.");
                }
                clock.Advance(1);
                using (BlueprintSession due = await second.SessionStartAsync(original.SessionID))
                {
                    Check(due.ExpiresAtUTC == initial.AddMinutes(5), "Missed renewal boundary.");
                }

                original.setValue("Key", 1);
                await original.CommitAsync();
                Check(!original.IsNew && original.ExpiresAtUTC == initial.AddMinutes(5), "Commit did not update metadata.");
                clock.Advance(30);
                original.setValue("Key", 2);
                await ExpectAsync<DBConcurrencyException>(() => original.CommitAsync());
                using (BlueprintSession fresh = await second.SessionStartAsync(original.SessionID))
                {
                    Check(fresh.IsNew && fresh.SessionID != original.SessionID && fresh.Count == 0, "Expired ID was reused.");
                    Task<long> cleanup = await Task.WhenAny(first.fCleanup.Task, second.fCleanup.Task)
                        .WaitAsync(first.CleanupInterval + TimeSpan.FromSeconds(10));
                    long deleted = await cleanup;
                    Check(deleted == 1 && !await second.SessionDestroyAsync(original.SessionID), "Automatic cleanup missed the expired row.");
                    Check(await second.SessionDestroyAsync(fresh.SessionID), "Cleanup deleted an active session.");
                }
            }
        }

        /// <summary>
        /// Reports a failed contract check.
        /// </summary>
        /// <param name="condition">Expected condition.</param>
        /// <param name="message">Failure detail.</param>
        /// <exception cref="InvalidOperationException">The condition is false.</exception>
        private static void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        /// <summary>
        /// Requires a specific exception from a synchronous call.
        /// </summary>
        /// <typeparam name="TException">Expected exception type.</typeparam>
        /// <param name="action">Operation under test.</param>
        /// <exception cref="InvalidOperationException">The expected exception was absent.</exception>
        private static void Expect<TException>(Action action) where TException : Exception
        {
            try
            {
                action();
            }
            catch (TException)
            {
                return;
            }
            throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
        }

        /// <summary>
        /// Requires a specific exception from an asynchronous call.
        /// </summary>
        /// <typeparam name="TException">Expected exception type.</typeparam>
        /// <param name="action">Operation under test.</param>
        /// <returns>The completed assertion.</returns>
        /// <exception cref="InvalidOperationException">The expected exception was absent.</exception>
        private static async Task ExpectAsync<TException>(Func<Task> action) where TException : Exception
        {
            try
            {
                await action();
            }
            catch (TException)
            {
                return;
            }
            throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
        }

        /// <summary>
        /// Gets the dedicated runner database.
        /// </summary>
        protected override string DatabaseName
        {
            get
            {
                return "BlueprintSessionsTest";
            }
        }

        /// <summary>
        /// Models atomic storage operations for tests without adding a production provider.
        /// </summary>
        private sealed class TestManager : BlueprintSessionManager
        {
            internal readonly TaskCompletionSource<long> fCleanup = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly Dictionary<Guid, SessionRow> fRows;
            private readonly TestClock fClock;
            private int fInitializations;
            private int fWrites;

            /// <summary>
            /// Shares stored rows and time with peer instances.
            /// </summary>
            /// <param name="rows">Test data protected by a common lock.</param>
            /// <param name="clock">Clock for expiration checks.</param>
            internal TestManager(Dictionary<Guid, SessionRow> rows, TestClock clock)
            {
                fRows = rows;
                fClock = clock;
            }

            /// <inheritdoc/>
            protected override Task InitializeStorageAsync()
            {
                fInitializations++;
                return Task.CompletedTask;
            }

            /// <inheritdoc/>
            protected override Task<(DateTime CreatedAtUTC, DateTime ExpiresAtUTC)?> CreateSessionAsync(
                Guid sessionID, CancellationToken cancellationToken)
            {
                lock (fRows)
                {
                    DateTime now = fClock.GetUtcNow();
                    DateTime expires = now.Add(SessionTimeout);
                    bool created = fRows.TryAdd(sessionID, (Array.Empty<byte>(), 0, now, expires));
                    return Task.FromResult<(DateTime, DateTime)?>(created ? (now, expires) : null);
                }
            }

            /// <inheritdoc/>
            protected override Task<SessionRow?> LoadSessionAsync(Guid sessionID, CancellationToken cancellationToken)
            {
                lock (fRows)
                {
                    DateTime nowUTC = fClock.GetUtcNow();
                    if (!fRows.TryGetValue(sessionID, out SessionRow row) || row.ExpiresAtUTC <= nowUTC)
                    {
                        return Task.FromResult<SessionRow?>(null);
                    }
                    DateTime expiresAtUTC = nowUTC.Add(SessionTimeout);
                    if (row.ExpiresAtUTC <= expiresAtUTC.Subtract(RefreshInterval) && row.ExpiresAtUTC < expiresAtUTC)
                    {
                        row.ExpiresAtUTC = expiresAtUTC;
                        fRows[sessionID] = row;
                    }
                    return Task.FromResult<SessionRow?>(row);
                }
            }

            /// <inheritdoc/>
            protected override Task<(long DataVersion, DateTime ExpiresAtUTC)?> CommitSessionAsync(
                Guid sessionID, long expectedVersion, byte[] data, CancellationToken cancellationToken)
            {
                lock (fRows)
                {
                    DateTime nowUTC = fClock.GetUtcNow();
                    if (!fRows.TryGetValue(sessionID, out SessionRow row) || row.Version != expectedVersion || row.ExpiresAtUTC <= nowUTC)
                    {
                        return Task.FromResult<(long, DateTime)?>(null);
                    }
                    DateTime expiresAtUTC = nowUTC.Add(SessionTimeout);
                    fWrites++;
                    fRows[sessionID] = (data, row.Version + 1, row.CreatedAtUTC, expiresAtUTC);
                    return Task.FromResult<(long, DateTime)?>((row.Version + 1, expiresAtUTC));
                }
            }

            /// <inheritdoc/>
            protected override Task<bool> DeleteSessionAsync(Guid sessionID, CancellationToken cancellationToken)
            {
                lock (fRows)
                {
                    return Task.FromResult(fRows.Remove(sessionID));
                }
            }

            /// <inheritdoc/>
            protected override Task<long> DeleteExpiredSessionsCoreAsync(CancellationToken cancellationToken)
            {
                lock (fRows)
                {
                    DateTime nowUTC = fClock.GetUtcNow();
                    Guid[] expired = fRows.Where(pair => pair.Value.ExpiresAtUTC <= nowUTC).Select(pair => pair.Key).ToArray();
                    foreach (Guid id in expired)
                    {
                        fRows.Remove(id);
                    }
                    if (expired.Length > 0)
                    {
                        fCleanup.TrySetResult(expired.LongLength);
                    }
                    return Task.FromResult(expired.LongLength);
                }
            }

            /// <summary>
            /// Number of times the storage initializer ran.
            /// </summary>
            internal int Initializations
            {
                get
                {
                    return fInitializations;
                }
            }

            /// <summary>
            /// Number of successful data writes through this instance.
            /// </summary>
            internal int Writes
            {
                get
                {
                    return fWrites;
                }
            }
        }

        /// <summary>
        /// Supplies a reproducible UTC instant with sub-millisecond precision.
        /// </summary>
        private sealed class TestClock
        {
            private long fTicks = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(1234567).Ticks;

            /// <summary>
            /// Moves the test clock forward.
            /// </summary>
            /// <param name="minutes">Elapsed minutes.</param>
            public void Advance(int minutes)
            {
                Interlocked.Add(ref fTicks, TimeSpan.FromMinutes(minutes).Ticks);
            }

            /// <summary>
            /// Gets the current test instant.
            /// </summary>
            /// <returns>UTC test time.</returns>
            public DateTime GetUtcNow()
            {
                return new DateTime(Interlocked.Read(ref fTicks), DateTimeKind.Utc);
            }
        }
    }
}

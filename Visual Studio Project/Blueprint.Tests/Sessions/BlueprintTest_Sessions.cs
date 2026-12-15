// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.BackgroundTasks;
using Blueprint.Fundamentals;
using Blueprint.Sessions;
using Blueprint.Sessions.Stores;
using System.Data;
using System.Diagnostics;

namespace Blueprint.Tests.Sessions
{
    /// <summary>
    /// Exercises the public session API with shared memory and two independent SQL clients.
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
        /// Runs the same contract against both stores inside the runner's database lifetime.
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
                MemorySessionStore memory = new MemorySessionStore();
                CheckStoresAsync(memory, memory).GetAwaiter().GetResult();

                SqlSessionStore first = new SqlSessionStore(ConnectionString, DatabaseName);
                SqlSessionStore second = new SqlSessionStore(ConnectionString, DatabaseName);
                Task.WhenAll(first.InitializeAsync(), second.InitializeAsync()).GetAwaiter().GetResult();
                CheckStoresAsync(first, second).GetAwaiter().GetResult();
                stopwatch.Stop();
                return stopwatch.ElapsedMilliseconds;
            }
            finally
            {
                DeleteDB();
            }
        }

        /// <summary>
        /// Runs a pair of callers with a shared clock so expiration checks need no delays.
        /// </summary>
        /// <param name="first">Provider used to create the sessions.</param>
        /// <param name="second">Provider reading the same backing store.</param>
        /// <returns>The completion of all checks.</returns>
        /// <exception cref="InvalidOperationException">One of the providers violated the contract.</exception>
        private static async Task CheckStoresAsync(AbstractSessionStore first, AbstractSessionStore second)
        {
            TestClock clock = new TestClock();
            BlueprintSessionManager owner = CreateManager(first, clock);
            BlueprintSessionManager peer = CreateManager(second, clock);
            Check(owner.ContainsSector("Guest") && !owner.ContainsSector("guest"), "Sector names must be case-sensitive.");
            Expect<InvalidOperationException>(() => owner.RegisterSector(owner.getSector("Guest")));
            Expect<ArgumentOutOfRangeException>(() => new BlueprintSessionSector("Invalid", first, TimeSpan.Zero));
            Expect<ArgumentOutOfRangeException>(() => new BlueprintSessionSector("Invalid", first, TimeSpan.FromMinutes(1), refreshInterval: TimeSpan.FromMinutes(1)));
            Check(await peer.LoadSessionAsync("Guest", "unseen") == null, "A lookup created a missing session.");

            BlueprintSession generated = await owner.CreateSessionAsync("Guest");
            Check(Guid.TryParseExact(generated.ID, "D", out _) && generated.ID.Length == 36, "Invalid generated ID.");
            Check(generated.IsNew && !generated.IsModified && generated.Count == 0, "Incorrect state of an empty reservation.");
            BlueprintSession reservation = await LoadAsync(peer, generated.ID);
            Check(!reservation.IsNew && reservation.Count == 0, "The empty reservation was lost.");
            await generated.DeleteAsync();
            Check(await peer.LoadSessionAsync("Guest", generated.ID) == null, "Deletion failed.");
            Expect<InvalidOperationException>(() => generated.SetValue("after", 1));

            BlueprintSession session = await owner.CreateSessionAsync("Guest", "150");
            BlueprintSession otherSector = await owner.CreateSessionAsync("User", "150");
            otherSector.SetValue("Number", 77);
            await otherSector.SaveAsync();
            await ExpectAsync<InvalidOperationException>(() => peer.CreateSessionAsync("Guest", "150"));
            await CheckValuesAsync(session, peer);
            BlueprintSession? otherCopy = await owner.LoadSessionAsync("User", "150");
            Check(otherCopy?.GetInt("Number") == 77, "Keys in different sectors collided.");
            await CheckConflictAsync(owner, peer);
            await CheckExpirationAsync(clock, owner, peer);
            await CheckParallelRequestsAsync(owner, peer);
        }

        /// <summary>
        /// Checks binary round trips, typed access, local edits, retries and no-op saves.
        /// </summary>
        /// <param name="session">New guest session.</param>
        /// <param name="peer">Second manager reading the same data.</param>
        /// <returns>The completed value checks.</returns>
        /// <exception cref="InvalidOperationException">A stored value or change flag is incorrect.</exception>
        private static async Task CheckValuesAsync(BlueprintSession session, BlueprintSessionManager peer)
        {
            byte[] data = [1, 2, 255];
            session.SetValue("Text", "Καλημέρα 🌍");
            session.SetValue("text", string.Empty);
            session.SetValue("Number", int.MinValue);
            session.SetValue("Long", long.MaxValue);
            session.SetValue("Double", Math.PI);
            session.SetValue("Price", 123456789.01234567890123456789m);
            session.SetValue("Bool", false);
            session.SetValue("Byte", (byte)0);
            session.SetValue("Data", data);
            session.SetValue("Empty", Array.Empty<byte>());
            data[0] = 9;
            session.GetByteArray("Data")![1] = 0;
            Check(session.IsModified && session.Count == 10, "The working copy did not track changes.");
            Check((await LoadAsync(peer, session.ID)).Count == 0, "An unsaved edit escaped the working copy.");
            using (CancellationTokenSource source = new CancellationTokenSource())
            {
                source.Cancel();
                await ExpectAsync<OperationCanceledException>(() => session.SaveAsync(source.Token));
                Check(session.IsModified, "A canceled save forgot the pending edits.");
            }
            await session.SaveAsync();
            Check(!session.IsModified && !session.IsNew, "The first write did not commit.");

            BlueprintSession copy = await LoadAsync(peer, session.ID);
            Check(copy.Count == 10 && copy.GetString("Text") == "Καλημέρα 🌍" && copy.GetString("text") == "", "String mismatch.");
            Check(copy.GetInt("Number") == int.MinValue && copy.GetLong("Long") == long.MaxValue, "Integer mismatch.");
            Check(copy.GetDouble("Double") == Math.PI && copy.GetDecimal("Price") == 123456789.01234567890123456789m, "Numeric mismatch.");
            Check(copy.GetBool("Bool") == false && copy.GetByte("Byte") == 0, "Boolean or byte mismatch.");
            Check(copy.GetByteArray("Data")!.SequenceEqual(new byte[] { 1, 2, 255 }) && copy.GetByteArray("Empty")!.Length == 0, "Aliased or damaged byte array.");
            Check(copy.GetString("X") == null && copy.GetInt("X") == null && copy.GetLong("X") == null && copy.GetDouble("X") == null &&
                copy.GetDecimal("X") == null && copy.GetBool("X") == null && copy.GetByte("X") == null && copy.GetByteArray("X") == null, "Missing key did not yield null.");
            Expect<InvalidCastException>(() => copy.GetLong("Number"));
            Expect<ArgumentException>(() => copy.GetString(""));
            Expect<ArgumentNullException>(() => copy.SetValue("Data", (byte[])null!));
            copy.SetValue("Data", new byte[] { 1, 2, 255 });
            copy.SetValue("Bool", false);
            Check(!copy.RemoveValue("missing") && !copy.IsModified, "A no-op marked the copy dirty.");
            await copy.SaveAsync();

            // An unnecessary write by the copy would cause this save to conflict.
            Check(session.RemoveValue("Number") && !session.ContainsKey("Number"), "The key was not removed.");
            await session.SaveAsync();
            copy = await LoadAsync(peer, session.ID);
            Check(copy.Count == 9 && !copy.ContainsKey("Number"), "Removal was not persisted.");
            copy.Clear();
            Check(copy.IsModified && copy.Count == 0, "Clear did not mark changes.");
            await copy.SaveAsync();
            Check((await LoadAsync(peer, session.ID)).Count == 0, "Clear removed the session or left values.");
            copy.Clear();
            Check(!copy.IsModified, "Clearing an empty session caused an edit.");
        }

        /// <summary>
        /// Verifies conflicts between independent callers and rejects stale versions after ID reuse.
        /// </summary>
        /// <param name="owner">First manager.</param>
        /// <param name="peer">Second manager.</param>
        /// <returns>The completed concurrency checks.</returns>
        /// <exception cref="InvalidOperationException">An old version could modify a different session.</exception>
        private static async Task CheckConflictAsync(BlueprintSessionManager owner, BlueprintSessionManager peer)
        {
            BlueprintSession first = await LoadAsync(owner, "150");
            BlueprintSession stale = await LoadAsync(peer, "150");
            first.SetValue("Winner", 1);
            stale.SetValue("Loser", 2);
            await first.SaveAsync();
            await ExpectAsync<DBConcurrencyException>(() => stale.SaveAsync());
            await ExpectAsync<DBConcurrencyException>(() => stale.DeleteAsync());
            Check(stale.IsModified && stale.GetInt("Loser") == 2, "A failed save discarded changes.");
            BlueprintSession saved = await LoadAsync(peer, first.ID);
            Check(saved.GetInt("Winner") == 1 && !saved.ContainsKey("Loser"), "A stale update replaced the winner.");
            await first.DeleteAsync();
            await owner.CreateSessionAsync("Guest", first.ID);
            saved.SetValue("Stale", true);
            await ExpectAsync<DBConcurrencyException>(() => saved.SaveAsync());
            Check((await LoadAsync(peer, first.ID)).Count == 0, "A stale writer changed the new reservation.");
        }

        /// <summary>
        /// Checks renewals, absolute deadlines, reuse of expired IDs and scheduled cleanup.
        /// </summary>
        /// <param name="clock">Clock shared by both managers.</param>
        /// <param name="owner">First manager.</param>
        /// <param name="peer">Second manager.</param>
        /// <returns>The completed expiration checks.</returns>
        /// <exception cref="InvalidOperationException">An expiration invariant failed.</exception>
        private static async Task CheckExpirationAsync(TestClock clock, BlueprintSessionManager owner, BlueprintSessionManager peer)
        {
            BlueprintSession original = await owner.CreateSessionAsync("Guest", "deadline");
            DateTime start = original.CreatedAtUTC;
            Check(start.Kind == DateTimeKind.Utc && original.ExpiresAtUTC == start.AddMinutes(10), "Wrong UTC deadline.");
            clock.Advance(2);
            Check((await LoadAsync(peer, original.ID)).ExpiresAtUTC == original.ExpiresAtUTC, "Refreshed too early.");
            clock.Advance(1);
            BlueprintSession refreshed = await LoadAsync(peer, original.ID);
            Check(refreshed.ExpiresAtUTC == start.AddMinutes(13) && refreshed.LastModifiedUTC == start, "Renewal changed the data timestamp.");
            clock.Advance(8);
            original.SetValue("Count", 1);
            await original.SaveAsync();
            Check(original.LastModifiedUTC == start.AddMinutes(11) && original.ExpiresAtUTC == start.AddMinutes(18), "Absolute deadline drifted.");
            clock.Advance(7);
            Check(await peer.LoadSessionAsync("Guest", original.ID) == null, "Expired session is visible.");
            original.SetValue("Count", 2);
            await ExpectAsync<DBConcurrencyException>(() => original.SaveAsync());
            BlueprintSession replacement = await peer.CreateSessionAsync("Guest", original.ID);
            Check(replacement.Count == 0 && replacement.CreatedAtUTC == start.AddMinutes(18), "Expired ID was not reclaimed.");
            Check(await owner.DeleteExpiredAsync() == 1, "Manual cleanup count is incorrect.");
            clock.Advance(10);
            Check(await owner.LoadSessionAsync("Guest", replacement.ID) == null, "Idle deadline was ignored.");
            replacement.SetValue("Expired", true);
            await ExpectAsync<DBConcurrencyException>(() => replacement.SaveAsync());
            using (BlueprintBackgroundTaskManager tasks = new BlueprintBackgroundTaskManager())
            {
                tasks.Start();
                owner.RegisterCleanupTask(tasks, TimeSpan.FromHours(1));
                tasks.getTask("Blueprint.Sessions.Cleanup").Run();
            }
            Check(await peer.DeleteExpiredAsync() == 0, "The cleanup task left expired records.");
            Check(await peer.LoadSessionAsync("User", "150") != null, "Cleanup removed an active session.");
        }

        /// <summary>
        /// Starts reservations and edits together, using separate handles and provider instances.
        /// </summary>
        /// <param name="first">First manager.</param>
        /// <param name="second">Second manager.</param>
        /// <returns>The completed parallel checks.</returns>
        /// <exception cref="InvalidOperationException">A contested reservation or write had multiple winners or none.</exception>
        private static async Task CheckParallelRequestsAsync(BlueprintSessionManager first, BlueprintSessionManager second)
        {
            const int REQUEST_COUNT = 8;
            TaskCompletionSource release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            List<Task<bool>> attempts = new List<Task<bool>>();
            for (int i = 0; i < REQUEST_COUNT; i++)
            {
                attempts.Add(TryReserveAsync(i % 2 == 0 ? first : second, release.Task));
            }

            release.SetResult();
            bool[] results = await Task.WhenAll(attempts);
            Check(results.Count(success => success) == 1, "The same key was not reserved exactly once.");

            attempts.Clear();
            release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            for (int i = 0; i < REQUEST_COUNT; i++)
            {
                BlueprintSession copy = await LoadAsync(i % 2 == 0 ? first : second, "contested");
                copy.SetValue("Writer", i);
                attempts.Add(TryCommitAsync(copy, release.Task));
            }

            release.SetResult();
            results = await Task.WhenAll(attempts);
            Check(results.Count(success => success) == 1, "The same version was not committed exactly once.");
            BlueprintSession winner = await LoadAsync(second, "contested");
            Check(winner.GetInt("Writer") == Array.IndexOf(results, true), "The stored data did not match the successful writer.");
            await winner.DeleteAsync();
        }

        /// <summary>
        /// Attempts to reserve one common ID after all contenders are ready.
        /// </summary>
        /// <param name="manager">Manager for this request.</param>
        /// <param name="start">The shared release signal.</param>
        /// <returns>True for the winning reservation.</returns>
        private static async Task<bool> TryReserveAsync(BlueprintSessionManager manager, Task start)
        {
            await start;
            try
            {
                await manager.CreateSessionAsync("Guest", "contested");
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        /// <summary>
        /// Attempts to write a private working copy after all competitors have loaded the same version.
        /// </summary>
        /// <param name="copy">The request's session.</param>
        /// <param name="start">The shared release signal.</param>
        /// <returns>True for the winning save.</returns>
        private static async Task<bool> TryCommitAsync(BlueprintSession copy, Task start)
        {
            await start;
            try
            {
                await copy.SaveAsync();
                return true;
            }
            catch (DBConcurrencyException) when (copy.IsModified)
            {
                return false;
            }
        }

        /// <summary>
        /// Registers two sectors with different expiration rules.
        /// </summary>
        /// <param name="store">Store shared by both sectors.</param>
        /// <param name="clock">Time source for deterministic checks.</param>
        /// <returns>A configured manager.</returns>
        private static BlueprintSessionManager CreateManager(AbstractSessionStore store, TimeProvider clock)
        {
            BlueprintSessionManager manager = new BlueprintSessionManager(clock);
            manager.RegisterSector(new BlueprintSessionSector("Guest", store, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(18), TimeSpan.FromMinutes(3)));
            manager.RegisterSector(new BlueprintSessionSector("User", store, TimeSpan.FromHours(1)));
            return manager;
        }

        /// <summary>
        /// Requires an active guest session.
        /// </summary>
        /// <param name="manager">The manager to read through.</param>
        /// <param name="id">Guest ID.</param>
        /// <returns>The loaded copy.</returns>
        /// <exception cref="InvalidOperationException">The record was missing.</exception>
        private static async Task<BlueprintSession> LoadAsync(BlueprintSessionManager manager, string id)
        {
            return await manager.LoadSessionAsync("Guest", id) ?? throw new InvalidOperationException("The guest session is missing.");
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
        /// Supplies a reproducible UTC instant with sub-millisecond precision.
        /// </summary>
        private sealed class TestClock : TimeProvider
        {
            private DateTimeOffset fNow = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(1234567);

            /// <summary>
            /// Moves the test clock forward.
            /// </summary>
            /// <param name="minutes">Elapsed minutes.</param>
            public void Advance(int minutes)
            {
                fNow = fNow.AddMinutes(minutes);
            }

            /// <summary>
            /// Gets the current test instant.
            /// </summary>
            /// <returns>UTC test time.</returns>
            public override DateTimeOffset GetUtcNow()
            {
                return fNow;
            }
        }
    }
}

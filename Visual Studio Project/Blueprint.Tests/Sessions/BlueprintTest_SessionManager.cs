using Blueprint.Fundamentals;
using Blueprint.Sessions;
using Blueprint.Sessions.Sql;
using Microsoft.Data.SqlClient;
using System.Diagnostics;

namespace Blueprint.Tests.Sessions
{
    /// <summary>
    /// Measures concurrent visits through independent front ends sharing one SQL session table.
    /// </summary>
    public sealed class BlueprintTest_SessionManager : BlueprintTest
    {
        private const int USER_COUNT = 1_000;
        private const int PAGES_PER_USER = 20;
        private const int FRONT_END_COUNT = 4;
        private readonly int[] fRequestsPerFrontEnd = new int[FRONT_END_COUNT];
        private int fRequestCount;

        /// <summary>
        /// Creates the session performance test for the SQL Server selected in the runner.
        /// </summary>
        /// <param name="connectionString">The connection string supplied by the runner.</param>
        /// <exception cref="ArgumentNullException">The connection string is null.</exception>
        public BlueprintTest_SessionManager(string connectionString) : base(connectionString)
        {
        }

        /// <summary>
        /// Runs the session workload in a dedicated database and removes it after all requests finish.
        /// </summary>
        /// <returns>Total elapsed milliseconds for the session requests across all users.</returns>
        /// <exception cref="InvalidOperationException">Session continuity or request distribution is incorrect.</exception>
        /// <exception cref="SqlException">Database setup, a session request or cleanup failed.</exception>
        /// <exception cref="AggregateException">Both the test and database deletion failed.</exception>
        public override long Run()
        {
            DeleteDB();
            InitializeDB(new List<Type>(), new List<BlueprintLanguage> { new BlueprintLanguage(1, string.Empty) });

            Exception? testFailure = null;
            try
            {
                return RunSessionsAsync().GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                testFailure = exception;
                throw;
            }
            finally
            {
                try
                {
                    DeleteDB();
                }
                catch (Exception cleanupFailure) when (testFailure != null)
                {
                    throw new AggregateException("The session test and database deletion both failed.", testFailure, cleanupFailure);
                }
            }
        }

        /// <summary>
        /// Initializes the front ends and releases all users together after their tasks are ready.
        /// </summary>
        /// <returns>Wall-clock milliseconds from releasing the users until their last page completes.</returns>
        /// <exception cref="InvalidOperationException">A session was replaced, shared or routed incorrectly.</exception>
        /// <exception cref="SqlException">A manager could not initialize or serve a request.</exception>
        private async Task<long> RunSessionsAsync()
        {
            List<BlueprintSessionManager> frontEnds = new List<BlueprintSessionManager>(FRONT_END_COUNT);
            try
            {
                for (int number = 1; number <= FRONT_END_COUNT; number++)
                {
                    // Distinct application names give each simulated front end its own SQL connection pool.
                    SqlConnectionStringBuilder settings = new SqlConnectionStringBuilder(ConnectionString)
                    {
                        ApplicationName = $"Blueprint.SessionManagerTest.FrontEnd{number}"
                    };
                    frontEnds.Add(new SqlSessionManager(settings.ConnectionString, DatabaseName));
                }
                await Task.WhenAll(frontEnds.Select(manager => manager.InitializeAsync())).ConfigureAwait(false);

                fRequestCount = 0;
                Array.Clear(fRequestsPerFrontEnd);
                TaskCompletionSource start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<Guid>[] users = new Task<Guid>[USER_COUNT];
                for (int user = 0; user < USER_COUNT; user++)
                {
                    users[user] = VisitPagesAsync(frontEnds, start.Task);
                }

                Task<Guid[]> allUsers = Task.WhenAll(users);
                Stopwatch stopwatch = Stopwatch.StartNew();
                start.SetResult();
                Guid[] sessionIDs = await allUsers.ConfigureAwait(false);
                stopwatch.Stop();

                if (sessionIDs.Distinct().Count() != USER_COUNT)
                {
                    throw new InvalidOperationException("Different users received the same session ID.");
                }

                int expectedRequests = USER_COUNT * PAGES_PER_USER / FRONT_END_COUNT;
                for (int index = 0; index < FRONT_END_COUNT; index++)
                {
                    if (fRequestsPerFrontEnd[index] != expectedRequests)
                    {
                        throw new InvalidOperationException($"Front end {index + 1} received {fRequestsPerFrontEnd[index]} requests instead of {expectedRequests}.");
                    }
                }

                return stopwatch.ElapsedMilliseconds;
            }
            finally
            {
                foreach (BlueprintSessionManager manager in frontEnds)
                {
                    manager.Dispose();
                }
            }
        }

        /// <summary>
        /// Opens one session on the first page and carries its ID through the user's remaining pages in order.
        /// </summary>
        /// <param name="frontEnds">The managers sharing the session table.</param>
        /// <param name="start">The common start signal for all users.</param>
        /// <returns>The session ID assigned to this user.</returns>
        /// <exception cref="InvalidOperationException">A page did not create or resume the expected session.</exception>
        /// <exception cref="SqlException">A session request failed.</exception>
        private async Task<Guid> VisitPagesAsync(IReadOnlyList<BlueprintSessionManager> frontEnds, Task start)
        {
            await start.ConfigureAwait(false);
            Guid sessionID;
            using (BlueprintSession session = await NextFrontEnd(frontEnds).StartSessionAsync().ConfigureAwait(false))
            {
                if (!session.IsNew || session.SessionID == Guid.Empty)
                {
                    throw new InvalidOperationException("The first page did not receive a new session.");
                }

                sessionID = session.SessionID;
            }

            for (int page = 2; page <= PAGES_PER_USER; page++)
            {
                using (BlueprintSession session = await NextFrontEnd(frontEnds).StartSessionAsync(sessionID).ConfigureAwait(false))
                {
                    if (session.IsNew || session.SessionID != sessionID)
                    {
                        throw new InvalidOperationException($"Page {page} did not resume the user's session.");
                    }
                }
            }

            return sessionID;
        }

        /// <summary>
        /// Assigns one global request number per page so concurrent users share the same round-robin sequence.
        /// </summary>
        /// <param name="frontEnds">The managers in routing order.</param>
        /// <returns>The manager serving this request.</returns>
        private BlueprintSessionManager NextFrontEnd(IReadOnlyList<BlueprintSessionManager> frontEnds)
        {
            int requestIndex = Interlocked.Increment(ref fRequestCount) - 1;
            int index = requestIndex % frontEnds.Count;
            Interlocked.Increment(ref fRequestsPerFrontEnd[index]);
            return frontEnds[index];
        }

        /// <summary>
        /// Gets the database reserved for this test.
        /// </summary>
        protected override string DatabaseName
        {
            get
            {
                return "BlueprintSessionManagerTest";
            }
        }
    }
}

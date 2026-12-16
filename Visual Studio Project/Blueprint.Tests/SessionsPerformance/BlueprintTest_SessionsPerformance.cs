using Blueprint.Fundamentals;
using Blueprint.Sessions;
using Blueprint.Sessions.Sql;
using Microsoft.Data.SqlClient;
using System.Diagnostics;

namespace Blueprint.Tests.SessionsPerformance
{
    /// <summary>
    /// Measures new user visits against a shared SQL table with one million active sessions.
    /// </summary>
    public sealed class BlueprintTest_SessionsPerformance : BlueprintTest
    {
        private const int INITIAL_SESSION_COUNT = 1_000_000;
        private const int PREPARATION_CONCURRENCY = 32;
        private const int USER_COUNT = 10_000;
        private const int PAGES_PER_USER = 20;
        private const int FRONT_END_COUNT = 4;
        private readonly List<BlueprintSessionManager> fSessionManagers = new List<BlueprintSessionManager>(FRONT_END_COUNT);
        private readonly int[] fRequestsPerFrontEnd = new int[FRONT_END_COUNT];
        private int fRequestCount;

        /// <summary>
        /// Creates one SQL session manager per front end. Storage is initialized after the test database is ready.
        /// </summary>
        /// <param name="connectionString">The connection string supplied by the runner.</param>
        /// <exception cref="ArgumentNullException">The connection string is null.</exception>
        /// <exception cref="ArgumentException">The SQL Server connection string is invalid.</exception>
        public BlueprintTest_SessionsPerformance(string connectionString) : base(connectionString)
        {
            try
            {
                for (int number = 1; number <= FRONT_END_COUNT; number++)
                {
                    // Distinct application names give each simulated front end its own SQL connection pool.
                    SqlConnectionStringBuilder settings = new SqlConnectionStringBuilder(connectionString)
                    {
                        ApplicationName = $"Blueprint.SessionsPerformance.FrontEnd{number}"
                    };
                    fSessionManagers.Add(new SqlSessionManager(settings.ConnectionString, DatabaseName));
                }
            }
            catch
            {
                DisposeSessionManagers();
                throw;
            }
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
            // A previous run has already disposed its managers.
            if (fSessionManagers.Count == 0)
            {
                return new BlueprintTest_SessionsPerformance(ConnectionString).Run();
            }

            try
            {
                DeleteDB();
                InitializeDB(new List<Type>(), new List<BlueprintLanguage> { new BlueprintLanguage(1, string.Empty) });
            }
            catch
            {
                DisposeSessionManagers();
                throw;
            }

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
        /// Initializes the front ends and verifies the active population before and after the timed visits.
        /// </summary>
        /// <returns>Wall-clock milliseconds from releasing the users until their last page completes.</returns>
        /// <exception cref="InvalidOperationException">The active count, session continuity or request distribution is incorrect.</exception>
        /// <exception cref="SqlException">A manager could not initialize or serve a request.</exception>
        private async Task<long> RunSessionsAsync()
        {
            try
            {
                await Task.WhenAll(fSessionManagers.Select(manager => manager.InitializeAsync())).ConfigureAwait(false);

                await PopulateSessionsAsync().ConfigureAwait(false);
                await VerifyActiveCountAsync(INITIAL_SESSION_COUNT).ConfigureAwait(false);

                fRequestCount = 0;
                Array.Clear(fRequestsPerFrontEnd);
                TaskCompletionSource start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<Guid>[] users = new Task<Guid>[USER_COUNT];
                for (int user = 0; user < USER_COUNT; user++)
                {
                    users[user] = VisitPagesAsync(start.Task);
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

                await VerifyActiveCountAsync(INITIAL_SESSION_COUNT + USER_COUNT).ConfigureAwait(false);
                return stopwatch.ElapsedMilliseconds;
            }
            finally
            {
                DisposeSessionManagers();
            }
        }

        /// <summary>
        /// Releases all front ends, including those created before a setup failure.
        /// </summary>
        private void DisposeSessionManagers()
        {
            foreach (BlueprintSessionManager manager in fSessionManagers)
            {
                manager.Dispose();
            }
            fSessionManagers.Clear();
        }

        /// <summary>
        /// Creates the initial population through the same public API as a first visit.
        /// Disposing each working copy releases memory and leaves its row active in SQL Server.
        /// </summary>
        /// <returns>A task that completes after every initial session has been created.</returns>
        /// <exception cref="InvalidOperationException">A manager failed to reserve a new session.</exception>
        /// <exception cref="SqlException">SQL Server could not create a session.</exception>
        private async Task PopulateSessionsAsync()
        {
            ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = PREPARATION_CONCURRENCY };
            await Parallel.ForAsync(0, INITIAL_SESSION_COUNT, options, async (index, token) =>
            {
                BlueprintSessionManager manager = fSessionManagers[index % fSessionManagers.Count];
                using (BlueprintSession session = await manager.StartSessionAsync(token).ConfigureAwait(false))
                {
                    if (!session.IsNew || session.SessionID == Guid.Empty)
                    {
                        throw new InvalidOperationException("The initial population contains an invalid session.");
                    }
                }
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// Counts unexpired sessions using the provider's SQL clock outside the timed interval.
        /// </summary>
        /// <param name="expectedCount">The expected number of active sessions at this stage.</param>
        /// <returns>A task that completes when the count matches.</returns>
        /// <exception cref="InvalidOperationException">The number of active sessions differs from the expected count.</exception>
        /// <exception cref="SqlException">The active sessions could not be counted.</exception>
        private async Task VerifyActiveCountAsync(int expectedCount)
        {
            SqlConnectionStringBuilder settings = new SqlConnectionStringBuilder(ConnectionString)
            {
                InitialCatalog = DatabaseName,
                Enlist = false
            };
            using (SqlConnection connection = new SqlConnection(settings.ConnectionString))
            {
                using (SqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = """
                        DECLARE @now datetime2(0) = SYSUTCDATETIME();
                        SELECT COUNT_BIG(*) FROM [dbo].[BlueprintSessions] WHERE [ExpiresAtUTC] > @now;
                        """;
                    await connection.OpenAsync().ConfigureAwait(false);
                    long activeCount = (long)(await command.ExecuteScalarAsync().ConfigureAwait(false))!;
                    if (activeCount != expectedCount)
                    {
                        throw new InvalidOperationException($"Expected {expectedCount} active sessions but found {activeCount}.");
                    }
                }
            }
        }

        /// <summary>
        /// Opens one session on the first page and carries its ID through the user's remaining pages in order.
        /// </summary>
        /// <param name="start">The common start signal for all users.</param>
        /// <returns>The session ID assigned to this user.</returns>
        /// <exception cref="InvalidOperationException">A page did not create or resume the expected session.</exception>
        /// <exception cref="SqlException">A session request failed.</exception>
        private async Task<Guid> VisitPagesAsync(Task start)
        {
            await start.ConfigureAwait(false);
            Guid sessionID;
            using (BlueprintSession session = await NextFrontEnd().StartSessionAsync().ConfigureAwait(false))
            {
                if (!session.IsNew || session.SessionID == Guid.Empty)
                {
                    throw new InvalidOperationException("The first page did not receive a new session.");
                }

                sessionID = session.SessionID;
            }

            for (int page = 2; page <= PAGES_PER_USER; page++)
            {
                using (BlueprintSession session = await NextFrontEnd().StartSessionAsync(sessionID).ConfigureAwait(false))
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
        /// <returns>The manager serving this request.</returns>
        private BlueprintSessionManager NextFrontEnd()
        {
            int requestIndex = Interlocked.Increment(ref fRequestCount) - 1;
            int index = requestIndex % fSessionManagers.Count;
            Interlocked.Increment(ref fRequestsPerFrontEnd[index]);
            return fSessionManagers[index];
        }

        /// <summary>
        /// Gets the database reserved for this test.
        /// </summary>
        protected override string DatabaseName
        {
            get
            {
                return "BlueprintSessionsPerformanceTest";
            }
        }
    }
}

using Blueprint.Database;
using Blueprint.Database.Sql;
using Blueprint.Fundamentals;
using Microsoft.Data.SqlClient;

namespace Blueprint.Tests
{
    /// <summary>
    /// Defines a test that uses the connection string supplied by the runner.
    /// </summary>
    public abstract class BlueprintTest
    {
        private const string DATABASE_NAME = "BlueprintPerformanceTest";
        private readonly string fConnectionString;
        private BlueprintDatabase fDatabaseToUseForThisTest = null!;
        private SqlConnection? fMasterConnection;

        /// <summary>
        /// Initializes the test with its database connection string.
        /// </summary>
        /// <param name="connectionString">The connection string for the test database.</param>
        protected BlueprintTest(string connectionString)
        {
            ArgumentNullException.ThrowIfNull(connectionString);
            fConnectionString = connectionString;
        }

        /// <summary>
        /// Executes the test.
        /// </summary>
        /// <returns>The elapsed time in milliseconds.</returns>
        public abstract long Run();

        /// <summary>
        /// Creates the test database, registers the supplied entities, and reserves the database until cleanup.
        /// </summary>
        /// <param name="entityTypes">The entity contracts to register.</param>
        /// <param name="languages">The languages configured for the database.</param>
        /// <exception cref="InvalidOperationException">This test already has an initialized database.</exception>
        /// <exception cref="SqlException">The database cannot be reserved, created, or initialized.</exception>
        /// <exception cref="AggregateException">Initialization and database deletion both fail.</exception>
        protected void InitializeDB(List<Type> entityTypes, List<BlueprintLanguage> languages)
        {
            ArgumentNullException.ThrowIfNull(entityTypes);
            ArgumentNullException.ThrowIfNull(languages);
            if (fMasterConnection != null)
            {
                throw new InvalidOperationException("The test database is already initialized.");
            }

            SqlConnection masterConnection = new SqlConnection(GetMasterConnectionString());
            try
            {
                masterConnection.Open();
                AcquireDatabaseLock(masterConnection);
                ExecuteDatabaseCommand(masterConnection, $"CREATE DATABASE [{DATABASE_NAME}];");
            }
            catch
            {
                masterConnection.Dispose();
                throw;
            }

            fMasterConnection = masterConnection;
            try
            {
                fDatabaseToUseForThisTest = new SqlDatabase(DATABASE_NAME, ConnectionString, languages);
                fDatabaseToUseForThisTest.RegisterEntities(entityTypes);
            }
            catch (Exception initializationFailure)
            {
                try
                {
                    DeleteDB();
                }
                catch (Exception cleanupFailure)
                {
                    throw new AggregateException("Database initialization and deletion both failed.", initializationFailure, cleanupFailure);
                }
                throw;
            }
        }

        /// <summary>
        /// Releases the test database and drops it if it exists.
        /// </summary>
        /// <exception cref="SqlException">The database cannot be reserved or deleted.</exception>
        protected void DeleteDB()
        {
            SqlConnection? activeMasterConnection = fMasterConnection;
            using (SqlConnection masterConnection = activeMasterConnection ?? new SqlConnection(GetMasterConnectionString()))
            {
                if (activeMasterConnection == null)
                {
                    masterConnection.Open();
                    AcquireDatabaseLock(masterConnection);
                }

                fMasterConnection = null;
                BlueprintDatabase database = fDatabaseToUseForThisTest;
                fDatabaseToUseForThisTest = null!;
                database?.Dispose();

                ExecuteDatabaseCommand(masterConnection, $"""
                    IF DB_ID(N'{DATABASE_NAME}') IS NOT NULL
                    BEGIN
                        ALTER DATABASE [{DATABASE_NAME}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE [{DATABASE_NAME}];
                    END;
                    """);
            }
        }

        /// <summary>
        /// Builds a master connection string whose session ends when the connection is disposed.
        /// </summary>
        /// <returns>The connection string for the database lifecycle commands.</returns>
        /// <exception cref="ArgumentException">The connection string is invalid or specifies an attached file.</exception>
        private string GetMasterConnectionString()
        {
            SqlConnectionStringBuilder masterConnection = new SqlConnectionStringBuilder(ConnectionString)
            {
                InitialCatalog = "master",
                Enlist = false,
                Pooling = false,
                ConnectRetryCount = 0
            };
            if (string.IsNullOrWhiteSpace(masterConnection.DataSource) || !string.IsNullOrEmpty(masterConnection.AttachDBFilename))
            {
                throw new ArgumentException("Specify Server without AttachDBFilename.", nameof(ConnectionString));
            }

            return masterConnection.ConnectionString;
        }

        /// <summary>
        /// Acquires an exclusive test database lock for the current master session.
        /// </summary>
        /// <param name="masterConnection">The open session in the master database.</param>
        /// <exception cref="SqlException">The database lock cannot be acquired.</exception>
        private static void AcquireDatabaseLock(SqlConnection masterConnection)
        {
            ExecuteDatabaseCommand(masterConnection, $"""
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock
                    @Resource = N'Blueprint.Tests.{DATABASE_NAME}', @LockMode = N'Exclusive',
                    @LockOwner = N'Session', @LockTimeout = 0;
                IF @result < 0 THROW 51000, 'Could not reserve the test database.', 1;
                """);
        }

        /// <summary>
        /// Executes a database lifecycle command from the master database.
        /// </summary>
        /// <param name="masterConnection">The open session in the master database.</param>
        /// <param name="commandText">The SQL command to execute.</param>
        /// <exception cref="SqlException">The command fails.</exception>
        private static void ExecuteDatabaseCommand(SqlConnection masterConnection, string commandText)
        {
            using (SqlCommand command = masterConnection.CreateCommand())
            {
                command.CommandText = commandText;
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Gets the connection string supplied by the runner.
        /// </summary>
        protected string ConnectionString
        {
            get
            {
                return fConnectionString;
            }
        }
    }
}

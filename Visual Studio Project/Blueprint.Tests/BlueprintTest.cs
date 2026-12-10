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
        private static readonly string[] fSystemDatabaseNames = ["master", "model", "msdb", "tempdb"];
        private readonly string fConnectionString;
        private BlueprintDatabase fDatabaseToUseForThisTest = null!;
        private (SqlConnection MasterConnection, string DatabaseName)? fDatabaseSession;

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
            if (fDatabaseSession != null)
            {
                throw new InvalidOperationException("The test database is already initialized.");
            }

            string databaseName = GetValidatedDatabaseName();
            string databaseIdentifier = GetDatabaseIdentifier(databaseName);
            SqlConnection masterConnection = new SqlConnection(GetMasterConnectionString());
            try
            {
                masterConnection.Open();
                AcquireDatabaseLock(masterConnection, databaseName);
                ExecuteDatabaseCommand(masterConnection, $"CREATE DATABASE {databaseIdentifier};");
            }
            catch
            {
                masterConnection.Dispose();
                throw;
            }

            fDatabaseSession = (masterConnection, databaseName);
            try
            {
                fDatabaseToUseForThisTest = new SqlDatabase(databaseName, ConnectionString, languages);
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
            (SqlConnection MasterConnection, string DatabaseName)? activeSession = fDatabaseSession;
            string databaseName = activeSession?.DatabaseName ?? GetValidatedDatabaseName();
            string databaseIdentifier = GetDatabaseIdentifier(databaseName);
            using (SqlConnection masterConnection = activeSession?.MasterConnection ?? new SqlConnection(GetMasterConnectionString()))
            {
                if (activeSession == null)
                {
                    masterConnection.Open();
                    AcquireDatabaseLock(masterConnection, databaseName);
                }

                fDatabaseSession = null;
                BlueprintDatabase database = fDatabaseToUseForThisTest;
                fDatabaseToUseForThisTest = null!;
                database?.Dispose();

                ExecuteDatabaseCommand(masterConnection, $"""
                    IF DB_ID(@databaseName) IS NOT NULL
                    BEGIN
                        ALTER DATABASE {databaseIdentifier} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE {databaseIdentifier};
                    END;
                    """, new SqlParameter("@databaseName", databaseName));
            }
        }

        /// <summary>
        /// Validates the test database name before issuing a lifecycle command.
        /// </summary>
        /// <returns>The configured database name.</returns>
        /// <exception cref="ArgumentException">The name is invalid or identifies a system database.</exception>
        private string GetValidatedDatabaseName()
        {
            string databaseName = DatabaseName;
            ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
            if (databaseName.Length > 128 || databaseName != databaseName.Trim() || databaseName.Any(char.IsControl) ||
                fSystemDatabaseNames.Contains(databaseName, StringComparer.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Specify a valid test database name outside the SQL Server system databases.", nameof(DatabaseName));
            }

            return databaseName;
        }

        /// <summary>
        /// Quotes a database name for use as a SQL Server identifier.
        /// </summary>
        /// <param name="databaseName">The database name to quote.</param>
        /// <returns>The quoted database identifier.</returns>
        private static string GetDatabaseIdentifier(string databaseName)
        {
            return "[" + databaseName.Replace("]", "]]") + "]";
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
        /// <param name="databaseName">The test database to reserve.</param>
        /// <exception cref="SqlException">The database lock cannot be acquired.</exception>
        private static void AcquireDatabaseLock(SqlConnection masterConnection, string databaseName)
        {
            ExecuteDatabaseCommand(masterConnection, """
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock
                    @Resource = @resource, @LockMode = N'Exclusive',
                    @LockOwner = N'Session', @LockTimeout = 0;
                IF @result < 0 THROW 51000, 'Could not reserve the test database.', 1;
                """, new SqlParameter("@resource", "Blueprint.Tests." + databaseName.ToUpperInvariant()));
        }

        /// <summary>
        /// Executes a database lifecycle command from the master database.
        /// </summary>
        /// <param name="masterConnection">The open session in the master database.</param>
        /// <param name="commandText">The SQL command to execute.</param>
        /// <param name="parameter">An optional value for the SQL command.</param>
        /// <exception cref="SqlException">The command fails.</exception>
        private static void ExecuteDatabaseCommand(SqlConnection masterConnection, string commandText, SqlParameter? parameter = null)
        {
            using (SqlCommand command = masterConnection.CreateCommand())
            {
                command.CommandText = commandText;
                if (parameter != null)
                {
                    command.Parameters.Add(parameter);
                }
                command.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Gets the fixed name of the database dedicated to this test.
        /// </summary>
        protected abstract string DatabaseName { get; }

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

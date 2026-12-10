using Blueprint.Database;
using Blueprint.Database.Sql;
using Blueprint.Entities;
using Blueprint.Fundamentals;
using Microsoft.Data.SqlClient;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;

namespace Blueprint.Tests.Performance
{
    /// <summary>
    /// Measures the time needed to insert demo products one at a time.
    /// </summary>
    public sealed class BlueprintTest_Performance : BlueprintTest
    {
        private const string DATABASE_NAME_PREFIX = "BlueprintPerformanceTest";
        private BlueprintDatabase fDatabaseToUseForThisTest = null!;

        private const int PRODUCT_COUNT = 100_000;
        private const long ENGLISH_LANGUAGE_ID = 1;
        private const long GREEK_LANGUAGE_ID = 2;
        private const string PRODUCT_DESCRIPTION =
            "804442939380482345388701084338908044429393804823453887010843389080444293938048234538870108433890" +
            "804442939380482345388701084338908044429393804823453887010843389080444293938048234538870108433890" +
            "804442939380482345388701084338908044429393804823453887010843389080444293938048234538870108433890" +
            "804442939380482345388701084338908044429393804823453887010843389080444293938048234538870108433890" +
            "804442939380482345388701084338908044429393804823453887010843389080444293938048234538870108433890" +
            "804442939380482345388701084338908044429393804823453887010843389080444293938048234538870108433890" +
            "804442939380482345388701084338908044429393804823453887010843389080444293938048234538870108433890" +
            "804442939380482345388701084338908044429393804823453887010843389080444293938048234538870108433890" +
            "804442939380482345388701084338908044429393804823453887010843389080444293938048234538870108433890" +
            "804442939380482345388701084338908044429393804823453887010843389080444293938048234538870108433890" +
            "804442939380482345388701084338908044429393804823453887010843389080444293938048234538870108433890" +
            "804442939380482345388701084338908044429393804823453887010843389080444293938048234538870108433890" +
            "804442939380482345388701084338908044429393804823453887010843389080444293938048234538870108433890" +
            "8044429393804823453887010843389080444293938048234538870108433890";

        /// <summary>
        /// Creates the product insertion test.
        /// </summary>
        /// <param name="connectionString">The connection string for the demo SQL Server.</param>
        public BlueprintTest_Performance(string connectionString) : base(connectionString)
        {
        }

        /// <summary>
        /// Creates a temporary database, inserts each product separately, and deletes the database.
        /// </summary>
        /// <returns>The time spent preparing and inserting products, in milliseconds.</returns>
        /// <exception cref="SqlException">The temporary database cannot be created or deleted.</exception>
        /// <exception cref="AggregateException">Both the test and database deletion fail.</exception>
        public override long Run()
        {
            string databaseName = $"{DATABASE_NAME_PREFIX}_{Guid.NewGuid():N}";
            string? cleanupConnectionString = null;
            long elapsedMilliseconds = 0;
            Exception? testFailure = null;
            try
            {
                InitializeDB(databaseName, out cleanupConnectionString);
                using (BlueprintDatabase database = fDatabaseToUseForThisTest)
                {
                    Stopwatch stopwatch = Stopwatch.StartNew();
                    for (int number = 1; number <= PRODUCT_COUNT; number++)
                    {
                        Product product = CreateProduct(number);
                        if (Product.Insert(product) != 1)
                        {
                            throw new InvalidOperationException($"Product {number} was not inserted.");
                        }
                    }
                    stopwatch.Stop();
                    elapsedMilliseconds = stopwatch.ElapsedMilliseconds;
                }
            }
            catch (Exception exception)
            {
                testFailure = exception;
            }
            fDatabaseToUseForThisTest = null!;

            if (cleanupConnectionString != null)
            {
                try
                {
                    DeleteDB(databaseName, cleanupConnectionString);
                }
                catch (Exception cleanupFailure) when (testFailure != null)
                {
                    throw new AggregateException($"The test failed and database '{databaseName}' could not be deleted.", testFailure, cleanupFailure);
                }
            }

            if (testFailure != null)
            {
                ExceptionDispatchInfo.Throw(testFailure);
            }

            return elapsedMilliseconds;
        }

        /// <summary>
        /// Creates the temporary database and registers its product entity.
        /// </summary>
        /// <param name="databaseName">The unique database name for this run.</param>
        /// <param name="cleanupConnectionString">The master connection string, set after this run creates the database.</param>
        /// <exception cref="SqlException">Database creation or entity registration fails.</exception>
        private void InitializeDB(string databaseName, out string? cleanupConnectionString)
        {
            cleanupConnectionString = null;
            SqlConnectionStringBuilder masterConnection = new SqlConnectionStringBuilder(ConnectionString)
            {
                InitialCatalog = "master",
                Enlist = false
            };
            if (string.IsNullOrWhiteSpace(masterConnection.DataSource) || !string.IsNullOrEmpty(masterConnection.AttachDBFilename))
            {
                throw new ArgumentException("Specify Server without AttachDBFilename.", nameof(ConnectionString));
            }

            List<BlueprintLanguage> languages = new List<BlueprintLanguage>
            {
                new BlueprintLanguage(ENGLISH_LANGUAGE_ID, string.Empty),
                new BlueprintLanguage(GREEK_LANGUAGE_ID, "GR")
            };

            // A successful CREATE establishes ownership even if model initialization fails later.
            string masterConnectionString = masterConnection.ConnectionString;
            ExecuteDatabaseCommand(masterConnectionString, $"CREATE DATABASE [{databaseName}];");
            cleanupConnectionString = masterConnectionString;

            fDatabaseToUseForThisTest = new SqlDatabase(databaseName, ConnectionString, languages);
            try
            {
                fDatabaseToUseForThisTest.RegisterEntities(typeof(Product));
            }
            catch
            {
                fDatabaseToUseForThisTest.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Deletes the database created for this run after the Blueprint instance has been disposed.
        /// </summary>
        /// <param name="databaseName">The temporary database to delete.</param>
        /// <param name="connectionString">The connection string for the master database.</param>
        /// <exception cref="SqlException">The database cannot be deleted.</exception>
        private static void DeleteDB(string databaseName, string connectionString)
        {
            ExecuteDatabaseCommand(connectionString,
                $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}];");
        }

        /// <summary>
        /// Executes a database lifecycle command from the master database.
        /// </summary>
        /// <param name="connectionString">The connection string for the master database.</param>
        /// <param name="commandText">The SQL command to execute.</param>
        /// <exception cref="SqlException">Opening the connection or executing the command fails.</exception>
        private static void ExecuteDatabaseCommand(string connectionString, string commandText)
        {
            using (SqlConnection connection = new SqlConnection(connectionString))
            {
                connection.Open();
                using (SqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = commandText;
                    command.ExecuteNonQuery();
                }
            }
        }

        /// <summary>
        /// Builds one product with Greek and English translations.
        /// </summary>
        /// <param name="number">The product number used in both languages.</param>
        /// <returns>The unsaved product.</returns>
        private static Product CreateProduct(int number)
        {
            string numberText = number.ToString(CultureInfo.InvariantCulture);
            string englishTitle = "Product " + numberText;
            string greekTitle = "Προϊον " + numberText;

            Product product = Product.Create();
            product.CurrentLanguage = ENGLISH_LANGUAGE_ID;
            product.Title = englishTitle;
            product.ShortDescription = englishTitle;
            product.Description = PRODUCT_DESCRIPTION;

            product.CurrentLanguage = GREEK_LANGUAGE_ID;
            product.Title = greekTitle;
            product.ShortDescription = greekTitle;
            product.Description = PRODUCT_DESCRIPTION;

            product.Price = 20.75m;
            product.VATPercent = 24;
            product.PriceWithVAT = 25.73m;
            product.DateTimeInsertedUTC = DateTime.UtcNow;
            return product;
        }
    }
}

using Blueprint.Entities;
using Blueprint.Fundamentals;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;

namespace Blueprint.Tests.DeleteEntitiesPerformance
{
    /// <summary>
    /// Measures the time needed to insert and delete demo products one at a time.
    /// </summary>
    public sealed class BlueprintTest_DeleteEntitiesPerformance : BlueprintTest
    {
        private const int PRODUCT_COUNT = 50_000;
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
        /// Creates the product deletion test.
        /// </summary>
        /// <param name="connectionString">The connection string for the demo SQL Server.</param>
        public BlueprintTest_DeleteEntitiesPerformance(string connectionString) : base(connectionString)
        {
        }

        /// <summary>
        /// Inserts the demo products, then deletes them by their generated IDs.
        /// </summary>
        /// <returns>The time spent preparing, inserting, and deleting the products, in milliseconds.</returns>
        /// <exception cref="Microsoft.Data.SqlClient.SqlException">The temporary database cannot be created or deleted.</exception>
        /// <exception cref="AggregateException">Both the test and database deletion fail.</exception>
        public override long Run()
        {
            DeleteDB();
            List<Type> entityTypes = new List<Type> { typeof(Product) };
            List<BlueprintLanguage> languages = new List<BlueprintLanguage>
            {
                new BlueprintLanguage(ENGLISH_LANGUAGE_ID, string.Empty),
                new BlueprintLanguage(GREEK_LANGUAGE_ID, "GR")
            };
            InitializeDB(entityTypes, languages);

            Exception? testFailure = null;
            Stopwatch stopwatch = Stopwatch.StartNew();
            try
            {
                long[] productIDs = new long[PRODUCT_COUNT];
                for (int number = 1; number <= PRODUCT_COUNT; number++)
                {
                    Product product = CreateProduct(number);
                    if (Product.Insert(product) != 1)
                    {
                        throw new InvalidOperationException($"Product {number} was not inserted.");
                    }
                    productIDs[number - 1] = product.ID;
                }

                foreach (long productID in productIDs)
                {
                    if (Product.Delete(product => product.ID == productID) != 1)
                    {
                        throw new InvalidOperationException($"Product {productID} was not deleted.");
                    }
                }
            }
            catch (Exception exception)
            {
                testFailure = exception;
            }
            stopwatch.Stop();

            try
            {
                DeleteDB();
            }
            catch (Exception cleanupFailure) when (testFailure != null)
            {
                throw new AggregateException("The test and database deletion both failed.", testFailure, cleanupFailure);
            }

            if (testFailure != null)
            {
                ExceptionDispatchInfo.Throw(testFailure);
            }

            return stopwatch.ElapsedMilliseconds;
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

        /// <summary>
        /// Gets the database dedicated to the product deletion test.
        /// </summary>
        protected override string DatabaseName
        {
            get
            {
                return "BlueprintDeleteEntitiesPerformance";
            }
        }
    }
}

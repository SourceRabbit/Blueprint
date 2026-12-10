namespace Blueprint.Tests
{
    /// <summary>
    /// Defines a test that uses the connection string supplied by the runner.
    /// </summary>
    public abstract class BlueprintTest
    {
        private readonly string fConnectionString;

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

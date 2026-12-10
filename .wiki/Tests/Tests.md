# Blueprint Tests

`Blueprint.Tests` is a Windows Forms application for running Blueprint tests. It targets .NET 10 on Windows and is included in the repository solution. [Blueprint.slnx](../../Visual%20Studio%20Project/Blueprint.slnx)

## Run tests

1. Open `Blueprint.slnx` in Visual Studio and start the `Blueprint.Tests` project.
2. Enter the SQL Server connection string in **Connection string**. Use an account with permission to create and drop temporary test databases.
3. Check the tests you want to run and click **Run Tests**.

The selected tests run one at a time in the order shown. **Results** displays each test's elapsed time in milliseconds or the error it reported.

## Test lifecycle

Each test implements `public override long Run()` and uses the database lifecycle methods provided by `BlueprintTest`.

1. Call `DeleteDB()` before initialization to remove the fixed test database if it exists.
2. Call `InitializeDB(List<Type> entityTypes, List<BlueprintLanguage> languages)`. The base class creates the database, stores it in the private `BlueprintDatabase fDatabaseToUseForThisTest` field, and registers the supplied entities. If initialization fails after creating the database, the base class attempts to delete it.
3. Start timing after `InitializeDB` completes. Execute the test workload, then stop timing.
4. Call `DeleteDB()` again, including when the workload fails. The base class releases the database resources and drops the test database. Report any cleanup failure.

On success, `Run()` returns the measured duration as a `long`. Database initialization and deletion are outside the measured interval.

## Performance Test

`BlueprintTest_Performance` uses the database `BlueprintPerformanceTest` on the SQL Server specified in the connection string. It drops that database if it exists, recreates it, and prepares and inserts 100,000 numbered products. Each product is inserted through a separate call to `Product.Insert(product)`, without a shared SQL transaction. [Performance test source](../../Visual%20Studio%20Project/Blueprint.Tests/Performance/BlueprintTest_Performance.cs)

The title and short description use the same numbered text in each language, such as `Product 1` in English and `Προϊον 1` in Greek. Both languages use the same full description. Each product has a price of `20.75`, VAT of `24%`, a price with VAT of `25.73`, and an insertion timestamp in UTC.

The reported time covers product preparation and insertion. The runner reserves the database for one run at a time and deletes it at the end.

## Add a test

1. Derive a class from `BlueprintTest`. Give the constructor a single `string connectionString` parameter and pass it to the base constructor. [BlueprintTest.cs](../../Visual%20Studio%20Project/Blueprint.Tests/BlueprintTest.cs)
2. Implement the test lifecycle above. Use the public Entity API for reads and writes so the test exercises the same API as Blueprint applications.
3. Register the test in the form's test list. Supply a title, a short description, and a factory that creates the test with the connection string entered in the form. [Form1.cs](../../Visual%20Studio%20Project/Blueprint.Tests/Form1.cs)

[Tests index](Tests-Index.md) · [Wiki home](../README.md)

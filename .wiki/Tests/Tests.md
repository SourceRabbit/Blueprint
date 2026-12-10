# Blueprint Tests

`Blueprint.Tests` is a Windows Forms application for running Blueprint tests. It targets .NET 10 on Windows and is included in the repository solution. [Blueprint.slnx](../../Visual%20Studio%20Project/Blueprint.slnx)

## Run tests

1. Open `Blueprint.slnx` in Visual Studio and start the `Blueprint.Tests` project.
2. Enter the SQL Server connection string in **Connection string**. Use an account with permission to create and drop temporary test databases.
3. Check the tests you want to run and click **Run Tests**.

The selected tests run one at a time in the order shown. **Results** displays each test's elapsed time in milliseconds or the error it reported.

## Test lifecycle

Every test must define `InitializeDB`, `Run()`, and `DeleteDB`. The `public override long Run()` method coordinates the test.

1. Call `InitializeDB` to create a temporary database with a unique name. Store the database in the test's private `BlueprintDatabase fDatabaseToUseForThisTest` field and register the entities the test needs.
2. Start timing after `InitializeDB` completes. Execute the test workload, then stop timing and save the elapsed milliseconds.
3. Release the database resources and call `DeleteDB` at the end of `Run()` to drop the temporary database. If initialization or the workload fails after the database was created, still attempt to delete it. Report any cleanup failure.

On success, `Run()` returns the measured duration as a `long`. Database initialization and deletion are outside the measured interval.

## Performance Test

`BlueprintTest_Performance` creates a database named `BlueprintPerformanceTest_<guid>` on the SQL Server specified in the connection string. It prepares and inserts 100,000 numbered products. Each product is inserted through a separate call to `Product.Insert(product)`, without a shared SQL transaction. [Performance test source](../../Visual%20Studio%20Project/Blueprint.Tests/Performance/BlueprintTest_Performance.cs)

The title and short description use the same numbered text in each language, such as `Product 1` in English and `Προϊον 1` in Greek. Both languages use the same full description. Each product has a price of `20.75`, VAT of `24%`, a price with VAT of `25.73`, and an insertion timestamp in UTC.

The reported time covers product preparation and insertion. The temporary database is deleted at the end of the run.

## Add a test

1. Derive a class from `BlueprintTest`. Give the constructor a single `string connectionString` parameter and pass it to the base constructor. [BlueprintTest.cs](../../Visual%20Studio%20Project/Blueprint.Tests/BlueprintTest.cs)
2. Implement the test lifecycle above. Use the public Entity API for reads and writes so the test exercises the same API as Blueprint applications.
3. Register the test in the form's test list. Supply a title, a short description, and a factory that creates the test with the connection string entered in the form. [Form1.cs](../../Visual%20Studio%20Project/Blueprint.Tests/Form1.cs)

[Tests index](Tests-Index.md) · [Wiki home](../README.md)

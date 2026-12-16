# Blueprint Tests

`Blueprint.Tests` is a Windows Forms application for running Blueprint tests. It targets .NET 10 on Windows and is included in the repository solution. [Blueprint.slnx](../../Visual%20Studio%20Project/Blueprint.slnx)

## Run tests

1. Open `Blueprint.slnx` in Visual Studio and start the `Blueprint.Tests` project.
2. Enter the SQL Server connection string in **Connection string**. Use an account with permission to create and drop temporary test databases.
3. Check the tests you want to run and click **Run Tests**.

The selected tests run one at a time in the order shown. **Results** displays each test's elapsed time in milliseconds or the error it reported.

## Test lifecycle

Each test implements `public override long Run()` and uses the database lifecycle methods provided by `BlueprintTest`.

1. Override `DatabaseName` with a fixed, dedicated database name for the test. Call `DeleteDB()` before initialization to remove that database if it exists.
2. Call `InitializeDB(List<Type> entityTypes, List<BlueprintLanguage> languages)`. The base class creates the database, stores it in the private `BlueprintDatabase fDatabaseToUseForThisTest` field, and registers the supplied entities. If initialization fails after creating the database, the base class attempts to delete it.
3. Start timing after `InitializeDB` completes. Execute the test workload, then stop timing.
4. Call `DeleteDB()` again, including when the workload fails. The base class releases the database resources and drops the test database. Report any cleanup failure.

On success, `Run()` returns the measured duration as a `long`. Database initialization and deletion are outside the measured interval.

## Performance Test

`BlueprintTest_InsertEntitiesPerformance` uses the database `BlueprintPerformanceTest` on the SQL Server specified in the connection string. It drops that database if it exists, recreates it, and prepares and inserts 100,000 numbered products. Each product is inserted through a separate call to `Product.Insert(product)`, without a shared SQL transaction. [Performance test source](../../Visual%20Studio%20Project/Blueprint.Tests/InsertEntitiesPerformance/BlueprintTest_InsertEntitiesPerformance.cs)

The title and short description use the same numbered text in each language, such as `Product 1` in English and `Προϊον 1` in Greek. Both languages use the same full description. Each product has a price of `20.75`, VAT of `24%`, a price with VAT of `25.73`, and an insertion timestamp in UTC.

The reported time covers product preparation and insertion. The runner reserves the database for one run at a time and deletes it at the end.

## Product Update Test

`BlueprintTest_UpdateEntitiesPerformance` creates its own `BlueprintUpdateEntitiesPerformance` database and inserts 50,000 products one at a time. After all inserts complete, it updates the same products one at a time. The update sets the price to `25.00` and the price with VAT to `31.00` at the original rate of `24%`. It replaces both the short and full descriptions in English and Greek. The reported duration includes both phases. [Product update test source](../../Visual%20Studio%20Project/Blueprint.Tests/UpdateEntitiesPerformance/BlueprintTest_UpdateEntitiesPerformance.cs)

## Product Delete Test

`BlueprintTest_DeleteEntitiesPerformance` creates its own `BlueprintDeleteEntitiesPerformance` database and inserts 50,000 products one at a time. After all inserts complete, it deletes the same products one at a time by their generated IDs. The reported duration includes both phases. [Product delete test source](../../Visual%20Studio%20Project/Blueprint.Tests/DeleteEntitiesPerformance/BlueprintTest_DeleteEntitiesPerformance.cs)

## Default Foreign Key Test

`BlueprintTest_DefaultForeignKey` uses the dedicated `BlueprintDefaultForeignKeyTest` database. It installs the [default foreign key trigger](../Entities/EntityTriggers/PreparedTriggers/PreparedTrigger_MaintainDefaultForeignKey.md) on existing assignments, selects a different category manually and verifies how inserts, updates and deletions affect the selection and change flag. The runner drops the test database before and after the test. [Test source](../../Visual%20Studio%20Project/Blueprint.Tests/DefaultForeignKey/BlueprintTest_DefaultForeignKey.cs)

## Session Manager Test

[BlueprintTest_SessionManager](../../Visual%20Studio%20Project/Blueprint.Tests/Sessions/BlueprintTest_SessionManager.cs) simulates 1,000 concurrent users visiting 20 pages each. Four [SqlSessionManager](../Sessions/Sessions-Overview.md#sql-server) instances run in the test process and share one session table. Each front end uses a distinct SQL connection pool when pooling is enabled. The runner drops the dedicated `BlueprintSessionManagerTest` database before and after the test.

Each user opens a new session on the first page, then passes its `Guid` to `StartSessionAsync` for the next 19 pages in sequence. One round-robin counter routes every request across front ends 1, 2, 3 and 4 in order. The test checks that all 1,000 users have distinct session IDs, that each user keeps the same ID and that each front end serves 5,000 requests.

**Results** shows the total elapsed milliseconds from releasing all users until the last page completes. The 20,000 requests cover 1,000 session creations and 19,000 reads. The test calls the session API directly and excludes HTTP, page rendering, database setup, manager initialization and teardown.

## Sessions Performance Test

[BlueprintTest_SessionsPerformance](../../Visual%20Studio%20Project/Blueprint.Tests/SessionsPerformance/BlueprintTest_SessionsPerformance.cs) runs the [Session Manager Test scenario](#session-manager-test) with **1,000,000 active sessions already in SQL Server**. The runner drops the dedicated `BlueprintSessionsPerformanceTest` database before and after each run.

Four managers create the initial sessions through `StartSessionAsync()` with up to 32 simultaneous requests. Each session starts with an empty payload and the default 30-minute idle timeout. SQL Server verifies that all 1,000,000 sessions are still active before timing starts.

The timer starts when the test releases 10,000 new users together. Each user opens 20 pages in sequence, creating a new session on the first page and resuming its GUID on the next 19. One global round-robin counter distributes the 200,000 requests evenly across the four front ends.

**Results** shows the elapsed milliseconds until the last page finishes. The test verifies 10,000 distinct new IDs, 50,000 requests per front end and 1,010,000 active sessions at the end. Initial population, SQL count checks and teardown are outside the timed interval.

## Add a test

1. Put each test in its own directory. Keep it independent and define the entity contracts and helpers it needs in that directory. Do not use classes from other tests.
2. Derive a class from `BlueprintTest`. Give the constructor a single `string connectionString` parameter and pass it to the base constructor. [BlueprintTest.cs](../../Visual%20Studio%20Project/Blueprint.Tests/BlueprintTest.cs)
3. Give the test its own database and implement the lifecycle above. Use the public Entity API for reads and writes so the test exercises the same API as Blueprint applications.
4. Register the test in the form's test list. Supply a title, a short description, and a factory that creates the test with the connection string entered in the form. [Form1.cs](../../Visual%20Studio%20Project/Blueprint.Tests/Form1.cs)

[Tests index](Tests-Index.md) · [Wiki home](../README.md)

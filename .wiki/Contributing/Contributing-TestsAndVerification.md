# Tests and verification

Add tests to `Blueprint.Tests` under a namespace for the feature being tested. Derive from `BlueprintTest`, implement `RunTest()`, and register the test's creation and execution in `Program.cs`. Reuse the shared `fDatabaseConnectionString` configuration for SQL tests.

Test consumer behavior through public APIs. Do not expose implementation details or add public library hooks solely to support tests. Keep temporary test database setup and cleanup isolated from application data.

Run checks appropriate to the change. For documentation examples, verify that the code compiles and that relative links work. Update the relevant manual page when consumer behavior changes.

[Contributing](Contributing.md)

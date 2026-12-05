# System Metrics Reporter

`SqlSystemMetricsReporter` records host CPU usage, total and available physical RAM, and the application's working set. Create the reporter with the unqualified name of a table in `dbo` and a positive `TimeSpan` for retention. `Initialize()` creates the table when it is missing.

When a `SqlDatabase` is active, the reporter uses its connection settings at initialization. To use the reporter independently, provide `ConnectionString` in the object initializer. Specify the SQL Server and an existing database in that connection string. Initialization needs permission to create the table when it is missing. Writing needs `INSERT` on the table. Deleting needs `DELETE` on the table and `SELECT` for the `SampledAtUtc` filter. [SQL Server DELETE permissions](https://learn.microsoft.com/en-us/sql/t-sql/statements/delete-transact-sql#permissions)

```csharp
using System;
using Blueprint.SystemMetricsReporter.Sql;

using (SqlSystemMetricsReporter reporter = new SqlSystemMetricsReporter("SystemMetrics", TimeSpan.FromMinutes(30)))
{
    reporter.Initialize();
    reporter.WriteReport();
}
```

The example assumes an active `SqlDatabase`. Call `WriteReport()` on your application's schedule. CPU usage is a percentage and RAM values are in bytes. An unavailable measurement is recorded as zero. Each row also contains the machine name and the UTC time at which sampling began.

`Retention` is set once in the constructor. Call `DeleteExpiredReports()` whenever your application needs to clean up old reports. It deletes rows whose UTC sample time is strictly earlier than the current UTC time minus `Retention`. The cutoff applies to the whole table, including rows recorded by other machines. For hourly or daily retention, use `TimeSpan.FromHours(...)` or `TimeSpan.FromDays(...)`.

[User manual](README.md)

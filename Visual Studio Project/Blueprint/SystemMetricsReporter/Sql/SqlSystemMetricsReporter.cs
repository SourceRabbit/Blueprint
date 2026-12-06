// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database;
using Blueprint.Database.Sql;
using Microsoft.Data.SqlClient;
using System.Data;

namespace Blueprint.SystemMetricsReporter.Sql
{
    /// <summary>Writes, reads, and deletes system metrics samples in a SQL Server table.</summary>
    public sealed class SqlSystemMetricsReporter : BlueprintSystemMetricsReporter
    {
        private readonly string fTableName;
        private string? fConfiguredConnectionString;
        private string fConnectionString = string.Empty;

        /// <summary>Configures the table and the duration for which to retain its reports.</summary>
        /// <param name="tableName">The unqualified table name in the dbo schema, supplied without SQL quoting.</param>
        /// <param name="retention">The positive duration for which to retain reports.</param>
        /// <exception cref="ArgumentNullException">The table name is null.</exception>
        /// <exception cref="ArgumentException">The table name is invalid.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The retention duration is zero or negative.</exception>
        public SqlSystemMetricsReporter(string tableName, TimeSpan retention) : base(retention)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
            if (tableName.Length > 128 || tableName != tableName.Trim() || tableName.Any(char.IsControl))
            {
                throw new ArgumentException("The table name must contain 1 to 128 characters without control characters or surrounding whitespace.", nameof(tableName));
            }

            fTableName = "[dbo].[" + tableName.Replace("]", "]]") + "]";
        }

        /// <summary>Creates the target table if it does not exist and captures the SQL connection settings.</summary>
        /// <exception cref="InvalidOperationException">No connection string was supplied and there is no active SqlDatabase.</exception>
        /// <exception cref="ArgumentException">The selected connection settings are invalid or target a system database.</exception>
        /// <exception cref="SqlException">Connecting to the database or preparing the table fails.</exception>
        protected override void InitializeReporter()
        {
            string? connectionString = fConfiguredConnectionString;
            if (connectionString == null)
            {
                if (BlueprintDatabase.ACTIVE_INSTANCE is not SqlDatabase database)
                {
                    throw new InvalidOperationException("Configure ConnectionString or initialize a SqlDatabase before initializing the reporter.");
                }

                connectionString = database.ConnectionString;
            }

            SqlConnectionStringBuilder settings = new SqlConnectionStringBuilder(connectionString) { Enlist = false };
            if (string.IsNullOrWhiteSpace(settings.DataSource) || string.IsNullOrWhiteSpace(settings.InitialCatalog) ||
                !string.IsNullOrEmpty(settings.AttachDBFilename))
            {
                throw new ArgumentException("Specify Server and Database without AttachDBFilename.", nameof(ConnectionString));
            }

            if (new[] { "master", "model", "msdb", "tempdb" }.Contains(settings.InitialCatalog, StringComparer.OrdinalIgnoreCase))
            {
                throw new ArgumentException("A system database cannot be used to store system metrics.", nameof(ConnectionString));
            }

            using (SqlConnection connection = new SqlConnection(settings.ConnectionString))
            {
                connection.Open();
                using (SqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = $"""
                        IF OBJECT_ID(@tableName, N'U') IS NULL
                        BEGIN
                            BEGIN TRY
                                CREATE TABLE {fTableName}
                                (
                                    [ID] bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
                                    [SampledAtUtc] datetime2(0) NOT NULL,
                                    [MachineName] nvarchar(255) NOT NULL,
                                    [CpuUsagePercent] float(53) NOT NULL,
                                    [SystemTotalRamBytes] bigint NOT NULL,
                                    [SystemAvailableRamBytes] bigint NOT NULL,
                                    [ApplicationWorkingSetBytes] bigint NOT NULL,
                                    INDEX [IX_SampledAtUtc] NONCLUSTERED ([SampledAtUtc])
                                );
                            END TRY
                            BEGIN CATCH
                                -- Another reporter may have created the table concurrently.
                                IF ERROR_NUMBER() <> 2714 OR OBJECT_ID(@tableName, N'U') IS NULL
                                    THROW;
                            END CATCH;
                        END;
                        """;
                    command.Parameters.Add("@tableName", SqlDbType.NVarChar, 266).Value = fTableName;
                    command.ExecuteNonQuery();
                }
            }

            fConnectionString = settings.ConnectionString;
        }

        /// <summary>Collects one sample and inserts it into the configured SQL Server table.</summary>
        /// <exception cref="ObjectDisposedException">The reporter has been disposed.</exception>
        /// <exception cref="InvalidOperationException">The reporter has not been initialized.</exception>
        /// <exception cref="SqlException">Connecting to the database or inserting the sample fails.</exception>
        public override void WriteReport()
        {
            SystemMetricsSample sample = CollectSample();
            using (SqlConnection connection = new SqlConnection(fConnectionString))
            {
                connection.Open();
                using (SqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = $"""
                        INSERT INTO {fTableName}
                            ([SampledAtUtc], [MachineName], [CpuUsagePercent], [SystemTotalRamBytes], [SystemAvailableRamBytes], [ApplicationWorkingSetBytes])
                        VALUES
                            (@sampledAtUtc, @machineName, @cpuUsagePercent, @systemTotalRamBytes, @systemAvailableRamBytes, @applicationWorkingSetBytes);
                        """;
                    command.Parameters.Add(new SqlParameter("@sampledAtUtc", SqlDbType.DateTime2) { Scale = 0, Value = sample.SampledAtUtc });
                    command.Parameters.Add("@machineName", SqlDbType.NVarChar, 255).Value = sample.MachineName;
                    command.Parameters.Add("@cpuUsagePercent", SqlDbType.Float).Value = sample.CpuUsagePercent;
                    command.Parameters.Add("@systemTotalRamBytes", SqlDbType.BigInt).Value = sample.SystemTotalRamBytes;
                    command.Parameters.Add("@systemAvailableRamBytes", SqlDbType.BigInt).Value = sample.SystemAvailableRamBytes;
                    command.Parameters.Add("@applicationWorkingSetBytes", SqlDbType.BigInt).Value = sample.ApplicationWorkingSetBytes;
                    command.ExecuteNonQuery();
                }
            }
        }

        /// <summary>Reads reports within the requested period from the configured SQL Server table.</summary>
        /// <param name="period">The positive duration to look back from the current UTC time.</param>
        /// <param name="machineName">The machine name to match, or null to include all machines.</param>
        /// <returns>A read-only list ordered from newest to oldest, or an empty list when no reports match.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The period is zero or negative.</exception>
        /// <exception cref="ArgumentException">The machine name is empty, consists of whitespace, or exceeds 255 characters.</exception>
        /// <exception cref="ObjectDisposedException">The reporter has been disposed.</exception>
        /// <exception cref="InvalidOperationException">The reporter has not been initialized.</exception>
        /// <exception cref="SqlException">Connecting to the database or reading reports fails.</exception>
        public override IReadOnlyList<SystemMetricsSample> ReadReports(TimeSpan period, string? machineName = null)
        {
            if (machineName != null && (string.IsNullOrWhiteSpace(machineName) || machineName.Length > 255))
            {
                throw new ArgumentException("The machine name must contain 1 to 255 characters and cannot consist only of whitespace.", nameof(machineName));
            }

            (DateTime fromUtc, DateTime toUtc) = GetReportRangeUtc(period);
            List<SystemMetricsSample> reports = new List<SystemMetricsSample>();
            using (SqlConnection connection = new SqlConnection(fConnectionString))
            {
                connection.Open();
                using (SqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = $"""
                        SELECT [SampledAtUtc], [MachineName], [CpuUsagePercent], [SystemTotalRamBytes], [SystemAvailableRamBytes], [ApplicationWorkingSetBytes]
                        FROM {fTableName}
                        WHERE [SampledAtUtc] >= @fromUtc AND [SampledAtUtc] <= @toUtc
                        """;
                    command.Parameters.Add(new SqlParameter("@fromUtc", SqlDbType.DateTime2) { Scale = 7, Value = fromUtc });
                    command.Parameters.Add(new SqlParameter("@toUtc", SqlDbType.DateTime2) { Scale = 7, Value = toUtc });
                    if (machineName != null)
                    {
                        command.CommandText += " AND [MachineName] = @machineName";
                        command.Parameters.Add("@machineName", SqlDbType.NVarChar, 255).Value = machineName;
                    }

                    command.CommandText += " ORDER BY [SampledAtUtc] DESC;";
                    using (SqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            DateTime sampledAtUtc = DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc);
                            reports.Add(new SystemMetricsSample(sampledAtUtc, reader.GetString(1), reader.GetDouble(2),
                                reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5)));
                        }
                    }
                }
            }

            return reports.AsReadOnly();
        }

        /// <summary>Reads the distinct machine names in the configured SQL Server table.</summary>
        /// <returns>The machine names in ascending order, or an empty list when there are no reports.</returns>
        /// <exception cref="ObjectDisposedException">The reporter has been disposed.</exception>
        /// <exception cref="InvalidOperationException">The reporter has not been initialized.</exception>
        /// <exception cref="SqlException">Connecting to the database or reading machine names fails.</exception>
        public override List<string> ReadMachineNames()
        {
            EnsureInitialized();
            List<string> machineNames = new List<string>();
            using (SqlConnection connection = new SqlConnection(fConnectionString))
            {
                connection.Open();
                using (SqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = $"SELECT DISTINCT [MachineName] FROM {fTableName} ORDER BY [MachineName];";
                    using (SqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            machineNames.Add(reader.GetString(0));
                        }
                    }
                }
            }

            return machineNames;
        }

        /// <summary>Deletes reports older than the retention cutoff from the configured SQL Server table.</summary>
        /// <exception cref="ObjectDisposedException">The reporter has been disposed.</exception>
        /// <exception cref="InvalidOperationException">The reporter has not been initialized.</exception>
        /// <exception cref="SqlException">Connecting to the database or deleting expired reports fails.</exception>
        public override void DeleteExpiredReports()
        {
            DateTime cutoffUtc = GetRetentionCutoffUtc();
            using (SqlConnection connection = new SqlConnection(fConnectionString))
            {
                connection.Open();
                using (SqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = $"DELETE FROM {fTableName} WHERE [SampledAtUtc] < @cutoffUtc;";
                    command.Parameters.Add(new SqlParameter("@cutoffUtc", SqlDbType.DateTime2) { Scale = 7, Value = cutoffUtc });
                    command.ExecuteNonQuery();
                }
            }
        }

        /// <summary>The optional SQL connection settings for an existing database. When unset, initialization uses the active SqlDatabase.</summary>
        public string? ConnectionString
        {
            get
            {
                return fConfiguredConnectionString;
            }
            init
            {
                fConfiguredConnectionString = value;
            }
        }
    }
}

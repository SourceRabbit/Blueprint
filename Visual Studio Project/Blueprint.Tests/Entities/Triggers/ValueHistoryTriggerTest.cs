// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database.Sql;
using Blueprint.Entities;
using Blueprint.Entities.Annotations;
using Blueprint.Entities.Triggers;
using Blueprint.Fundamentals;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations.Schema;

namespace Blueprint.Tests.Entities.Triggers
{
    /// <summary>A source with a nullable price on a mapped SQL column.</summary>
    [Entity("value_history_samples")]
    public abstract class ValueHistorySample : BlueprintEntityDB
    {
        [Column("sample_price"), Precision(18, 2)]
        public abstract decimal? Price { get; set; }

        public abstract int Stock { get; set; }

        /// <summary>Records changes to the price by UTC date.</summary>
        /// <param name="triggers">The source entity trigger builder.</param>
        [EntityTriggers]
        public static void ConfigureTriggers(EntityTriggerBuilder<ValueHistorySample> triggers)
        {
            triggers.MaintainValueHistory<ValueHistoryEntry, decimal?>("TR_ValueHistorySample",
                row => row.Price, row => row.SampleID, row => row.PriceDate, row => row.Price);
        }
    }

    /// <summary>The last price recorded for a source on a UTC date.</summary>
    [Entity("value_history_entries")]
    [EntityIndex("UX_ValueHistory_Source_Date", nameof(SampleID), nameof(PriceDate), IsUnique = true)]
    public abstract class ValueHistoryEntry : BlueprintEntityDB
    {
        [Column("sample_id")]
        public abstract long SampleID { get; set; }

        [ForeignKey(nameof(SampleID))]
        public abstract ValueHistorySample Sample { get; set; }

        [Column("price_date", TypeName = "date")]
        public abstract DateOnly PriceDate { get; set; }

        [Column("daily_price"), Precision(18, 2)]
        public abstract decimal? Price { get; set; }
    }

    /// <summary>Verifies daily value history through entity writes and multi-row SQL updates.</summary>
    internal sealed class ValueHistoryTriggerTest : BlueprintTest
    {
        /// <summary>Checks insertion, unchanged values, null transitions, UTC dates and transaction rollback.</summary>
        public override void RunTest()
        {
            string name = "BlueprintValueHistory_" + Guid.NewGuid().ToString("N");
            string server = Environment.GetEnvironmentVariable("BLUEPRINT_TEST_SQL_CONNECTION_STRING") ?? fDatabaseConnectionString;
            string master = new SqlConnectionStringBuilder(server) { InitialCatalog = "master", Pooling = false }.ConnectionString;
            string connection = new SqlConnectionStringBuilder(server) { InitialCatalog = name, Pooling = false }.ConnectionString;
            List<BlueprintLanguage> languages = new List<BlueprintLanguage> { new BlueprintLanguage(1, string.Empty) };
            SqlTestHelper.Execute(master, $"CREATE DATABASE [{name}]");
            try
            {
                using (SqlDatabase database = new SqlDatabase(name, connection, languages))
                {
                    database.RegisterEntities(typeof(ValueHistorySample), typeof(ValueHistoryEntry));
                    ValueHistorySample first = ValueHistorySample.Create();
                    first.Price = 10.00m;
                    ValueHistorySample second = ValueHistorySample.Create();
                    ValueHistorySample.Insert(first);
                    ValueHistorySample.Insert(second);
                    Assert(!ValueHistoryEntry.Where(row => row.ID > 0).Any(), "Inserts must start with an empty history.");

                    SqlTestHelper.Execute(connection, "UPDATE dbo.value_history_samples SET sample_price = sample_price;");
                    SqlTestHelper.Execute(connection, "UPDATE dbo.value_history_samples SET Stock = 1;");
                    Assert(!ValueHistoryEntry.Where(row => row.ID > 0).Any(), "Unchanged values and stock updates must leave the history empty.");

                    DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
                    first.Price = 12.50m;
                    ValueHistorySample.Update(first);
                    ValueHistoryEntry entry = ValueHistoryEntry.Where(row => row.SampleID == first.ID).Single();
                    Assert(entry.Price == 12.50m && entry.PriceDate == today, "The first price change must store today's UTC value.");

                    SqlTestHelper.Execute(connection, $"""
                        INSERT dbo.value_history_entries (sample_id, price_date, daily_price)
                        VALUES ({first.ID}, DATEADD(day, -1, CONVERT(date, SYSUTCDATETIME())), 8.00);
                        UPDATE dbo.value_history_samples
                        SET sample_price = CASE WHEN ID = {first.ID} THEN NULL ELSE 7.50 END;
                        """);
                    ValueHistoryEntry[] history = ValueHistoryEntry.Where(row => row.ID > 0).ToArray();
                    Assert(history.Length == 3, "A multi-row change must update today's row and insert the second source's first row.");
                    Assert(history.Single(row => row.ID == entry.ID).Price == null, "A change to null must update today's row in place.");
                    Assert(history.Single(row => row.SampleID == second.ID).Price == 7.50m, "A change from null must create a history row.");
                    Assert(history.Single(row => row.PriceDate < today).Price == 8.00m, "Older dates must retain their values.");

                    SqlTestHelper.Execute(connection, "BEGIN TRANSACTION; UPDATE dbo.value_history_samples SET sample_price = 9.00; ROLLBACK TRANSACTION;");
                    Assert(ValueHistoryEntry.Where(row => row.ID == entry.ID).Single().Price == null, "Rolling back the source update must roll back history.");
                }

                using (SqlDatabase database = new SqlDatabase(name, connection, languages))
                {
                    database.RegisterEntities(typeof(ValueHistorySample), typeof(ValueHistoryEntry));
                    Assert(ValueHistoryEntry.Where(row => row.ID > 0).Count() == 3, "Registering an existing rule must preserve history.");
                }
                Console.WriteLine($"Value history trigger tests passed: {getAssertionCount()} assertions.");
            }
            finally
            {
                SqlTestHelper.Execute(master, $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]");
            }
        }
    }
}

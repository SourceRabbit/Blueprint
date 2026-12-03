// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database.Sql;
using Blueprint.Entities;
using Blueprint.Entities.Annotations;
using Blueprint.Entities.Triggers;
using Blueprint.Fundamentals;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations.Schema;

namespace Blueprint.Tests.Entities.Triggers
{
    /// <summary>A source with a nullable price on a mapped SQL column.</summary>
    [Entity("value_history_samples")]
    public abstract class ValueHistorySample : BlueprintEntityDB
    {
        [Column("sample_price"), Precision(18, 2)]
        public abstract decimal? Price { get; set; }

        [Column("lowest_price"), Precision(18, 2), DatabaseGenerated(DatabaseGeneratedOption.Computed)]
        public abstract decimal? LowestPrice { get; }

        [Precision(18, 2), DatabaseGenerated(DatabaseGeneratedOption.Computed)]
        public abstract decimal? TodayPrice { get; }

        [Precision(18, 2), DatabaseGenerated(DatabaseGeneratedOption.Computed)]
        public abstract decimal? PreviousLowestPrice { get; }

        [Precision(18, 2), DatabaseGenerated(DatabaseGeneratedOption.Computed)]
        public abstract decimal? HistoryMinimum { get; }

        [Column("price_changed"), DefaultValue(false), DatabaseGenerated(DatabaseGeneratedOption.Computed)]
        public abstract bool PriceChanged { get; }

        public abstract int Stock { get; set; }

        /// <summary>Records changes to the price by UTC date and maintains the 30-day minimum.</summary>
        /// <param name="triggers">The source entity trigger builder.</param>
        [EntityTriggers]
        public static void ConfigureTriggers(EntityTriggerBuilder<ValueHistorySample> triggers)
        {
            triggers.TriggerSequence(
                name: "TR_ValueHistorySample",
                whenUpdate: row => row.Price,
                steps: sequence =>
                {
                    sequence.MaintainValueHistory<ValueHistoryEntry>(row => row.SampleID, row => row.PriceDate, row => row.Price)
                        .MaintainMinimum(row => row.LowestPrice, 30)
                        .MaintainMinimum(row => row.TodayPrice, 1)
                        .MaintainMinimum(row => row.PreviousLowestPrice, 30, includeToday: false);
                    sequence.UpdateField(target: row => row.PriceChanged, value: true);
                });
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

        /// <summary>Maintains the previous minimum on each affected parent after a history write.</summary>
        /// <param name="triggers">The history entity trigger builder.</param>
        [EntityTriggers]
        public static void ConfigureTriggers(EntityTriggerBuilder<ValueHistoryEntry> triggers)
        {
            triggers.Add(whenInsert: row => row.Price, steps: MaintainMinimum);
            triggers.Add(whenUpdate: row => row.Price, steps: MaintainMinimum);
            triggers.Add(whenDelete: row => row.Price, steps: MaintainMinimum);
        }

        /// <summary>Declares the same calculation for each history event.</summary>
        /// <param name="steps">The builder for the event's steps.</param>
        private static void MaintainMinimum(RowTriggerBuilder<ValueHistoryEntry, decimal?> steps)
        {
            steps.MaintainParentMinimum<ValueHistorySample>(row => row.SampleID, row => row.PriceDate, row => row.HistoryMinimum, 30, includeToday: false);
        }
    }

    /// <summary>Verifies daily value history through entity writes and multi-row SQL updates.</summary>
    internal sealed class ValueHistoryTriggerTest : BlueprintTest
    {
        /// <summary>Checks daily history, the rolling minimum, rollback and trigger repair.</summary>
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
                long firstID;
                using (SqlDatabase database = new SqlDatabase(name, connection, languages))
                {
                    database.RegisterEntities(typeof(ValueHistorySample), typeof(ValueHistoryEntry));
                    Assert(SqlTestHelper.Scalar(connection, "SELECT COUNT(*) FROM sys.triggers WHERE parent_id = OBJECT_ID(N'dbo.value_history_samples');") == 1,
                        "All sequence steps must be emitted into a single trigger.");
                    Assert(SqlTestHelper.Scalar(connection, """
                        DECLARE @definition nvarchar(max) = OBJECT_DEFINITION(OBJECT_ID(N'dbo.TR_ValueHistorySample'));
                        DECLARE @history int = CHARINDEX(N'INSERT [dbo].[value_history_entries]', @definition);
                        SELECT CASE WHEN @history > 0 AND CHARINDEX(N'UPDATE source SET [price_changed]', @definition) > @history THEN 1 ELSE 0 END;
                        """) == 1, "The field assignment must follow the history write in the same trigger.");
                    ValueHistorySample first = ValueHistorySample.Create();
                    first.Price = 100.00m;
                    ValueHistorySample second = ValueHistorySample.Create();
                    ValueHistorySample.Insert(first);
                    ValueHistorySample.Insert(second);
                    firstID = first.ID;
                    Assert(!ValueHistoryEntry.Where(row => row.ID > 0).Any(), "Inserts must start with an empty history.");
                    Assert(ValueHistorySample.Where(row => row.ID == firstID).Single().LowestPrice == null, "The minimum must start empty even when the source has a price.");
                    Assert(ValueHistorySample.Where(row => row.ID == second.ID).Single().LowestPrice == null, "The minimum must stay null when there is no price.");

                    SqlTestHelper.Execute(connection, "UPDATE dbo.value_history_samples SET sample_price = sample_price;");
                    SqlTestHelper.Execute(connection, "UPDATE dbo.value_history_samples SET Stock = 1;");
                    Assert(!ValueHistoryEntry.Where(row => row.ID > 0).Any(), "Unchanged values and stock updates must leave the history empty.");
                    Assert(ValueHistorySample.Where(row => row.ID == firstID).Single().LowestPrice == null, "An unchanged value must leave the minimum empty.");
                    Assert(!ValueHistorySample.Where(row => row.PriceChanged).Any(), "Inserts, unchanged prices, and stock updates must leave flags false.");

                    DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
                    DateOnly yesterday = today.AddDays(-1);
                    first.Price = 120.00m;
                    ValueHistorySample.Update(first);
                    ValueHistoryEntry[] firstHistory = ValueHistoryEntry.Where(row => row.SampleID == first.ID).ToArray();
                    Assert(firstHistory.Length == 2, "The first price change must create two daily rows.");
                    ValueHistoryEntry entry = firstHistory.Single(row => row.PriceDate == today);
                    ValueHistoryEntry previousEntry = firstHistory.Single(row => row.PriceDate == yesterday);
                    Assert(entry.Price == 120.00m, "Today's row must store the new price.");
                    Assert(previousEntry.Price == 100.00m, "A missing yesterday row must store the price before the update.");
                    Assert(ValueHistorySample.Where(row => row.ID == firstID).Single().LowestPrice == 100.00m, "The first price increase must keep the previous price as the minimum.");
                    Assert(ValueHistorySample.Where(row => row.ID == firstID).Single().TodayPrice == 120.00m, "A second minimum step must use its own window.");
                    Assert(first.PriceChanged && !ValueHistorySample.Where(row => row.ID == second.ID).Single().PriceChanged,
                        "Only the changed row must be marked, and entity writes must return the trigger-generated value.");

                    SqlTestHelper.Execute(connection, $"""
                        INSERT dbo.value_history_entries (sample_id, price_date, daily_price)
                        VALUES ({first.ID}, DATEADD(day, -29, CONVERT(date, SYSUTCDATETIME())), 90.00),
                            ({first.ID}, DATEADD(day, -30, CONVERT(date, SYSUTCDATETIME())), 1.00);
                        UPDATE dbo.value_history_samples
                        SET sample_price = CASE WHEN ID = {first.ID} THEN NULL ELSE 7.50 END;
                        """);
                    ValueHistoryEntry[] history = ValueHistoryEntry.Where(row => row.ID > 0).ToArray();
                    Assert(history.Length == 6, "A multi-row change must update today's row and insert both dates for the second source.");
                    Assert(history.Single(row => row.ID == entry.ID).Price == null, "A change to null must update today's row in place.");
                    Assert(history.Single(row => row.ID == previousEntry.ID).Price == 100.00m, "An existing yesterday row must retain its value on another update.");
                    Assert(history.Single(row => row.SampleID == second.ID && row.PriceDate == today).Price == 7.50m, "A change from null must store today's new value.");
                    Assert(history.Single(row => row.SampleID == second.ID && row.PriceDate == yesterday).Price == null, "A missing yesterday row must preserve a previous null value.");
                    Assert(history.Single(row => row.PriceDate == today.AddDays(-29)).Price == 90.00m, "Older dates must retain their values.");
                    Assert(ValueHistorySample.Where(row => row.ID == firstID).Single().LowestPrice == 90.00m, "The minimum must include day 29, exclude day 30 and skip nulls.");
                    Assert(ValueHistorySample.Where(row => row.ID == second.ID).Single().LowestPrice == 7.50m, "The minimum must include the current value.");
                    Assert(ValueHistorySample.Where(row => row.ID == second.ID).Single().PreviousLowestPrice == null, "A minimum that excludes today must stay null when earlier values are missing.");
                    Assert(ValueHistorySample.Where(row => row.PriceChanged).Count() == 2, "Changes to and from null must mark both changed rows.");

                    ValueHistorySample third = ValueHistorySample.Create();
                    ValueHistorySample.Insert(third);
                    SqlTestHelper.Execute(connection, "BEGIN TRANSACTION; UPDATE dbo.value_history_samples SET sample_price = 9.00; ROLLBACK TRANSACTION;");
                    Assert(ValueHistoryEntry.Where(row => row.ID == entry.ID).Single().Price == null, "Rolling back the source update must undo changes to existing history.");
                    Assert(!ValueHistoryEntry.Where(row => row.SampleID == third.ID).Any(), "Rolling back the first update must undo both history inserts.");
                    Assert(ValueHistorySample.Where(row => row.ID == firstID).Single().LowestPrice == 90.00m, "Rolling back the source update must undo the change to the minimum.");
                    Assert(!ValueHistorySample.Where(row => row.ID == third.ID).Single().PriceChanged, "Rolling back an update must also undo its flag assignment.");
                }

                SqlTestHelper.Execute(connection, "DISABLE TRIGGER dbo.TR_ValueHistorySample ON dbo.value_history_samples; UPDATE dbo.value_history_samples SET lowest_price = NULL;");
                using (SqlDatabase database = new SqlDatabase(name, connection, languages))
                {
                    database.RegisterEntities(typeof(ValueHistorySample), typeof(ValueHistoryEntry));
                    Assert(ValueHistoryEntry.Where(row => row.ID > 0).Count() == 6, "Registering an existing rule must preserve history.");
                    Assert(ValueHistorySample.Where(row => row.ID == firstID).Single().LowestPrice == null, "Repairing the trigger must leave the minimum unchanged.");
                    SqlTestHelper.Execute(connection, $"UPDATE dbo.value_history_samples SET sample_price = 80.00 WHERE ID = {firstID};");
                    Assert(ValueHistorySample.Where(row => row.ID == firstID).Single().LowestPrice == 80.00m, "A repaired trigger must resume updating the minimum on actual changes.");
                    Assert(ValueHistorySample.Where(row => row.ID == firstID).Single().PreviousLowestPrice == 90.00m, "Excluding today must skip the new lower price and keep the minimum of the preceding 29 dates.");
                    Assert(ValueHistorySample.Where(row => row.ID == firstID).Single().HistoryMinimum == 90.00m, "A history write from the source trigger must update the parent minimum.");
                    CheckHistoryEvents(connection);
                }
                Console.WriteLine($"Value history trigger tests passed: {getAssertionCount()} assertions.");
            }
            finally
            {
                SqlTestHelper.Execute(master, $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]");
            }
        }

        /// <summary>Checks separate row events, old and new parent IDs, and the UTC date window.</summary>
        /// <param name="connection">The connection string for the temporary database.</param>
        private void CheckHistoryEvents(string connection)
        {
            Assert(SqlTestHelper.Scalar(connection, "SELECT COUNT(*) FROM sys.triggers WHERE parent_id = OBJECT_ID(N'dbo.value_history_entries');") == 3,
                "Insert, update and delete must each have their own trigger.");
            ValueHistorySample first = ValueHistorySample.Create();
            ValueHistorySample second = ValueHistorySample.Create();
            ValueHistorySample.Insert(first);
            ValueHistorySample.Insert(second);
            long firstID = first.ID;
            long secondID = second.ID;
            SqlTestHelper.Execute(connection, $"""
                DECLARE @today date = CONVERT(date, SYSUTCDATETIME());
                INSERT dbo.value_history_entries (sample_id, price_date, daily_price)
                VALUES ({firstID}, @today, 1.00), ({firstID}, DATEADD(day, -30, @today), 2.00),
                    ({firstID}, DATEADD(day, -29, @today), 100.00), ({firstID}, DATEADD(day, -1, @today), 80.00),
                    ({secondID}, DATEADD(day, -2, @today), 120.00);
                """);
            Assert(ValueHistorySample.Where(row => row.ID == firstID).Single().HistoryMinimum == 80.00m, "Insert must ignore today and day 30.");
            Assert(ValueHistorySample.Where(row => row.ID == secondID).Single().HistoryMinimum == 120.00m, "Insert must maintain all parents in the batch.");

            SqlTestHelper.Execute(connection, $"UPDATE dbo.value_history_entries SET daily_price = 70.00 WHERE sample_id = {firstID} AND daily_price = 80.00;");
            Assert(ValueHistorySample.Where(row => row.ID == firstID).Single().HistoryMinimum == 70.00m, "A price update must refresh the parent minimum.");
            SqlTestHelper.Execute(connection, $"UPDATE dbo.value_history_entries SET sample_id = {secondID} WHERE sample_id = {firstID} AND daily_price = 70.00;");
            Assert(ValueHistorySample.Where(row => row.ID == firstID).Single().HistoryMinimum == 100.00m, "Moving a row must refresh its old parent and retain day 29.");
            Assert(ValueHistorySample.Where(row => row.ID == secondID).Single().HistoryMinimum == 70.00m, "Moving a row must refresh its new parent.");

            SqlTestHelper.Execute(connection, $"DELETE dbo.value_history_entries WHERE sample_id = {secondID} AND daily_price = 70.00;");
            Assert(ValueHistorySample.Where(row => row.ID == secondID).Single().HistoryMinimum == 120.00m, "Deleting the minimum must reveal the next value.");
            SqlTestHelper.Execute(connection, $"DELETE dbo.value_history_entries WHERE sample_id IN ({firstID}, {secondID}) AND daily_price >= 100.00;");
            Assert(ValueHistorySample.Where(row => row.ID == firstID).Single().HistoryMinimum == null, "Deleting the last eligible price must clear the minimum.");
            Assert(ValueHistorySample.Where(row => row.ID == secondID).Single().HistoryMinimum == null, "A multi-row delete must clear each affected minimum.");
        }
    }
}

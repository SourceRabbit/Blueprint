// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database.Sql;
using Blueprint.Entities;
using Blueprint.Entities.Annotations;
using Blueprint.Entities.Triggers.PreparedTriggers;
using Blueprint.Fundamentals;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations.Schema;

namespace Blueprint.Tests.Entities.Triggers
{
    [Entity("minimum_parents")]
    public abstract class MinimumParent : BlueprintEntityRAM
    {
        [Precision(18, 2), DatabaseGenerated(DatabaseGeneratedOption.Computed), Column("lowest")]
        public abstract decimal? Lowest { get; }
    }

    [Entity("minimum_history", UseSqlOutputClause = false)]
    public abstract class MinimumHistory : BlueprintEntityDB
    {
        [Column("parent_id")]
        public abstract long ParentID { get; set; }

        [ForeignKey(nameof(ParentID))]
        public abstract MinimumParent Parent { get; set; }

        [Column("history_date", TypeName = "date")]
        public abstract DateOnly Day { get; set; }

        [Precision(18, 2), Column("amount")]
        public abstract decimal? Amount { get; set; }
    }

    internal sealed class PreparedParentMinimumTriggerTest : BlueprintTest
    {
        /// <summary>Checks UTC boundaries, backfill, the three SQL events and reuse of existing trigger names.</summary>
        public override void RunTest()
        {
            string name = "BlueprintParentMinimum_" + Guid.NewGuid().ToString("N");
            string server = Environment.GetEnvironmentVariable("BLUEPRINT_TEST_SQL_CONNECTION_STRING") ?? fDatabaseConnectionString;
            string master = new SqlConnectionStringBuilder(server) { InitialCatalog = "master", Pooling = false }.ConnectionString;
            string connection = new SqlConnectionStringBuilder(server) { InitialCatalog = name, Pooling = false }.ConnectionString;
            SqlTestHelper.Execute(master, $"CREATE DATABASE [{name}]");
            try
            {
                using (SqlDatabase database = new SqlDatabase(name, connection, [new BlueprintLanguage(1, string.Empty)]))
                {
                    database.RegisterEntities(typeof(MinimumHistory));
                    MinimumParent first = MinimumParent.Create();
                    MinimumParent second = MinimumParent.Create();
                    MinimumParent empty = MinimumParent.Create();
                    MinimumParent.Insert([first, second, empty]);
                    SqlTestHelper.Execute(connection, $"""
                        DECLARE @today date = CONVERT(date, SYSUTCDATETIME());
                        UPDATE dbo.minimum_parents SET lowest=999;
                        INSERT dbo.minimum_history (ID, parent_id, history_date, amount) VALUES
                            (101, {first.ID}, DATEADD(day, -29, @today), 20), (102, {first.ID}, DATEADD(day, -30, @today), 1),
                            (103, {first.ID}, @today, 2), (104, {first.ID}, DATEADD(day, 1, @today), 3),
                            (105, {first.ID}, DATEADD(day, -1, @today), 25), (106, {second.ID}, DATEADD(day, -1, @today), 50),
                            (107, {second.ID}, DATEADD(day, -1, @today), NULL);
                        """);
                    SqlTestHelper.Execute(connection, """
                        CREATE TRIGGER dbo.TR_MinimumHistory_Amount_Delete ON dbo.minimum_history AFTER DELETE
                        AS BEGIN SET NOCOUNT ON; END;
                        """);
                    long oldDeleteTriggerID = SqlTestHelper.Scalar(connection, "SELECT OBJECT_ID(N'dbo.TR_MinimumHistory_Amount_Delete');");
                    PreparedTrigger_MaintainParentMinimum<MinimumHistory, MinimumParent> trigger =
                        new PreparedTrigger_MaintainParentMinimum<MinimumHistory, MinimumParent>("TR_MinimumHistory_Amount",
                            nameof(MinimumHistory.Amount), nameof(MinimumHistory.ParentID), nameof(MinimumHistory.Day), nameof(MinimumParent.Lowest),
                            days: 30, includeToday: false);
                    trigger.Install(database);
                    Assert(SqlTestHelper.Scalar(connection, "SELECT OBJECT_ID(N'dbo.TR_MinimumHistory_Amount_Delete');") == oldDeleteTriggerID,
                        "A matching existing event trigger must be reused.");
                    Assert(SqlTestHelper.Scalar(connection, $"""
                        SELECT COUNT(*) FROM dbo.minimum_parents
                        WHERE (ID={first.ID} AND lowest=20) OR (ID={second.ID} AND lowest=50) OR (ID={empty.ID} AND lowest IS NULL);
                        """) == 3, "Backfill must include day 29, exclude day 30 and today, ignore nulls, and clear stale empty values.");

                    SqlTestHelper.Execute(connection, "DROP TRIGGER dbo.TR_MinimumHistory_Amount_Delete;");
                    long insertTriggerID = SqlTestHelper.Scalar(connection, "SELECT OBJECT_ID(N'dbo.TR_MinimumHistory_Amount_Insert');");
                    trigger.Install(database);
                    Assert(SqlTestHelper.Scalar(connection, "SELECT OBJECT_ID(N'dbo.TR_MinimumHistory_Amount_Insert');") == insertTriggerID,
                        "Repairing a missing event trigger must retain the other installed triggers.");

                    MinimumHistory entry = MinimumHistory.Create();
                    entry.ParentID = first.ID;
                    entry.Day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
                    entry.Amount = 12m;
                    Assert(MinimumHistory.Insert(entry) == 1, "The Entity API must insert through a table with prepared triggers.");
                    Assert(HasMinimum(connection, first.ID, 12m), "An insert in the window must update the minimum.");
                    entry.ParentID = second.ID;
                    Assert(MinimumHistory.Update(entry) == 1, "The Entity API must be able to move a row to a second parent.");
                    Assert(HasMinimum(connection, first.ID, 20m) && HasMinimum(connection, second.ID, 12m), "A move must update both parents.");

                    SqlTestHelper.Execute(connection, $"""
                        DECLARE @today date = CONVERT(date, SYSUTCDATETIME());
                        UPDATE dbo.minimum_history SET history_date=@today WHERE ID={entry.ID};
                        """);
                    Assert(HasMinimum(connection, second.ID, 50m), "Moving the date outside the window must restore the next minimum.");
                    SqlTestHelper.Execute(connection, "DELETE FROM dbo.minimum_history WHERE ID=106;");
                    Assert(SqlTestHelper.Scalar(connection, $"SELECT COUNT(*) FROM dbo.minimum_parents WHERE ID={second.ID} AND lowest IS NULL;") == 1,
                        "Deleting the last non-null value must clear the minimum.");
                    SqlTestHelper.Execute(connection, "BEGIN TRANSACTION; UPDATE dbo.minimum_history SET amount=5 WHERE ID=101; ROLLBACK TRANSACTION;");
                    Assert(HasMinimum(connection, first.ID, 20m), "A rollback must also restore the parent's minimum.");
                }
                Console.WriteLine($"Prepared parent minimum tests passed: {getAssertionCount()} assertions.");
            }
            finally
            {
                SqlTestHelper.Execute(master, $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]");
            }
        }

        /// <summary>Checks a stored minimum independently of the model and RAM cache.</summary>
        /// <param name="connectionString">The temporary database connection string.</param>
        /// <param name="id">The parent ID.</param>
        /// <param name="value">The expected minimum.</param>
        /// <returns>Whether the parent has the expected minimum.</returns>
        private static bool HasMinimum(string connectionString, long id, decimal value)
        {
            using (SqlConnection connection = new SqlConnection(connectionString))
            {
                connection.Open();
                using (SqlCommand command = new SqlCommand("SELECT COUNT(*) FROM dbo.minimum_parents WHERE ID=@id AND lowest=@value;", connection))
                {
                    command.Parameters.AddWithValue("@id", id);
                    command.Parameters.AddWithValue("@value", value);
                    return Convert.ToInt32(command.ExecuteScalar()) == 1;
                }
            }
        }
    }
}

// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database.Sql;
using Blueprint.Entities;
using Blueprint.Entities.Annotations;
using Blueprint.Entities.Triggers.PreparedTriggers;
using Blueprint.Fundamentals;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations.Schema;

namespace Blueprint.Tests.Entities.Triggers
{
    /// <summary>A source with a price and a database-maintained minimum.</summary>
    [Entity("prepared_history_products")]
    public abstract class PreparedHistoryProduct : BlueprintEntityDB
    {
        [Precision(18, 2)]
        public abstract decimal? Price { get; set; }

        [Precision(18, 2), DatabaseGenerated(DatabaseGeneratedOption.Computed)]
        public abstract decimal? LowestPrice { get; }

        [DefaultValue(false), DatabaseGenerated(DatabaseGeneratedOption.Computed)]
        public abstract bool PriceChanged { get; }
    }

    /// <summary>Stores one recorded price per source and UTC date.</summary>
    [Entity("prepared_history_prices")]
    [EntityIndex("UX_PreparedHistory_Product_Date", nameof(ProductID), nameof(PriceDate), IsUnique = true)]
    public abstract class PreparedHistoryPrice : BlueprintEntityDB
    {
        public abstract long ProductID { get; set; }

        [ForeignKey(nameof(ProductID))]
        public abstract PreparedHistoryProduct Product { get; set; }

        public abstract DateOnly PriceDate { get; set; }

        [Precision(18, 2)]
        public abstract decimal? Price { get; set; }
    }

    /// <summary>Checks manual history installation and transactional daily price maintenance.</summary>
    internal sealed class PreparedValueHistoryTriggerTest : BlueprintTest
    {
        /// <summary>Verifies actual changes, nullable prices, the minimum window and repeat installation.</summary>
        public override void RunTest()
        {
            string name = "BlueprintPreparedHistory_" + Guid.NewGuid().ToString("N");
            string server = Environment.GetEnvironmentVariable("BLUEPRINT_TEST_SQL_CONNECTION_STRING") ?? fDatabaseConnectionString;
            string master = new SqlConnectionStringBuilder(server) { InitialCatalog = "master", Pooling = false }.ConnectionString;
            string connection = new SqlConnectionStringBuilder(server) { InitialCatalog = name, Pooling = false }.ConnectionString;
            List<BlueprintLanguage> languages = new List<BlueprintLanguage> { new BlueprintLanguage(1, string.Empty) };
            SqlTestHelper.Execute(master, $"CREATE DATABASE [{name}]");
            try
            {
                using (SqlDatabase database = new SqlDatabase(name, connection, languages))
                {
                    database.RegisterEntities(typeof(PreparedHistoryProduct), typeof(PreparedHistoryPrice));
                    PreparedHistoryProduct first = PreparedHistoryProduct.Create();
                    first.Price = 100.00m;
                    PreparedHistoryProduct second = PreparedHistoryProduct.Create();
                    PreparedHistoryProduct.Insert(new PreparedHistoryProduct[] { first, second });
                    Assert(SqlTestHelper.Scalar(connection, "SELECT COUNT(*) FROM sys.triggers WHERE parent_id = OBJECT_ID(N'dbo.prepared_history_products');") == 0,
                        "Registration must leave history trigger installation to Install.");
                    SqlTestHelper.Execute(connection, $"""
                        DECLARE @today date = CONVERT(date, SYSUTCDATETIME());
                        INSERT dbo.prepared_history_prices(ProductID, PriceDate, Price)
                        VALUES ({first.ID}, DATEADD(day, -29, @today), 90.00), ({first.ID}, DATEADD(day, -30, @today), 1.00);
                        """);

                    PreparedTrigger_MaintainValueHistory<PreparedHistoryProduct, PreparedHistoryPrice> trigger =
                        new PreparedTrigger_MaintainValueHistory<PreparedHistoryProduct, PreparedHistoryPrice>("TR_PreparedHistory_Price",
                            nameof(PreparedHistoryProduct.Price), nameof(PreparedHistoryPrice.ProductID), nameof(PreparedHistoryPrice.PriceDate),
                            nameof(PreparedHistoryPrice.Price), nameof(PreparedHistoryProduct.LowestPrice), 30)
                        {
                            ChangeFlag = nameof(PreparedHistoryProduct.PriceChanged)
                        };
                    trigger.Install(database);
                    Assert(SqlTestHelper.Scalar(connection, "SELECT COUNT(*) FROM dbo.prepared_history_prices;") == 2 &&
                        SqlTestHelper.Scalar(connection, "SELECT COUNT(*) FROM dbo.prepared_history_products WHERE LowestPrice IS NOT NULL;") == 0,
                        "Installing the trigger must preserve recorded history and leave the minimum until a change.");
                    SqlTestHelper.Execute(connection, "UPDATE dbo.prepared_history_products SET Price = Price;");
                    Assert(SqlTestHelper.Scalar(connection, "SELECT COUNT(*) FROM dbo.prepared_history_prices;") == 2, "An unchanged value must not create history.");
                    Assert(SqlTestHelper.Scalar(connection, "SELECT COUNT(*) FROM dbo.prepared_history_products WHERE PriceChanged=1;") == 0,
                        "Unchanged rows must not set the flag.");

                    SqlTestHelper.Execute(connection, $"UPDATE dbo.prepared_history_products SET Price = CASE ID WHEN {first.ID} THEN 120.00 ELSE 7.50 END;");
                    Assert(SqlTestHelper.Scalar(connection, $"""
                        DECLARE @today date = CONVERT(date, SYSUTCDATETIME());
                        SELECT COUNT(*) FROM dbo.prepared_history_prices
                        WHERE (ProductID={first.ID} AND ((PriceDate=@today AND Price=120.00) OR (PriceDate=DATEADD(day,-1,@today) AND Price=100.00)))
                            OR (ProductID={second.ID} AND ((PriceDate=@today AND Price=7.50) OR (PriceDate=DATEADD(day,-1,@today) AND Price IS NULL)));
                        """) == 4, "Each changed row must record today and a missing yesterday, including a previous null value.");
                    Assert(SqlTestHelper.Scalar(connection, $"SELECT COUNT(*) FROM dbo.prepared_history_products WHERE (ID={first.ID} AND LowestPrice=90.00) OR (ID={second.ID} AND LowestPrice=7.50);") == 2,
                        "The minimum must include day 29, exclude day 30 and skip nulls.");
                    Assert(SqlTestHelper.Scalar(connection, "SELECT COUNT(*) FROM dbo.prepared_history_products WHERE PriceChanged=1;") == 2,
                        "A recorded change must set the flag on each affected row.");

                    SqlTestHelper.Execute(connection, $"UPDATE dbo.prepared_history_products SET Price=NULL WHERE ID={first.ID};");
                    SqlTestHelper.Execute(connection, $"UPDATE dbo.prepared_history_products SET PriceChanged=0 WHERE ID={first.ID};");
                    SqlTestHelper.Execute(connection, $"BEGIN TRANSACTION; UPDATE dbo.prepared_history_products SET Price=10.00 WHERE ID={first.ID}; ROLLBACK TRANSACTION;");
                    Assert(SqlTestHelper.Scalar(connection, $"""
                        DECLARE @today date = CONVERT(date, SYSUTCDATETIME());
                        SELECT COUNT(*) FROM dbo.prepared_history_prices WHERE ProductID={first.ID}
                            AND ((PriceDate=@today AND Price IS NULL) OR (PriceDate=DATEADD(day,-1,@today) AND Price=100.00));
                        """) == 2, "Same-day updates must replace today's value, preserve yesterday, and roll back together with the source write.");
                    Assert(SqlTestHelper.Scalar(connection, $"SELECT COUNT(*) FROM dbo.prepared_history_products WHERE ID={first.ID} AND LowestPrice=90.00;") == 1,
                        "Rollback must also restore the previous minimum.");
                    Assert(SqlTestHelper.Scalar(connection, $"SELECT COUNT(*) FROM dbo.prepared_history_products WHERE ID={first.ID} AND PriceChanged=0;") == 1,
                        "Rollback must restore the previous change flag.");

                    long triggerID = SqlTestHelper.Scalar(connection, "SELECT OBJECT_ID(N'dbo.TR_PreparedHistory_Price');");
                    SqlTestHelper.Execute(connection, """
                        EXEC sys.sp_addextendedproperty @name=N'Blueprint.MaintainValueHistory', @value=1,
                            @level0type=N'SCHEMA', @level0name=N'dbo', @level1type=N'TABLE', @level1name=N'prepared_history_products',
                            @level2type=N'TRIGGER', @level2name=N'TR_PreparedHistory_Price';
                        """);
                    database.RegisterEntities(typeof(PreparedHistoryProduct), typeof(PreparedHistoryPrice));
                    trigger.Install(database);
                    Assert(triggerID == SqlTestHelper.Scalar(connection, "SELECT OBJECT_ID(N'dbo.TR_PreparedHistory_Price');") &&
                        SqlTestHelper.Scalar(connection, "SELECT COUNT(*) FROM dbo.prepared_history_prices;") == 6,
                        "Registration and repeated installation must preserve the existing trigger and its history.");
                }
                Console.WriteLine($"Prepared value history tests passed: {getAssertionCount()} assertions.");
            }
            finally
            {
                SqlTestHelper.Execute(master, $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]");
            }
        }
    }
}

// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database.Sql;
using Blueprint.Entities;
using Blueprint.Entities.Annotations;
using Blueprint.Entities.Triggers;
using Blueprint.Entities.Triggers.PreparedTriggers;
using Blueprint.Fundamentals;
using Microsoft.Data.SqlClient;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations.Schema;

namespace Blueprint.Tests.Entities.Triggers
{
    [Entity("automatic_trigger_owners")]
    public abstract class AutomaticTriggerOwner : BlueprintEntityRAM
    {
        [DefaultValue(0), DatabaseGenerated(DatabaseGeneratedOption.Computed)]
        public abstract int ItemCount { get; }
    }

    [Entity("automatic_trigger_items", UseSqlOutputClause = false)]
    public abstract class AutomaticTriggerItem : BlueprintEntityDB
    {
        internal static bool UseInvalidForeignKey { get; set; }

        public abstract long OwnerID { get; set; }

        [ForeignKey(nameof(OwnerID))]
        public abstract AutomaticTriggerOwner Owner { get; set; }

        /// <summary>Declares the counter to install when the item is discovered through registration.</summary>
        /// <returns>The prepared item counter.</returns>
        public override List<BlueprintEntityTrigger> getDatabaseTriggers()
        {
            string foreignKey = UseInvalidForeignKey ? nameof(ID) : nameof(OwnerID);
            return [new PreparedTrigger_MaintainCount<AutomaticTriggerItem, AutomaticTriggerOwner>(
                "TR_AutomaticItems_Count", foreignKey, nameof(AutomaticTriggerOwner.ItemCount))];
        }
    }

    [Entity("automatic_trigger_registrations")]
    public abstract class AutomaticTriggerRegistration : BlueprintEntityDB
    {
        public abstract long ItemID { get; set; }

        [ForeignKey(nameof(ItemID))]
        public abstract AutomaticTriggerItem Item { get; set; }
    }

    internal sealed class AutomaticEntityTriggerTest : BlueprintTest
    {
        /// <summary>Checks discovery through references, registration retry and repeated installation on a single-context pool.</summary>
        public override void RunTest()
        {
            string name = "BlueprintAutomaticTriggers_" + Guid.NewGuid().ToString("N");
            string server = Environment.GetEnvironmentVariable("BLUEPRINT_TEST_SQL_CONNECTION_STRING") ?? fDatabaseConnectionString;
            string master = new SqlConnectionStringBuilder(server) { InitialCatalog = "master", Pooling = false }.ConnectionString;
            string connection = new SqlConnectionStringBuilder(server) { InitialCatalog = name, Pooling = false }.ConnectionString;
            SqlTestHelper.Execute(master, $"CREATE DATABASE [{name}]");
            try
            {
                using (SqlDatabase database = new SqlDatabase(name, connection, [new BlueprintLanguage(1, string.Empty)], poolSize: 1))
                {
                    database.RegisterEntities(typeof(AutomaticTriggerOwner));
                    AutomaticTriggerOwner owner = AutomaticTriggerOwner.Create();
                    AutomaticTriggerOwner.Insert(owner);

                    AutomaticTriggerItem.UseInvalidForeignKey = true;
                    AssertThrows<InvalidOperationException>(RegisterItems, "Registration must report an invalid trigger mapping.");
                    AssertThrows<InvalidOperationException>(CreateItem, "A failed registration must retain the previous model.");
                    Assert(AutomaticTriggerOwner.SingleOrDefault()?.ID == owner.ID, "The previous cache must remain usable.");

                    AutomaticTriggerItem.UseInvalidForeignKey = false;
                    RegisterItems();
                    const string triggerIDQuery = "SELECT COALESCE(OBJECT_ID(N'dbo.TR_AutomaticItems_Count'), 0);";
                    long triggerID = SqlTestHelper.Scalar(connection, triggerIDQuery);
                    Assert(triggerID != 0, "Registration must install the trigger declared by the related entity.");

                    AutomaticTriggerItem item = AutomaticTriggerItem.Create();
                    item.OwnerID = owner.ID;
                    Assert(AutomaticTriggerItem.Insert(item) == 1, "The Entity API must write to the table with the installed trigger.");
                    Assert(AutomaticTriggerOwner.SingleOrDefault()!.ItemCount == 1, "The automatically installed trigger must update the cached count.");

                    RegisterItems();
                    Assert(SqlTestHelper.Scalar(connection, triggerIDQuery) == triggerID, "Registration must reuse an existing trigger.");

                    /// <summary>Registers a contract that discovers the trigger owner through a relationship.</summary>
                    void RegisterItems()
                    {
                        database.RegisterEntities(typeof(AutomaticTriggerRegistration));
                    }

                    /// <summary>Attempts to create the contract whose registration failed.</summary>
                    void CreateItem()
                    {
                        database.Create<AutomaticTriggerItem>();
                    }
                }
                Console.WriteLine($"Automatic entity trigger tests passed: {getAssertionCount()} assertions.");
            }
            finally
            {
                AutomaticTriggerItem.UseInvalidForeignKey = false;
                SqlTestHelper.Execute(master, $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]");
            }
        }
    }
}

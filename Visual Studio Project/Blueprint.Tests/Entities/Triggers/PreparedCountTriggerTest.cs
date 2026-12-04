// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database.Sql;
using Blueprint.Entities;
using Blueprint.Entities.Annotations;
using Blueprint.Entities.Triggers.PreparedTriggers;
using Blueprint.Fundamentals;
using Microsoft.Data.SqlClient;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq.Expressions;

namespace Blueprint.Tests.Entities.Triggers
{
    /// <summary>A target with an explicitly mapped database-owned counter.</summary>
    [Entity("owners")]
    public abstract class Owner : BlueprintEntityRAM
    {
        public abstract string? Label { get; set; }

        [Column("item_count"), DefaultValue(0), DatabaseGenerated(DatabaseGeneratedOption.Computed)]
        public abstract int ItemCount { get; }
    }

    /// <summary>A source with an optional owner and a conditional count.</summary>
    [Entity("items")]
    public abstract class Item : BlueprintEntityDB
    {
        /// <summary>Defines the count of listed items below tier two for each owner.</summary>
        /// <returns>The prepared count trigger.</returns>
        public static PreparedTrigger_MaintainCount<Item, Owner> CreateCountTrigger()
        {
            ParameterExpression item = Expression.Parameter(typeof(Item), "item");
            MemberExpression listed = Expression.Property(item, nameof(IsListed));
            UnaryExpression tier = Expression.Convert(Expression.Property(item, nameof(Tier)), typeof(int));
            BinaryExpression include = Expression.AndAlso(listed, Expression.LessThan(tier, Expression.Constant(2)));
            return new PreparedTrigger_MaintainCount<Item, Owner>("TR_Items_OwnerCount", nameof(OwnerID), nameof(Owner.ItemCount), Expression.Lambda<Func<Item, bool>>(include, item));
        }

        [Column("owner_id")]
        public abstract long? OwnerID { get; set; }

        [ForeignKey(nameof(OwnerID))]
        public abstract Owner? Owner { get; set; }

        public abstract bool IsListed { get; set; }

        [DefaultValue((byte)0)]
        public abstract byte Tier { get; set; }
    }

    /// <summary>Exercises manual count installation, independent SQL clients, and repeated registration.</summary>
    internal sealed class PreparedCountTriggerTest : BlueprintTest
    {
        /// <summary>Checks explicit installation, set-based deltas, rollback, and read-only counter persistence.</summary>
        public override void RunTest()
        {
            string name = "BlueprintPreparedCount_" + Guid.NewGuid().ToString("N");
            string server = Environment.GetEnvironmentVariable("BLUEPRINT_TEST_SQL_CONNECTION_STRING") ?? fDatabaseConnectionString;
            string master = new SqlConnectionStringBuilder(server) { InitialCatalog = "master", Pooling = false }.ConnectionString;
            string connection = new SqlConnectionStringBuilder(server) { InitialCatalog = name, Pooling = false }.ConnectionString;
            List<BlueprintLanguage> languages = new List<BlueprintLanguage> { new BlueprintLanguage(1, string.Empty) };
            SqlTestHelper.Execute(master, $"CREATE DATABASE [{name}]");
            try
            {
                long ownerID;
                long otherID;
                long triggerID;
                using (SqlDatabase database = new SqlDatabase(name, connection, languages))
                {
                    database.RegisterEntities(typeof(Item));
                    Assert(SqlTestHelper.Scalar(connection, "SELECT COALESCE(OBJECT_ID(N'dbo.TR_Items_OwnerCount'), 0)") == 0, "Entity registration must leave count trigger installation to Install.");
                    Item.CreateCountTrigger().Install(database);
                    Owner owner = Owner.Create();
                    Assert(typeof(Owner).GetProperty(nameof(Owner.ItemCount))!.SetMethod == null && owner.GetType().GetProperty(nameof(Owner.ItemCount))!.GetSetMethod() == null, "The counter must expose only a public getter on both the contract and the generated entity.");
                    Owner other = Owner.Create();
                    Owner.Insert(new[] { owner, other });
                    ownerID = owner.ID;
                    otherID = other.ID;
                    SqlTestHelper.Execute(connection, $"INSERT dbo.items(owner_id, IsListed) VALUES ({ownerID},1)");
                    long itemID = SqlTestHelper.Scalar(connection, $"SELECT ID FROM dbo.items WHERE owner_id={ownerID}");
                    Assert(itemID > 0 && ReadCount(connection, ownerID) == 1, "The insert must generate a key and count the item.");
                    owner.Label = "Edited with a stale count";
                    Owner.Update(owner);
                    Assert(owner.ItemCount == 1 && ReadCount(connection, ownerID) == 1, "Editing the owner must preserve and reload the database counter.");
                    Owner cached = Owner.Where(row => row.ItemCount > 0).OrderByDescending(row => row.ItemCount).First();
                    Assert(cached.ID == ownerID && cached.ItemCount == 1, "The RAM cache must copy and query a getter-only counter.");
                    Assert(Owner.FromJson(cached.ToJson()).ItemCount == 1, "A JSON snapshot must round-trip a getter-only counter.");
                    SqlTestHelper.Execute(connection, $"UPDATE dbo.items SET IsListed=0 WHERE ID={itemID}");
                    Assert(ReadCount(connection, ownerID) == 0, "An item leaving the filter must be removed from the count.");
                    SqlTestHelper.Execute(connection, $"INSERT dbo.items(owner_id, IsListed) VALUES ({ownerID},1),({ownerID},1),(NULL,1),({otherID},0)");
                    Assert(ReadCount(connection, ownerID) == 2 && ReadCount(connection, otherID) == 0, "Multi-row inserts must exclude NULL keys and unlisted rows.");
                    SqlTestHelper.Execute(connection, $"UPDATE dbo.items SET owner_id={otherID} WHERE owner_id={ownerID}");
                    Assert(ReadCount(connection, ownerID) == 0 && ReadCount(connection, otherID) == 2, "Moving multiple items must update both owners.");
                    SqlTestHelper.Execute(connection, "BEGIN TRANSACTION; DELETE FROM dbo.items; ROLLBACK TRANSACTION;");
                    Assert(ReadCount(connection, otherID) == 2, "Rolling back a delete must roll back the counter.");
                    SqlTestHelper.Execute(connection, "DELETE FROM dbo.items WHERE IsListed=1");
                    Assert(ReadCount(connection, otherID) == 0, "Deleting the items must update the count.");
                    SqlTestHelper.Execute(connection, "DROP TRIGGER dbo.TR_Items_OwnerCount");
                    // Simulate an older production schema that has rows but no counter column.
                    SqlTestHelper.Execute(connection, """
                        DECLARE @constraint sysname = (
                            SELECT d.name FROM sys.default_constraints AS d JOIN sys.columns AS c
                              ON d.parent_object_id = c.object_id AND d.parent_column_id = c.column_id
                            WHERE c.object_id = OBJECT_ID(N'dbo.owners') AND c.name = N'item_count'
                        );
                        DECLARE @ddl nvarchar(max) = N'ALTER TABLE dbo.owners DROP CONSTRAINT ' + QUOTENAME(@constraint);
                        EXEC sys.sp_executesql @ddl;
                        ALTER TABLE dbo.owners DROP COLUMN item_count;
                        """);
                    SqlTestHelper.Execute(connection, $"INSERT dbo.items(owner_id, IsListed) VALUES ({ownerID},1),({ownerID},1)");
                }
                using (SqlDatabase database = new SqlDatabase(name, connection, languages))
                {
                    database.RegisterEntities(typeof(Item));
                    Assert(ReadCount(connection, ownerID) == 0, "Registration must add the explicitly mapped counter with its default.");
                    Item.CreateCountTrigger().Install(database);
                    Assert(ReadCount(connection, ownerID) == 2, "Installing a missing trigger must backfill existing rows.");
                    triggerID = SqlTestHelper.Scalar(connection, "SELECT OBJECT_ID(N'dbo.TR_Items_OwnerCount')");
                }
                using (SqlDatabase database = new SqlDatabase(name, connection, languages))
                {
                    database.RegisterEntities(typeof(Item));
                    Assert(triggerID == SqlTestHelper.Scalar(connection, "SELECT OBJECT_ID(N'dbo.TR_Items_OwnerCount')"), "Registration must leave the prepared trigger in place.");
                    SqlTestHelper.Execute(connection, $"UPDATE dbo.owners SET item_count=7 WHERE ID={ownerID}");
                    Item.CreateCountTrigger().Install(database);
                    Assert(triggerID == SqlTestHelper.Scalar(connection, "SELECT OBJECT_ID(N'dbo.TR_Items_OwnerCount')") && ReadCount(connection, ownerID) == 7, "An existing trigger must be retained without backfilling again.");
                }
                Console.WriteLine($"Prepared count trigger tests passed: {getAssertionCount()} assertions.");
            }
            finally
            {
                SqlConnection.ClearAllPools();
                SqlTestHelper.Execute(master, $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]");
            }
        }

        /// <summary>Reads the persisted count independently of EF and RAM caching.</summary>
        /// <param name="connection">The temporary database connection.</param>
        /// <param name="id">The owner ID.</param>
        /// <returns>The count stored by the server.</returns>
        private static long ReadCount(string connection, long id)
        {
            return SqlTestHelper.Scalar(connection, $"SELECT item_count FROM dbo.owners WHERE ID={id}");
        }
    }
}

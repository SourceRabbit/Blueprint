// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database.Sql;
using Blueprint.Entities;
using Blueprint.Entities.Annotations;
using Blueprint.Entities.Triggers;
using Blueprint.Fundamentals;
using Microsoft.Data.SqlClient;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Blueprint.Tests.Entities.Triggers
{
    /// <summary>A parent with a nullable database-owned value selected from its children.</summary>
    [Entity("first_value_parents")]
    public abstract class FirstValueParent : BlueprintEntityDB
    {
        [MaxLength(100), DatabaseGenerated(DatabaseGeneratedOption.Computed), Column("first_value")]
        public abstract string? FirstValue { get; }
    }

    /// <summary>A child with independently mapped foreign key, order and value columns.</summary>
    [Entity("first_value_children")]
    public abstract class FirstValueChild : BlueprintEntityDB
    {
        [Column("parent_id")]
        public abstract long? ParentID { get; set; }

        [ForeignKey(nameof(ParentID))]
        public abstract FirstValueParent? Parent { get; set; }

        [Column("sort_order")]
        public abstract int SortOrder { get; set; }

        [MaxLength(100), Column("child_value")]
        public abstract string? Value { get; set; }

        /// <summary>Maintains the value from the first child of each parent.</summary>
        /// <param name="triggers">The child entity trigger builder.</param>
        [EntityTriggers]
        public static void ConfigureTriggers(EntityTriggerBuilder<FirstValueChild> triggers)
        {
            triggers.MaintainFirstValue<FirstValueParent, string?>("TR_FirstValueChildren", row => row.ParentID, row => row.SortOrder, row => row.Value, row => row.FirstValue);
        }
    }

    /// <summary>Verifies first-value maintenance through the entity API and SQL Server.</summary>
    internal sealed class FirstValueTriggerTest : BlueprintTest
    {
        /// <summary>Checks writes, tie-breaking, moving rows, rollback, and initialization of existing parents.</summary>
        public override void RunTest()
        {
            string name = "BlueprintFirstValue_" + Guid.NewGuid().ToString("N");
            string server = Environment.GetEnvironmentVariable("BLUEPRINT_TEST_SQL_CONNECTION_STRING") ?? fDatabaseConnectionString;
            string master = new SqlConnectionStringBuilder(server) { InitialCatalog = "master", Pooling = false }.ConnectionString;
            string connection = new SqlConnectionStringBuilder(server) { InitialCatalog = name, Pooling = false }.ConnectionString;
            List<BlueprintLanguage> languages = new List<BlueprintLanguage> { new BlueprintLanguage(1, string.Empty) };
            SqlTestHelper.Execute(master, $"CREATE DATABASE [{name}]");
            try
            {
                long parentID;
                long otherID;
                using (SqlDatabase database = new SqlDatabase(name, connection, languages))
                {
                    database.RegisterEntities(typeof(FirstValueChild));
                    FirstValueParent parent = FirstValueParent.Create();
                    FirstValueParent other = FirstValueParent.Create();
                    FirstValueParent.Insert(parent);
                    FirstValueParent.Insert(other);
                    parentID = parent.ID;
                    otherID = other.ID;
                    Assert(ReadValue(parentID) == null, "A new parent without children must have a null first value.");

                    FirstValueChild child = FirstValueChild.Create();
                    child.ParentID = parentID;
                    child.SortOrder = 10;
                    child.Value = "original";
                    FirstValueChild.Insert(child);
                    Assert(ReadValue(parentID) == "original", "Inserting through the entity API must store the first value.");

                    SqlTestHelper.Execute(connection, $"""
                        INSERT dbo.first_value_children(ID, parent_id, sort_order, child_value)
                        VALUES (1000,{parentID},0,N'first'),(1001,{parentID},0,N'second'),(1002,NULL,-1,N'unassigned');
                        """);
                    Assert(ReadValue(parentID) == "first", "A multi-row insert must break sort ties by ID and ignore unassigned children.");

                    SqlTestHelper.Execute(connection, "UPDATE dbo.first_value_children SET ID = 999 WHERE ID = 1001;");
                    Assert(ReadValue(parentID) == "second", "Changing an ID must refresh the tie-breaking order.");
                    SqlTestHelper.Execute(connection, "UPDATE dbo.first_value_children SET ID = 1001 WHERE ID = 999;");
                    Assert(ReadValue(parentID) == "first", "Restoring the ID must restore the tie-breaking order.");

                    SqlTestHelper.Execute(connection, "UPDATE dbo.first_value_children SET sort_order = -1 WHERE ID = 1001;");
                    Assert(ReadValue(parentID) == "second", "Reordering must select the newly first child.");

                    SqlTestHelper.Execute(connection, "UPDATE dbo.first_value_children SET child_value = N'SECOND' WHERE ID = 1001;");
                    Assert(ReadValue(parentID) == "SECOND", "Changing only the URL's case must update its stored value.");

                    SqlTestHelper.Execute(connection, $"UPDATE dbo.first_value_children SET parent_id = {otherID} WHERE ID IN (1000, 1001);");
                    Assert(ReadValue(parentID) == "original" && ReadValue(otherID) == "SECOND", "Moving children must refresh both parents.");

                    SqlTestHelper.Execute(connection, "BEGIN TRANSACTION; DELETE FROM dbo.first_value_children WHERE ID = 1001; ROLLBACK TRANSACTION;");
                    Assert(ReadValue(otherID) == "SECOND", "Rolling back a child delete must roll back the parent's stored value.");

                    FirstValueChild.Delete(row => row.ID == 1001);
                    Assert(ReadValue(otherID) == "first", "Deleting the first child must promote the next one.");
                    FirstValueChild.Delete(row => row.ID == 1000);
                    Assert(ReadValue(otherID) == null, "Deleting the last child must clear the stored value.");

                    SqlTestHelper.Execute(connection, $"""
                        DROP TRIGGER dbo.TR_FirstValueChildren;
                        ALTER TABLE dbo.first_value_parents DROP COLUMN first_value;
                        INSERT dbo.first_value_children(parent_id, sort_order, child_value) VALUES ({parentID},-5,N'backfilled');
                        """);
                }

                using (SqlDatabase database = new SqlDatabase(name, connection, languages))
                {
                    database.RegisterEntities(typeof(FirstValueChild));
                    Assert(ReadValue(parentID) == "backfilled" && ReadValue(otherID) == null, "Installing on an existing schema must populate the new column.");
                }
                Console.WriteLine($"First-value trigger tests passed: {getAssertionCount()} assertions.");
            }
            finally
            {
                SqlConnection.ClearAllPools();
                SqlTestHelper.Execute(master, $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]");
            }
        }

        /// <summary>Reads the value persisted on the specified parent.</summary>
        /// <param name="id">The parent ID.</param>
        /// <returns>The first value, or null when no child provides a value.</returns>
        private static string? ReadValue(long id)
        {
            return FirstValueParent.Where(parent => parent.ID == id).First().FirstValue;
        }
    }
}

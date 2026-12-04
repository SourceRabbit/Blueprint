// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Blueprint.Database.Sql.Triggers
{
    /// <summary>Installs prepared triggers for a registered model.</summary>
    internal static class SqlPreparedTriggers
    {
        internal sealed record Definition(string TriggerName, string SourceName, string Create);
        internal sealed record Plan(IReadOnlyList<Definition> Definitions, string? Backfill, bool RequiresNestedTriggers = false);

        /// <summary>Creates a missing trigger and populates the maintained values in one transaction.</summary>
        /// <param name="database">The SQL Server database containing the registered source and target mappings.</param>
        /// <param name="buildSql">Builds the qualified names and installation statements from the registered model.</param>
        /// <returns>The generated trigger statement.</returns>
        /// <exception cref="ArgumentNullException">The database is null.</exception>
        /// <exception cref="NotSupportedException">The database provider is not SQL Server.</exception>
        /// <exception cref="InvalidOperationException">Installation is requested inside another operation or TransactionScope.</exception>
        internal static string Install(BlueprintDatabase database, Func<BlueprintDatabaseContext, (string TriggerName, string SourceName, string Create, string Backfill)> buildSql)
        {
            return Install(database, BuildPlan);

            Plan BuildPlan(BlueprintDatabaseContext context)
            {
                (string triggerName, string sourceName, string create, string backfill) = buildSql(context);
                return new Plan([new Definition(triggerName, sourceName, create)], backfill);
            }
        }

        /// <summary>Installs the missing triggers for one rule and populates its stored values atomically.</summary>
        /// <param name="database">The SQL Server database containing the registered mappings.</param>
        /// <param name="buildPlan">Builds the trigger definitions and the single backfill statement.</param>
        /// <returns>The generated statement for the primary trigger.</returns>
        /// <exception cref="ArgumentNullException">The database is null.</exception>
        /// <exception cref="NotSupportedException">The database provider is not SQL Server.</exception>
        /// <exception cref="InvalidOperationException">Installation is requested inside another operation or TransactionScope.</exception>
        internal static string Install(BlueprintDatabase database, Func<BlueprintDatabaseContext, Plan> buildPlan)
        {
            ArgumentNullException.ThrowIfNull(database);
            if (database is not SqlDatabase)
            {
                throw new NotSupportedException("Prepared triggers require a SQL Server database.");
            }
            if (database.IsExecutingOperation || System.Transactions.Transaction.Current != null)
            {
                throw new InvalidOperationException("Install the trigger outside an existing database operation or TransactionScope.");
            }

            using (BlueprintDatabaseContext context = database.GetContext())
            {
                Plan plan = buildPlan(context);

                using (IDbContextTransaction transaction = context.Database.BeginTransaction())
                {
                    // Use the schema lock to serialize concurrent installations and schema changes.
                    context.Database.ExecuteSqlRaw("""
                        DECLARE @result int;
                        EXEC @result = sys.sp_getapplock @Resource = N'Blueprint.Schema', @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 30000;
                        IF @result < 0 THROW 51000, 'Could not acquire the Blueprint schema lock.', 1;
                        """);
                    if (plan.RequiresNestedTriggers)
                    {
                        context.Database.ExecuteSqlRaw("""
                            IF EXISTS (SELECT 1 FROM sys.configurations WHERE name = 'nested triggers' AND CONVERT(int, value_in_use) = 0)
                                THROW 51000, 'Chained prepared triggers require the SQL Server nested triggers option.', 1;
                            """);
                    }
                    bool installed = false;
                    HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (Definition definition in plan.Definitions)
                    {
                        if (!names.Add(definition.TriggerName))
                        {
                            throw new InvalidOperationException($"Duplicate prepared trigger name {definition.TriggerName}.");
                        }
                        installed |= CreateIfMissing(context, definition);
                    }
                    if (installed && plan.Backfill != null)
                    {
                        SqlSchemaInitializer.ExecuteCommand(context, plan.Backfill);
                    }
                    transaction.Commit();
                }

                database.InvalidateCache();
                return plan.Definitions[0].Create;
            }
        }

        /// <summary>Creates a trigger if its qualified name is available.</summary>
        /// <param name="context">The context holding the schema transaction.</param>
        /// <param name="definition">The prepared trigger's SQL and qualified names.</param>
        /// <returns>True when the trigger was created.</returns>
        private static bool CreateIfMissing(BlueprintDatabaseContext context, Definition definition)
        {
            int created = context.Database.SqlQuery<int>($"""
                DECLARE @triggerID int = OBJECT_ID({definition.TriggerName});
                IF @triggerID IS NULL
                BEGIN
                    EXEC sys.sp_executesql {definition.Create};
                    SELECT 1 AS [Value];
                END
                ELSE
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM sys.triggers WHERE object_id = @triggerID AND parent_id = OBJECT_ID({definition.SourceName})
                    )
                        THROW 51000, 'The prepared trigger name is already in use for a different object.', 1;
                    SELECT 0 AS [Value];
                END;
                """).AsEnumerable().Single();
            return created == 1;
        }
    }
}

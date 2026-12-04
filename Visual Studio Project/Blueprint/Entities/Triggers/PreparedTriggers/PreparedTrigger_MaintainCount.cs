// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database;
using Blueprint.Database.Sql.Triggers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using System.Linq.Expressions;

namespace Blueprint.Entities.Triggers.PreparedTriggers
{
    /// <summary>Maintains a stored counter on each target of a mapped foreign key.</summary>
    /// <typeparam name="TSource">The entity whose rows are counted.</typeparam>
    /// <typeparam name="TTarget">The entity that stores the counter.</typeparam>
    public sealed class PreparedTrigger_MaintainCount<TSource, TTarget> : BlueprintEntityTrigger
        where TSource : BlueprintEntity
        where TTarget : BlueprintEntity
    {
        private readonly string fCounter;
        private readonly Expression<Func<TSource, bool>>? fInclude;

        /// <summary>Defines a count trigger using the entity property names.</summary>
        /// <param name="name">The trigger name, unique within the source schema.</param>
        /// <param name="foreignKey">The source property name that references the target ID.</param>
        /// <param name="counter">The name of the mapped integer counter on the target.</param>
        /// <param name="include">An optional predicate that selects the rows to count.</param>
        /// <exception cref="ArgumentNullException">The name or a property name is null.</exception>
        /// <exception cref="ArgumentException">The trigger name is invalid or a property name is empty or consists only of white space.</exception>
        public PreparedTrigger_MaintainCount(string name, string foreignKey, string counter, Expression<Func<TSource, bool>>? include = null)
            : base(name, foreignKey,
                [EBlueprintEntityTriggerConditions.Insert, EBlueprintEntityTriggerConditions.Update, EBlueprintEntityTriggerConditions.Delete])
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(counter);
            fCounter = counter;
            fInclude = include;
        }

        /// <summary>Creates the trigger when missing and initializes its stored counts in the same transaction.</summary>
        /// <param name="database">The SQL Server database with both entities registered.</param>
        /// <remarks>Entity API writes to the source require a model configured to omit SQL Server's direct OUTPUT clause for that table.</remarks>
        /// <exception cref="ArgumentNullException">The database is null.</exception>
        /// <exception cref="NotSupportedException">The database is not SQL Server or the predicate is unsupported.</exception>
        /// <exception cref="InvalidOperationException">Installation is requested inside another operation or a required mapping is missing.</exception>
        public override void Install(BlueprintDatabase database)
        {
            setSqlStatement(SqlPreparedTriggers.Install(database, BuildSql));
        }

        /// <summary>Builds set-based count maintenance and backfill SQL from the registered model.</summary>
        /// <param name="context">The context containing the physical table and column mappings.</param>
        /// <returns>The qualified trigger and source names and the statements used during installation.</returns>
        private (string TriggerName, string SourceName, string Create, string Backfill) BuildSql(BlueprintDatabaseContext context)
        {
            ISqlGenerationHelper sql = context.GetService<ISqlGenerationHelper>();
            IEntityType source = context.Model.FindEntityType(BlueprintDatabase.ResolveType<TSource>(context))!;
            IEntityType target = context.Model.FindEntityType(BlueprintDatabase.ResolveType<TTarget>(context))!;
            StoreObjectIdentifier sourceTable = StoreObjectIdentifier.Table(source.GetTableName()!, source.GetSchema());
            StoreObjectIdentifier targetTable = StoreObjectIdentifier.Table(target.GetTableName()!, target.GetSchema());
            IProperty key = ResolveForeignKey(source, target);
            IProperty? counter = target.FindProperty(fCounter);
            if (counter?.ClrType != typeof(int))
            {
                throw new InvalidOperationException($"Trigger '{Name}' requires a stored integer counter '{typeof(TTarget).Name}.{fCounter}'.");
            }

            string sourceName = sql.DelimitIdentifier(sourceTable.Name, sourceTable.Schema);
            string targetName = sql.DelimitIdentifier(targetTable.Name, targetTable.Schema);
            string triggerName = sql.DelimitIdentifier(Name, sourceTable.Schema);
            string fk = sql.DelimitIdentifier(key.GetColumnName(sourceTable)!);
            string id = sql.DelimitIdentifier(target.FindPrimaryKey()!.Properties.Single().GetColumnName(targetTable)!);
            string count = sql.DelimitIdentifier(counter.GetColumnName(targetTable)!);
            string filter = $"r.{fk} IS NOT NULL";
            if (fInclude != null)
            {
                filter += " AND " + CountPredicate.Translate(fInclude.Body, fInclude.Parameters[0], GetFilterColumn);
            }

            string create = $"""
                CREATE TRIGGER {triggerName} ON {sourceName} AFTER INSERT, UPDATE, DELETE
                AS
                BEGIN
                    IF ROWCOUNT_BIG() = 0 RETURN;
                    SET NOCOUNT ON;
                    WITH changes AS (
                        SELECT r.{fk} AS targetID, CAST(1 AS bigint) AS delta FROM inserted AS r WHERE {filter}
                        UNION ALL
                        SELECT r.{fk}, CAST(-1 AS bigint) FROM deleted AS r WHERE {filter}
                    ), totals AS (
                        SELECT targetID, SUM(delta) AS delta FROM changes GROUP BY targetID HAVING SUM(delta) <> 0
                    )
                    UPDATE t SET {count} = t.{count} + d.delta
                    FROM {targetName} AS t JOIN totals AS d ON d.targetID = t.{id};
                END
                """;
            string backfill = $"""
                UPDATE t SET {count} = COALESCE(c.total, 0)
                FROM {targetName} AS t LEFT JOIN (
                    SELECT r.{fk} AS targetID, COUNT_BIG(*) AS total FROM {sourceName} AS r WHERE {filter} GROUP BY r.{fk}
                ) AS c ON c.targetID = t.{id}
                WHERE t.{count} <> COALESCE(c.total, 0);
                """;
            return (triggerName, sourceName, create.ReplaceLineEndings("\n"), backfill);

            // The filter uses the same source alias for inserted, deleted, and backfill rows.
            string GetFilterColumn(string propertyName)
            {
                string? column = source.FindProperty(propertyName)?.GetColumnName(sourceTable);
                if (column == null)
                {
                    throw new InvalidOperationException($"Trigger '{Name}' requires a stored column for '{propertyName}'.");
                }
                return "r." + sql.DelimitIdentifier(column);
            }
        }

        /// <summary>Finds the single mapped source property that references the count target.</summary>
        /// <param name="source">The source entity mapping.</param>
        /// <param name="target">The count target mapping.</param>
        /// <returns>The mapped foreign key property.</returns>
        /// <exception cref="InvalidOperationException">The source property does not map to the target as a single foreign key.</exception>
        private IProperty ResolveForeignKey(IEntityType source, IEntityType target)
        {
            IProperty? key = source.FindProperty(PropertyName);
            if (key != null)
            {
                foreach (IForeignKey foreignKey in source.FindForeignKeys([key]))
                {
                    if (foreignKey.PrincipalEntityType == target)
                    {
                        return key;
                    }
                }
            }
            throw new InvalidOperationException($"Trigger '{Name}' requires a mapped foreign key from '{typeof(TSource).Name}.{PropertyName}' to '{typeof(TTarget).Name}'.");
        }
    }
}

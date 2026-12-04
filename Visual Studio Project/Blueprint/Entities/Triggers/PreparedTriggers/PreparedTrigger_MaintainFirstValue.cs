// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database;
using Blueprint.Database.Sql.Triggers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Blueprint.Entities.Triggers.PreparedTriggers
{
    /// <summary>Maintains a parent value selected from its first related row.</summary>
    /// <typeparam name="TSource">The child entity whose rows are ordered.</typeparam>
    /// <typeparam name="TTarget">The parent entity that stores the selected value.</typeparam>
    public sealed class PreparedTrigger_MaintainFirstValue<TSource, TTarget> : BlueprintEntityTrigger
        where TSource : BlueprintEntity
        where TTarget : BlueprintEntity
    {
        private readonly string fOrderBy;
        private readonly string fValue;
        private readonly string fTarget;

        /// <summary>Defines a trigger that maintains the value from the first child of each parent.</summary>
        /// <param name="name">The trigger name, unique within the source schema.</param>
        /// <param name="foreignKey">The source property name that references the parent ID.</param>
        /// <param name="orderBy">The name of the source integer property used to sort rows ascending.</param>
        /// <param name="value">The name of the mapped source property to copy.</param>
        /// <param name="target">The name of the nullable mapped property that stores the selected value.</param>
        /// <exception cref="ArgumentNullException">The name or a property name is null.</exception>
        /// <exception cref="ArgumentException">The trigger name is invalid or a property name is empty or consists only of white space.</exception>
        public PreparedTrigger_MaintainFirstValue(string name, string foreignKey, string orderBy, string value, string target)
            : base(name, foreignKey, [EBlueprintEntityTriggerConditions.Insert, EBlueprintEntityTriggerConditions.Update, EBlueprintEntityTriggerConditions.Delete])
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(orderBy);
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            ArgumentException.ThrowIfNullOrWhiteSpace(target);
            fOrderBy = orderBy;
            fValue = value;
            fTarget = target;
        }

        /// <summary>Installs the missing trigger and populates the existing parent values.</summary>
        /// <param name="database">The SQL Server database with both entities registered.</param>
        /// <remarks>Entity API writes to the source require a model configured to omit SQL Server's direct OUTPUT clause for that table.</remarks>
        /// <exception cref="ArgumentNullException">The database is null.</exception>
        /// <exception cref="NotSupportedException">The database is not SQL Server.</exception>
        /// <exception cref="InvalidOperationException">Installation is requested inside another operation or a required mapping is missing or incompatible.</exception>
        public override void Install(BlueprintDatabase database)
        {
            setSqlStatement(SqlPreparedTriggers.Install(database, BuildSql));
        }

        /// <summary>Uses the mapped columns to build trigger maintenance and initialization SQL.</summary>
        /// <param name="context">The context with the finalized entity model.</param>
        /// <returns>The qualified trigger and source names and the statements used during installation.</returns>
        /// <exception cref="InvalidOperationException">The declared foreign key or stored columns are incompatible.</exception>
        private (string TriggerName, string SourceName, string Create, string Backfill) BuildSql(BlueprintDatabaseContext context)
        {
            ISqlGenerationHelper sql = context.GetService<ISqlGenerationHelper>();
            IEntityType source = context.Model.FindEntityType(BlueprintDatabase.ResolveType<TSource>(context))!;
            IEntityType target = context.Model.FindEntityType(BlueprintDatabase.ResolveType<TTarget>(context))!;
            StoreObjectIdentifier sourceTable = StoreObjectIdentifier.Table(source.GetTableName()!, source.GetSchema());
            StoreObjectIdentifier targetTable = StoreObjectIdentifier.Table(target.GetTableName()!, target.GetSchema());

            IProperty foreignKey = ResolveForeignKey(source, target);
            IProperty? order = source.FindProperty(fOrderBy);
            IProperty? value = source.FindProperty(fValue);
            IProperty? destination = target.FindProperty(fTarget);
            if (order?.ClrType != typeof(int) || value == null || destination == null || !destination.IsNullable
                || (Nullable.GetUnderlyingType(value.ClrType) ?? value.ClrType) != (Nullable.GetUnderlyingType(destination.ClrType) ?? destination.ClrType))
            {
                throw new InvalidOperationException($"Trigger '{Name}' requires a mapped integer sort column and compatible mapped value and nullable target columns.");
            }
            if (order.ValueGenerated == ValueGenerated.OnAddOrUpdate || value.ValueGenerated == ValueGenerated.OnAddOrUpdate
                || destination.IsForeignKey() || destination.GetComputedColumnSql() != null)
            {
                throw new InvalidOperationException($"Trigger '{Name}' requires source columns that are not generated on update and a writable, non-key destination column.");
            }

            string sourceName = sql.DelimitIdentifier(sourceTable.Name, sourceTable.Schema);
            string targetName = sql.DelimitIdentifier(targetTable.Name, targetTable.Schema);
            string triggerName = sql.DelimitIdentifier(Name, sourceTable.Schema);
            string foreignKeyColumn = sql.DelimitIdentifier(foreignKey.GetColumnName(sourceTable)!);
            string sourceID = sql.DelimitIdentifier(source.FindPrimaryKey()!.Properties.Single().GetColumnName(sourceTable)!);
            string targetID = sql.DelimitIdentifier(target.FindPrimaryKey()!.Properties.Single().GetColumnName(targetTable)!);
            string orderColumn = sql.DelimitIdentifier(order.GetColumnName(sourceTable)!);
            string valueColumn = sql.DelimitIdentifier(value.GetColumnName(sourceTable)!);
            string destinationColumn = sql.DelimitIdentifier(destination.GetColumnName(targetTable)!);

            string firstValue = $"""
                OUTER APPLY (
                    SELECT TOP (1) r.{valueColumn} AS firstValue
                    FROM {sourceName} AS r
                    WHERE r.{foreignKeyColumn} = t.{targetID}
                    ORDER BY r.{orderColumn}, r.{sourceID}
                ) AS firstRow
                """;
            string create = $"""
                CREATE TRIGGER {triggerName} ON {sourceName} AFTER INSERT, UPDATE, DELETE
                AS
                BEGIN
                    IF ROWCOUNT_BIG() = 0 RETURN;
                    SET NOCOUNT ON;
                    IF EXISTS (SELECT 1 FROM inserted) AND EXISTS (SELECT 1 FROM deleted)
                        AND NOT (UPDATE({foreignKeyColumn}) OR UPDATE({orderColumn}) OR UPDATE({valueColumn}) OR UPDATE({sourceID})) RETURN;

                    ;WITH affected AS (
                        SELECT {foreignKeyColumn} AS targetID FROM inserted WHERE {foreignKeyColumn} IS NOT NULL
                        UNION
                        SELECT {foreignKeyColumn} FROM deleted WHERE {foreignKeyColumn} IS NOT NULL
                    )
                    UPDATE t SET {destinationColumn} = firstRow.firstValue
                    FROM {targetName} AS t JOIN affected AS a ON a.targetID = t.{targetID}
                    {firstValue};
                END
                """;
            string backfill = $"""
                UPDATE t SET {destinationColumn} = firstRow.firstValue
                FROM {targetName} AS t
                {firstValue}
                WHERE firstRow.firstValue IS NOT NULL OR t.{destinationColumn} IS NOT NULL;
                """;
            return (triggerName, sourceName, create.ReplaceLineEndings("\n"), backfill);
        }

        /// <summary>Finds the mapped source property referencing the primary key of a distinct parent entity.</summary>
        /// <param name="source">The child entity mapping.</param>
        /// <param name="target">The parent entity mapping.</param>
        /// <returns>The mapped foreign key property.</returns>
        /// <exception cref="InvalidOperationException">The property does not map to the target primary key as a single foreign key.</exception>
        private IProperty ResolveForeignKey(IEntityType source, IEntityType target)
        {
            IProperty? key = source.FindProperty(PropertyName);
            if (key != null && source != target)
            {
                foreach (IForeignKey foreignKey in source.FindForeignKeys([key]))
                {
                    if (foreignKey.PrincipalEntityType == target && foreignKey.PrincipalKey.IsPrimaryKey())
                    {
                        return key;
                    }
                }
            }
            throw new InvalidOperationException($"Trigger '{Name}' requires a mapped foreign key from '{typeof(TSource).Name}.{PropertyName}' to the ID of a distinct parent '{typeof(TTarget).Name}'.");
        }
    }
}

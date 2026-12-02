// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Entities.Triggers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Blueprint.Database.Sql.Triggers
{
    /// <summary>Builds a trigger that copies the first related value to each affected parent.</summary>
    internal static class SqlFirstValueTriggers
    {
        internal const string OWNER = "Blueprint.MaintainFirstValue";

        /// <summary>Uses the mapped columns to build trigger maintenance and initialization SQL.</summary>
        /// <param name="context">The context with the finalized entity model.</param>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="rule">The declaration of the parent relationship and value.</param>
        /// <returns>The owned trigger and its initial population statement.</returns>
        /// <exception cref="InvalidOperationException">The declared foreign key or stored columns are incompatible.</exception>
        internal static SqlEntityTriggers.Definition Build(BlueprintDatabaseContext context, ISqlGenerationHelper sql, FirstValueTrigger rule)
        {
            IEntityType source = context.Model.FindEntityType(context.EntityTypes.Types[rule.Source])!;
            IEntityType target = context.Model.FindEntityType(context.EntityTypes.Types[rule.Target])!;
            StoreObjectIdentifier sourceTable = StoreObjectIdentifier.Table(source.GetTableName()!, source.GetSchema());
            StoreObjectIdentifier targetTable = StoreObjectIdentifier.Table(target.GetTableName()!, target.GetSchema());

            IProperty? foreignKey = source.FindProperty(rule.ForeignKey);
            if (foreignKey == null || !source.GetForeignKeys().Any(key => key.PrincipalEntityType == target && key.PrincipalKey.IsPrimaryKey() && key.Properties.Count == 1 && key.Properties[0] == foreignKey))
            {
                throw new InvalidOperationException($"Trigger '{rule.Name}' requires a mapped foreign key from '{rule.Source.Name}.{rule.ForeignKey}' to '{rule.Target.Name}'.");
            }

            IProperty order = source.FindProperty(rule.OrderBy)!;
            IProperty value = source.FindProperty(rule.Value)!;
            IProperty destination = target.FindProperty(rule.TargetProperty)!;
            if (order.ValueGenerated == ValueGenerated.OnAddOrUpdate || value.ValueGenerated == ValueGenerated.OnAddOrUpdate
                || destination.IsForeignKey() || destination.GetComputedColumnSql() != null)
            {
                throw new InvalidOperationException($"Trigger '{rule.Name}' requires source columns that are not generated on update and a writable, non-key destination column.");
            }

            string sourceName = sql.DelimitIdentifier(sourceTable.Name, sourceTable.Schema);
            string targetName = sql.DelimitIdentifier(targetTable.Name, targetTable.Schema);
            string triggerName = sql.DelimitIdentifier(rule.Name, sourceTable.Schema);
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
            return new SqlEntityTriggers.Definition(sourceTable.Schema!, sourceTable.Name, rule.Name, create.ReplaceLineEndings("\n"), backfill, OWNER, null);
        }
    }
}

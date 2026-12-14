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
    /// <summary>
    /// Keeps a parent's selected foreign key while a matching assignment exists and chooses a replacement when needed.
    /// </summary>
    /// <typeparam name="TSource">The assignment entity.</typeparam>
    /// <typeparam name="TTarget">The parent that stores the selected foreign key.</typeparam>
    public sealed class PreparedTrigger_MaintainDefaultForeignKey<TSource, TTarget> : BlueprintEntityTrigger
        where TSource : BlueprintEntity
        where TTarget : BlueprintEntity
    {
        private readonly string fValue;
        private readonly string fTarget;
        private readonly string fOrderBy;
        private readonly string? fChangeFlag;

        /// <summary>
        /// Defines how to select a default from the assignments of each parent.
        /// </summary>
        /// <param name="name">The trigger name, unique within the source schema.</param>
        /// <param name="foreignKey">The source property referencing the parent ID.</param>
        /// <param name="value">The required source foreign key identifying an available choice.</param>
        /// <param name="target">The writable nullable parent foreign key referencing the same principal.</param>
        /// <param name="orderBy">The ascending integer sort property for replacements. Ties use the assignment ID.</param>
        /// <param name="changeFlag">An optional Boolean parent property to set when the rule changes the default.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        /// <exception cref="ArgumentException">The name is invalid or a supplied property name is blank.</exception>
        public PreparedTrigger_MaintainDefaultForeignKey(string name, string foreignKey, string value, string target,
            string orderBy = nameof(BlueprintEntity.ID), string? changeFlag = null)
            : base(name, foreignKey, [EBlueprintEntityTriggerConditions.Insert, EBlueprintEntityTriggerConditions.Update, EBlueprintEntityTriggerConditions.Delete])
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            ArgumentException.ThrowIfNullOrWhiteSpace(target);
            ArgumentException.ThrowIfNullOrWhiteSpace(orderBy);
            if (changeFlag != null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(changeFlag);
            }

            fValue = value;
            fTarget = target;
            fOrderBy = orderBy;
            fChangeFlag = changeFlag;
        }

        /// <summary>
        /// Installs the missing trigger and repairs existing defaults in the same transaction.
        /// </summary>
        /// <param name="database">The SQL Server database with the participating entities registered.</param>
        /// <exception cref="ArgumentNullException">The database is null.</exception>
        /// <exception cref="NotSupportedException">The provider is not SQL Server.</exception>
        /// <exception cref="InvalidOperationException">The mappings are incompatible or installation is attempted inside another operation.</exception>
        public override void Install(BlueprintDatabase database)
        {
            setSqlStatement(SqlPreparedTriggers.Install(database, BuildSql));
        }

        /// <summary>
        /// Builds one selection rule for the initial repair and subsequent changes to the assignments.
        /// </summary>
        /// <param name="context">The context with the registered entity mappings.</param>
        /// <returns>The qualified trigger and source names, creation statement and initial update.</returns>
        /// <exception cref="InvalidOperationException">The relationships, sort property or writable columns are incompatible.</exception>
        private (string TriggerName, string SourceName, string Create, string Backfill) BuildSql(BlueprintDatabaseContext context)
        {
            ISqlGenerationHelper sql = context.GetService<ISqlGenerationHelper>();
            IEntityType source = context.Model.FindEntityType(BlueprintDatabase.ResolveType<TSource>(context))!;
            IEntityType target = context.Model.FindEntityType(BlueprintDatabase.ResolveType<TTarget>(context))!;
            IForeignKey parent = ResolveForeignKey(source, PropertyName);
            IForeignKey choice = ResolveForeignKey(source, fValue);
            IForeignKey selection = ResolveForeignKey(target, fTarget);
            IProperty destination = selection.Properties[0];
            if (source == target || parent.PrincipalEntityType != target || parent == choice
                || choice.PrincipalKey != selection.PrincipalKey || choice.Properties[0].IsNullable
                || !destination.IsNullable || destination.ValueGenerated != ValueGenerated.Never)
            {
                throw new InvalidOperationException($"Trigger '{Name}' requires an assignment referencing the parent and a required choice matching the parent's writable nullable foreign key.");
            }
            IProperty? order = source.FindProperty(fOrderBy);
            if (order == null || (order.ClrType != typeof(int) && order.ClrType != typeof(long)))
            {
                throw new InvalidOperationException($"Trigger '{Name}' requires a mapped Int32 or Int64 sort property '{fOrderBy}'.");
            }

            StoreObjectIdentifier sourceTable = StoreObjectIdentifier.Table(source.GetTableName()!, source.GetSchema());
            StoreObjectIdentifier targetTable = StoreObjectIdentifier.Table(target.GetTableName()!, target.GetSchema());
            string sourceName = sql.DelimitIdentifier(sourceTable.Name, sourceTable.Schema);
            string targetName = sql.DelimitIdentifier(targetTable.Name, targetTable.Schema);
            string triggerName = sql.DelimitIdentifier(Name, sourceTable.Schema);
            string owner = sql.DelimitIdentifier(parent.Properties[0].GetColumnName(sourceTable)!);
            string value = sql.DelimitIdentifier(choice.Properties[0].GetColumnName(sourceTable)!);
            string selected = sql.DelimitIdentifier(destination.GetColumnName(targetTable)!);
            string sourceID = sql.DelimitIdentifier(source.FindPrimaryKey()!.Properties.Single().GetColumnName(sourceTable)!);
            string targetID = sql.DelimitIdentifier(parent.PrincipalKey.Properties[0].GetColumnName(targetTable)!);
            string sort = sql.DelimitIdentifier(order.GetColumnName(sourceTable)!);
            string ordering = sort == sourceID ? $"r.{sourceID}" : $"r.{sort}, r.{sourceID}";
            string flagAssignment = string.Empty;
            if (fChangeFlag != null)
            {
                IProperty? flag = target.FindProperty(fChangeFlag);
                if (flag == null || flag.ClrType != typeof(bool) || flag.ValueGenerated == ValueGenerated.OnAddOrUpdate || flag.GetComputedColumnSql() != null)
                {
                    throw new InvalidOperationException($"Trigger '{Name}' requires a writable Boolean change flag '{fChangeFlag}'.");
                }
                flagAssignment = $", {sql.DelimitIdentifier(flag.GetColumnName(targetTable)!)} = 1";
            }

            // Preserve a manual choice even when a lower sort key becomes available.
            string repair = $"""
                OUTER APPLY (
                    SELECT TOP (1) r.{value} AS choiceID
                    FROM {sourceName} AS r
                    WHERE r.{owner} = t.{targetID}
                    ORDER BY {ordering}
                ) AS fallback
                WHERE (t.{selected} IS NOT NULL OR fallback.choiceID IS NOT NULL)
                    AND NOT EXISTS (
                        SELECT 1 FROM {sourceName} AS valid
                        WHERE valid.{owner} = t.{targetID} AND valid.{value} = t.{selected}
                    )
                """;
            string update = $"UPDATE t SET {selected} = fallback.choiceID{flagAssignment} FROM {targetName} AS t";
            string create = $"""
                CREATE TRIGGER {triggerName} ON {sourceName} AFTER INSERT, UPDATE, DELETE
                AS
                BEGIN
                    IF ROWCOUNT_BIG() = 0 RETURN;
                    SET NOCOUNT ON;
                    WITH affected AS (
                        SELECT {owner} AS parentID FROM inserted WHERE {owner} IS NOT NULL
                        UNION
                        SELECT {owner} FROM deleted WHERE {owner} IS NOT NULL
                    )
                    {update} JOIN affected AS a ON a.parentID = t.{targetID}
                    {repair};
                END
                """;
            return (triggerName, sourceName, create.ReplaceLineEndings("\n"), $"{update}\n{repair};");
        }

        /// <summary>
        /// Resolves an unambiguous single-column reference to a Blueprint entity ID.
        /// </summary>
        /// <param name="entity">The dependent entity mapping.</param>
        /// <param name="propertyName">The scalar reference property.</param>
        /// <returns>The mapped foreign key.</returns>
        /// <exception cref="InvalidOperationException">The property does not identify a single reference to a primary key.</exception>
        private IForeignKey ResolveForeignKey(IEntityType entity, string propertyName)
        {
            IProperty? property = entity.FindProperty(propertyName);
            if (property != null)
            {
                IForeignKey? reference = entity.FindForeignKeys([property]).SingleOrDefault();
                if (reference != null && reference.PrincipalKey.IsPrimaryKey())
                {
                    return reference;
                }
            }
            throw new InvalidOperationException($"Trigger '{Name}' requires a single foreign key to an entity ID at '{entity.Name}.{propertyName}'.");
        }
    }
}

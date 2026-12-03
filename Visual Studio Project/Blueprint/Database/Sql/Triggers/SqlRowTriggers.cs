// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Entities.Triggers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using System.Globalization;

namespace Blueprint.Database.Sql.Triggers
{
    /// <summary>Builds separate insert, update, and delete triggers from row event declarations.</summary>
    internal static class SqlRowTriggers
    {
        internal const string OWNER = "Blueprint.RowTrigger";

        /// <summary>Maps the source and assembles the steps for one SQL event.</summary>
        /// <param name="context">The context with the finalized entity model.</param>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="rule">The registered row event and its steps.</param>
        /// <returns>The owned trigger definition.</returns>
        internal static SqlEntityTriggers.Definition Build(BlueprintDatabaseContext context, ISqlGenerationHelper sql, RowTriggerRule rule)
        {
            IEntityType source = context.Model.FindEntityType(context.EntityTypes.Types[rule.Source])!;
            StoreObjectIdentifier table = StoreObjectIdentifier.Table(source.GetTableName()!, source.GetSchema());
            IProperty? value = source.FindProperty(rule.Property);
            if (value == null || value.ValueGenerated == ValueGenerated.OnAddOrUpdate || value.GetColumnName(table) == null)
            {
                throw new InvalidOperationException($"Trigger '{rule.Name}' requires a mapped source value that is not generated on update.");
            }

            string sourceName = sql.DelimitIdentifier(table.Name, table.Schema);
            string triggerName = sql.DelimitIdentifier(rule.Name, table.Schema);
            string eventName = rule.Event.ToString().ToUpperInvariant();
            string steps = string.Join("\n\n", rule.Steps.Select(step => BuildMinimum(context, sql, rule, step, source, table, value, sourceName)));
            string create = $"""
                CREATE TRIGGER {triggerName} ON {sourceName} AFTER {eventName}
                AS
                BEGIN
                    IF ROWCOUNT_BIG() = 0 RETURN;
                    SET NOCOUNT ON;
                    DECLARE @historyDate date = CONVERT(date, SYSUTCDATETIME());
                    DECLARE @availableDays int = DATEDIFF(day, DATEFROMPARTS(1, 1, 1), @historyDate);

                {steps}
                END
                """;
            return new SqlEntityTriggers.Definition(table.Schema!, table.Name, rule.Name, create.ReplaceLineEndings("\n"), null, OWNER, null);
        }

        /// <summary>Maps a parent minimum and emits the calculation for the affected parent IDs.</summary>
        /// <param name="context">The context with the finalized entity model.</param>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="rule">The triggering source event.</param>
        /// <param name="step">The relationship, date window, and parent target.</param>
        /// <param name="source">The mapped history entity.</param>
        /// <param name="sourceTable">The table of the mapped history entity.</param>
        /// <param name="value">The selected history value.</param>
        /// <param name="sourceName">The quoted source table name.</param>
        /// <returns>The SQL statement for the minimum step.</returns>
        private static string BuildMinimum(BlueprintDatabaseContext context, ISqlGenerationHelper sql, RowTriggerRule rule, ParentMinimumStep step,
            IEntityType source, StoreObjectIdentifier sourceTable, IProperty value, string sourceName)
        {
            IEntityType parent = context.Model.FindEntityType(context.EntityTypes.Types[step.Parent])!;
            StoreObjectIdentifier parentTable = StoreObjectIdentifier.Table(parent.GetTableName()!, parent.GetSchema());
            IProperty? foreignKey = source.FindProperty(step.ForeignKey);
            if (foreignKey == null || !source.GetForeignKeys().Any(key => key.PrincipalEntityType == parent && key.PrincipalKey.IsPrimaryKey()
                && key.Properties.Count == 1 && key.Properties[0] == foreignKey))
            {
                throw new InvalidOperationException($"Trigger '{rule.Name}' requires a mapped foreign key to '{step.Parent.Name}.ID'.");
            }

            IProperty? date = source.FindProperty(step.HistoryDate);
            IProperty destination = parent.FindProperty(step.Target)!;
            if (date == null || date.IsNullable || date.ValueGenerated == ValueGenerated.OnAddOrUpdate
                || !string.Equals(date.GetColumnType(), "date", StringComparison.OrdinalIgnoreCase) || destination.IsKey() || destination.IsForeignKey()
                || destination.GetComputedColumnSql() != null || !string.Equals(destination.GetColumnType(), value.GetColumnType(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Trigger '{rule.Name}' requires a stored UTC date and a writable parent minimum with the same SQL type as the history value.");
            }

            string parentName = sql.DelimitIdentifier(parentTable.Name, parentTable.Schema);
            string parentID = sql.DelimitIdentifier(parent.FindPrimaryKey()!.Properties.Single().GetColumnName(parentTable)!);
            string sourceID = sql.DelimitIdentifier(source.FindPrimaryKey()!.Properties.Single().GetColumnName(sourceTable)!);
            string foreignKeyColumn = sql.DelimitIdentifier(foreignKey.GetColumnName(sourceTable)!);
            string dateColumn = sql.DelimitIdentifier(date.GetColumnName(sourceTable)!);
            string valueColumn = sql.DelimitIdentifier(value.GetColumnName(sourceTable)!);
            string destinationColumn = sql.DelimitIdentifier(destination.GetColumnName(parentTable)!);
            string daysBack = (step.Days - 1).ToString(CultureInfo.InvariantCulture);
            string firstHistoryDate = $"DATEADD(day, -CASE WHEN {daysBack} < @availableDays THEN {daysBack} ELSE @availableDays END, @historyDate)";
            string endComparison = step.IncludeToday ? "<=" : "<";
            string affected = BuildAffectedParents(rule.Event, sourceID, foreignKeyColumn, dateColumn, valueColumn);

            return $"""
                    ;WITH affected AS (
                        {affected}
                    )
                    UPDATE parent SET {destinationColumn} = calculated.MinimumValue
                    FROM {parentName} AS parent
                    JOIN affected ON affected.ParentID = parent.{parentID}
                    CROSS APPLY (
                        SELECT MIN(history.{valueColumn}) AS MinimumValue
                        FROM {sourceName} AS history
                        WHERE history.{foreignKeyColumn} = parent.{parentID}
                            AND history.{dateColumn} >= {firstHistoryDate} AND history.{dateColumn} {endComparison} @historyDate
                    ) AS calculated
                    WHERE EXISTS (SELECT calculated.MinimumValue EXCEPT SELECT parent.{destinationColumn});
                """;
        }

        /// <summary>Selects affected parent IDs from the correct SQL Server row images.</summary>
        /// <param name="triggerEvent">The single event for this trigger.</param>
        /// <param name="sourceID">The quoted history primary key.</param>
        /// <param name="foreignKey">The quoted parent foreign key.</param>
        /// <param name="date">The quoted history date.</param>
        /// <param name="value">The quoted history value.</param>
        /// <returns>The SQL query selecting distinct parent IDs.</returns>
        private static string BuildAffectedParents(ERowTriggerEvent triggerEvent, string sourceID, string foreignKey, string date, string value)
        {
            return triggerEvent switch
            {
                ERowTriggerEvent.Insert => $"SELECT DISTINCT {foreignKey} AS ParentID FROM inserted",
                ERowTriggerEvent.Delete => $"SELECT DISTINCT {foreignKey} AS ParentID FROM deleted",
                ERowTriggerEvent.Update => $"""
                    SELECT DISTINCT affected.ParentID
                    FROM inserted AS newRow
                    FULL JOIN deleted AS previousRow ON previousRow.{sourceID} = newRow.{sourceID}
                    CROSS APPLY (VALUES (newRow.{foreignKey}), (previousRow.{foreignKey})) AS affected(ParentID)
                    WHERE affected.ParentID IS NOT NULL AND (newRow.{sourceID} IS NULL OR previousRow.{sourceID} IS NULL
                        OR EXISTS (SELECT newRow.{value}, newRow.{date}, newRow.{foreignKey} EXCEPT SELECT previousRow.{value}, previousRow.{date}, previousRow.{foreignKey}))
                    """,
                _ => throw new ArgumentOutOfRangeException(nameof(triggerEvent))
            };
        }
    }
}

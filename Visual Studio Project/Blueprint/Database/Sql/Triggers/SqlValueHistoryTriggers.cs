// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Entities.Triggers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using System.Globalization;

namespace Blueprint.Database.Sql.Triggers
{
    /// <summary>Builds standalone daily history triggers and ordered update sequences.</summary>
    internal static class SqlValueHistoryTriggers
    {
        internal const string OWNER = "Blueprint.MaintainValueHistory";
        internal const string SEQUENCE_OWNER = "Blueprint.TriggerSequence";

        private sealed record SourceColumns(IEntityType Entity, StoreObjectIdentifier Table, IProperty Value, string Name, string ID,
            string Column, string StoreType, string ChangedRows);

        private sealed record HistoryColumns(SourceColumns Source, string Name, string ForeignKey, string Date, string Value);

        /// <summary>Builds a standalone daily history trigger.</summary>
        /// <param name="context">The context with the finalized entity model.</param>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="rule">The declaration of the watched value and history columns.</param>
        /// <returns>The owned trigger definition.</returns>
        /// <exception cref="InvalidOperationException">A relationship, column or unique index is incompatible.</exception>
        internal static SqlEntityTriggers.Definition Build(BlueprintDatabaseContext context, ISqlGenerationHelper sql, ValueHistoryTrigger rule)
        {
            return Build(context, sql, rule.Name, rule.Source, rule.SourceValue, EntityTriggerDeclarations.ExpandValueHistory(rule).ToArray(), OWNER);
        }

        /// <summary>Builds the sequence as a single SQL trigger.</summary>
        /// <param name="context">The context with the finalized entity model.</param>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="rule">The sequence declaration with its ordered steps.</param>
        /// <returns>The owned trigger definition.</returns>
        /// <exception cref="InvalidOperationException">A sequence step has an incompatible mapping.</exception>
        internal static SqlEntityTriggers.Definition Build(BlueprintDatabaseContext context, ISqlGenerationHelper sql, TriggerSequenceRule rule)
        {
            return Build(context, sql, rule.Name, rule.Source, rule.SourceValue, rule.Steps, SEQUENCE_OWNER);
        }

        /// <summary>Assembles the step SQL behind one update trigger on the source table.</summary>
        /// <param name="context">The context with the finalized entity model.</param>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="name">The declared trigger name.</param>
        /// <param name="sourceType">The entity whose changes run the sequence.</param>
        /// <param name="sourceValue">The watched source property.</param>
        /// <param name="steps">The nonempty sequence of operations to emit in order.</param>
        /// <param name="owner">The extended property used to track the trigger.</param>
        /// <returns>The trigger definition.</returns>
        private static SqlEntityTriggers.Definition Build(BlueprintDatabaseContext context, ISqlGenerationHelper sql, string name, Type sourceType,
            string sourceValue, IReadOnlyList<TriggerSequenceStep> steps, string owner)
        {
            IModel model = context.GetService<IDesignTimeModel>().Model;
            SourceColumns source = MapSource(sql, model.FindEntityType(context.EntityTypes.Types[sourceType])!, sourceValue, name);
            Dictionary<ValueHistoryTrigger, HistoryColumns> mappings = steps.OfType<ValueHistorySequenceStep>().Select(step => step.History).Distinct()
                .ToDictionary(history => history, history => MapHistory(sql, source, model.FindEntityType(context.EntityTypes.Types[history.History])!, history));
            string triggerName = sql.DelimitIdentifier(name, source.Table.Schema);
            string historyDates = mappings.Count > 0
                ? "\n    DECLARE @historyDate date = CONVERT(date, SYSUTCDATETIME());\n    DECLARE @previousDate date = DATEADD(day, -1, @historyDate);"
                : string.Empty;
            string availableDays = steps.Any(step => step is MaintainHistoryMinimumStep)
                ? "\n    DECLARE @availableDays int = DATEDIFF(day, DATEFROMPARTS(1, 1, 1), @historyDate);"
                : string.Empty;
            string operations = string.Join("\n\n", steps.Select(step => step switch
            {
                WriteValueHistoryStep history => BuildHistoryWrite(mappings[history.History]),
                MaintainHistoryMinimumStep minimum => BuildMinimumUpdate(sql, mappings[minimum.History], minimum.Minimum, name),
                UpdateFieldStep field => BuildFieldUpdate(sql, source, field, name),
                _ => throw new InvalidOperationException($"Unsupported step in trigger '{name}'.")
            }));
            string create = $"""
                CREATE TRIGGER {triggerName} ON {source.Name} AFTER UPDATE
                AS
                BEGIN
                    IF ROWCOUNT_BIG() = 0 RETURN;
                    SET NOCOUNT ON;
                    IF NOT UPDATE({source.Column}) RETURN;{historyDates}{availableDays}

                {operations}
                END
                """;
            return new SqlEntityTriggers.Definition(source.Table.Schema!, source.Table.Name, name, create.ReplaceLineEndings("\n"), null, owner, null);
        }

        /// <summary>Maps the source table and the rows whose watched value actually changed.</summary>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="source">The source entity mapping.</param>
        /// <param name="property">The watched source property.</param>
        /// <param name="name">The trigger name used in validation errors.</param>
        /// <returns>The source columns and the query for actual changes.</returns>
        /// <exception cref="InvalidOperationException">The watched property is not a comparable stored value.</exception>
        private static SourceColumns MapSource(ISqlGenerationHelper sql, IEntityType source, string property, string name)
        {
            StoreObjectIdentifier sourceTable = StoreObjectIdentifier.Table(source.GetTableName()!, source.GetSchema());
            IProperty? sourceValue = source.FindProperty(property);
            string? storeType = sourceValue?.GetColumnType();
            if (sourceValue == null || sourceValue.IsKey() || sourceValue.ValueGenerated == ValueGenerated.OnAddOrUpdate || storeType == null)
            {
                throw new InvalidOperationException($"Trigger '{name}' requires a mapped, stored source value.");
            }

            string baseType = storeType.Split('(', 2)[0].Trim().ToLowerInvariant();
            if (baseType is "text" or "ntext" or "image" or "xml" or "geography" or "geometry" or "json")
            {
                throw new InvalidOperationException($"Trigger '{name}' requires a comparable SQL value. '{storeType}' is not supported.");
            }

            string sourceName = sql.DelimitIdentifier(sourceTable.Name, sourceTable.Schema);
            string sourceID = sql.DelimitIdentifier(source.FindPrimaryKey()!.Properties.Single().GetColumnName(sourceTable)!);
            string sourceColumn = sql.DelimitIdentifier(sourceValue.GetColumnName(sourceTable)!);
            // Compare the stored bytes of text so that case and trailing spaces count as changes.
            string oldValue = $"previousRow.{sourceColumn}";
            string newValue = $"currentRow.{sourceColumn}";
            string comparison = baseType is "char" or "nchar" or "varchar" or "nvarchar"
                ? $"SELECT CONVERT(varbinary(max), {newValue}) EXCEPT SELECT CONVERT(varbinary(max), {oldValue})"
                : $"SELECT {newValue} EXCEPT SELECT {oldValue}";
            string changedRows = $"""
                SELECT currentRow.{sourceID} AS SourceID, {oldValue} AS PreviousValue, {newValue} AS NewValue
                FROM inserted AS currentRow
                JOIN deleted AS previousRow ON previousRow.{sourceID} = currentRow.{sourceID}
                WHERE EXISTS ({comparison})
                """;
            return new SourceColumns(source, sourceTable, sourceValue, sourceName, sourceID, sourceColumn, storeType, changedRows);
        }

        /// <summary>Validates the history table and maps its columns to SQL identifiers.</summary>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="source">The mapped source table and watched value.</param>
        /// <param name="history">The history entity mapping.</param>
        /// <param name="rule">The history declaration to map.</param>
        /// <returns>The mapped history columns.</returns>
        /// <exception cref="InvalidOperationException">A relationship, column or unique index is incompatible.</exception>
        private static HistoryColumns MapHistory(ISqlGenerationHelper sql, SourceColumns source, IEntityType history, ValueHistoryTrigger rule)
        {
            StoreObjectIdentifier historyTable = StoreObjectIdentifier.Table(history.GetTableName()!, history.GetSchema());
            IProperty? foreignKey = history.FindProperty(rule.HistoryForeignKey);
            if (foreignKey == null || foreignKey.IsNullable || !history.GetForeignKeys().Any(key =>
                key.PrincipalEntityType == source.Entity && key.PrincipalKey.IsPrimaryKey() && key.Properties.Count == 1 && key.Properties[0] == foreignKey))
            {
                throw new InvalidOperationException($"Trigger '{rule.Name}' requires a required history foreign key to '{rule.Source.Name}.ID'.");
            }

            IProperty? historyDate = history.FindProperty(rule.HistoryDate);
            if (historyDate == null || foreignKey.ValueGenerated != ValueGenerated.Never || historyDate.ValueGenerated != ValueGenerated.Never
                || !string.Equals(historyDate.GetColumnType(), "date", StringComparison.OrdinalIgnoreCase)
                || !history.GetIndexes().Any(index => index.IsUnique && index.GetFilter() == null && index.Properties.Count == 2
                    && index.Properties.Contains(foreignKey) && index.Properties.Contains(historyDate)))
            {
                throw new InvalidOperationException($"Trigger '{rule.Name}' requires writable foreign key and date columns covered by an unfiltered unique index.");
            }

            IProperty? historyValue = history.FindProperty(rule.HistoryValue);
            if (historyValue == null || historyValue == historyDate || historyValue.IsKey() || historyValue.IsForeignKey()
                || historyValue.ValueGenerated != ValueGenerated.Never || (source.Value.IsNullable && !historyValue.IsNullable)
                || !string.Equals(source.StoreType, historyValue.GetColumnType(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Trigger '{rule.Name}' requires compatible stored source and writable history values.");
            }

            string name = sql.DelimitIdentifier(historyTable.Name, historyTable.Schema);
            string foreignKeyColumn = sql.DelimitIdentifier(foreignKey.GetColumnName(historyTable)!);
            string dateColumn = sql.DelimitIdentifier(historyDate.GetColumnName(historyTable)!);
            string historyColumn = sql.DelimitIdentifier(historyValue.GetColumnName(historyTable)!);
            return new HistoryColumns(source, name, foreignKeyColumn, dateColumn, historyColumn);
        }

        /// <summary>Writes the new value for today and fills an absent yesterday with the previous value.</summary>
        /// <param name="history">The mapped source and history columns.</param>
        /// <returns>The SQL statements for one history write.</returns>
        private static string BuildHistoryWrite(HistoryColumns history)
        {
            return $"""
                    UPDATE history SET {history.Value} = changes.NewValue
                    FROM {history.Name} AS history
                    JOIN ({history.Source.ChangedRows}) AS changes ON changes.SourceID = history.{history.ForeignKey}
                    WHERE history.{history.Date} = @historyDate;

                    INSERT {history.Name} ({history.ForeignKey}, {history.Date}, {history.Value})
                    SELECT changes.SourceID, pending.HistoryDate, pending.HistoryValue
                    FROM ({history.Source.ChangedRows}) AS changes
                    CROSS APPLY (VALUES (@previousDate, changes.PreviousValue), (@historyDate, changes.NewValue)) AS pending(HistoryDate, HistoryValue)
                    WHERE NOT EXISTS (
                        SELECT 1 FROM {history.Name} AS history
                        WHERE history.{history.ForeignKey} = changes.SourceID AND history.{history.Date} = pending.HistoryDate
                    );
                """;
        }

        /// <summary>Assigns a constant to the target field of each changed source row.</summary>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="source">The mapped source and its change query.</param>
        /// <param name="step">The target field and assigned value.</param>
        /// <param name="name">The trigger name used in validation errors.</param>
        /// <returns>The SQL statement for the assignment.</returns>
        /// <exception cref="InvalidOperationException">The target is not a writable field or cannot store the assigned value.</exception>
        private static string BuildFieldUpdate(ISqlGenerationHelper sql, SourceColumns source, UpdateFieldStep step, string name)
        {
            IProperty? target = source.Entity.FindProperty(step.Target);
            if (target == null || target == source.Value || target.IsKey() || target.IsForeignKey() || target.GetComputedColumnSql() != null
                || (target.IsConcurrencyToken && target.ValueGenerated == ValueGenerated.OnAddOrUpdate) || (step.Value == null && !target.IsNullable))
            {
                throw new InvalidOperationException($"Trigger '{name}' requires a writable stored target distinct from the watched field for UpdateField '{step.Target}'.");
            }

            string targetColumn = sql.DelimitIdentifier(target.GetColumnName(source.Table)!);
            string value = target.GetRelationalTypeMapping().GenerateSqlLiteral(step.Value);
            return $"""
                    UPDATE source SET {targetColumn} = {value}
                    FROM {source.Name} AS source
                    JOIN ({source.ChangedRows}) AS changes ON changes.SourceID = source.{source.ID};
                """;
        }

        /// <summary>Stores the minimum for the changed rows using recent history and optionally their current value.</summary>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="history">The mapped source and history columns.</param>
        /// <param name="minimum">The target and UTC window for the calculation.</param>
        /// <param name="name">The trigger name used in validation errors.</param>
        /// <returns>The SQL statement for the minimum step.</returns>
        private static string BuildMinimumUpdate(ISqlGenerationHelper sql, HistoryColumns history, ValueHistoryMinimum minimum, string name)
        {
            SourceColumns source = history.Source;
            IProperty? target = source.Entity.FindProperty(minimum.Target);
            if (target == null || target == source.Value || target.IsKey() || target.IsForeignKey()
                || target.GetComputedColumnSql() != null || !string.Equals(source.StoreType, target.GetColumnType(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Trigger '{name}' requires a distinct stored minimum target with the same SQL type as the source value.");
            }

            string targetColumn = sql.DelimitIdentifier(target.GetColumnName(source.Table)!);
            string daysBack = (minimum.Days - 1).ToString(CultureInfo.InvariantCulture);
            string firstHistoryDate = $"DATEADD(day, -CASE WHEN {daysBack} < @availableDays THEN {daysBack} ELSE @availableDays END, @historyDate)";
            string minimumValue = minimum.IncludeToday
                ? """
                        CASE
                            WHEN changes.NewValue IS NULL THEN past.HistoryMinimum
                            WHEN past.HistoryMinimum IS NULL OR changes.NewValue < past.HistoryMinimum THEN changes.NewValue
                            ELSE past.HistoryMinimum
                        END
                    """
                : "    past.HistoryMinimum";
            return $"""
                    UPDATE source SET {targetColumn} = calculated.MinimumValue
                    FROM {source.Name} AS source
                    JOIN ({source.ChangedRows}) AS changes ON changes.SourceID = source.{source.ID}
                    CROSS APPLY (
                        SELECT MIN(history.{history.Value}) AS HistoryMinimum
                        FROM {history.Name} AS history
                        WHERE history.{history.ForeignKey} = changes.SourceID
                            AND history.{history.Date} >= {firstHistoryDate} AND history.{history.Date} < @historyDate
                    ) AS past
                    CROSS APPLY (VALUES (
                    {minimumValue}
                    )) AS calculated(MinimumValue)
                    WHERE EXISTS (SELECT calculated.MinimumValue EXCEPT SELECT source.{targetColumn});
                """;
        }
    }
}

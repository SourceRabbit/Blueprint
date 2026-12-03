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
    /// <summary>Builds standalone and sequenced daily history operations.</summary>
    internal static class SqlValueHistoryTriggers
    {
        internal const string OWNER = "Blueprint.MaintainValueHistory";
        internal const string SEQUENCE_OWNER = "Blueprint.TriggerSequence";

        private sealed record HistoryColumns(IEntityType Source, StoreObjectIdentifier SourceTable, IProperty SourceValue, string SourceName, string SourceID,
            string SourceColumn, string HistoryName, string ForeignKey, string Date, string Value, string StoreType, string ChangedRows);

        /// <summary>Builds a standalone daily history trigger.</summary>
        /// <param name="context">The context with the finalized entity model.</param>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="rule">The declaration of the watched value and history columns.</param>
        /// <returns>The owned trigger definition.</returns>
        /// <exception cref="InvalidOperationException">A relationship, column or unique index is incompatible.</exception>
        internal static SqlEntityTriggers.Definition Build(BlueprintDatabaseContext context, ISqlGenerationHelper sql, ValueHistoryTrigger rule)
        {
            return Build(context, sql, rule.Name, EntityTriggerDeclarations.ExpandValueHistory(rule).ToArray(), OWNER);
        }

        /// <summary>Builds the sequence as a single SQL trigger.</summary>
        /// <param name="context">The context with the finalized entity model.</param>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="rule">The sequence declaration with its ordered steps.</param>
        /// <returns>The owned trigger definition.</returns>
        /// <exception cref="InvalidOperationException">A sequence step has an incompatible mapping.</exception>
        internal static SqlEntityTriggers.Definition Build(BlueprintDatabaseContext context, ISqlGenerationHelper sql, TriggerSequenceRule rule)
        {
            return Build(context, sql, rule.Name, rule.Steps, SEQUENCE_OWNER);
        }

        /// <summary>Assembles the step SQL behind one update trigger on the source table.</summary>
        /// <param name="context">The context with the finalized entity model.</param>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="name">The declared trigger name.</param>
        /// <param name="steps">The nonempty sequence of operations to emit in order.</param>
        /// <param name="owner">The extended property used to track the trigger.</param>
        /// <returns>The trigger definition.</returns>
        private static SqlEntityTriggers.Definition Build(BlueprintDatabaseContext context, ISqlGenerationHelper sql, string name, IReadOnlyList<TriggerSequenceStep> steps, string owner)
        {
            Dictionary<ValueHistoryTrigger, HistoryColumns> mappings = steps.Select(step => step.History).Distinct()
                .ToDictionary(history => history, history => MapHistory(context, sql, history));
            HistoryColumns source = mappings[steps[0].History];
            string triggerName = sql.DelimitIdentifier(name, source.SourceTable.Schema);
            string availableDays = steps.Any(step => step is MaintainHistoryMinimumStep)
                ? "\n    DECLARE @availableDays int = DATEDIFF(day, DATEFROMPARTS(1, 1, 1), @historyDate);"
                : string.Empty;
            string operations = string.Join("\n\n", steps.Select(step => step switch
            {
                WriteValueHistoryStep => BuildHistoryWrite(mappings[step.History]),
                MaintainHistoryMinimumStep minimum => BuildMinimumUpdate(sql, mappings[step.History], minimum.Minimum, name),
                _ => throw new InvalidOperationException($"Unsupported step in trigger '{name}'.")
            }));
            string create = $"""
                CREATE TRIGGER {triggerName} ON {source.SourceName} AFTER UPDATE
                AS
                BEGIN
                    IF ROWCOUNT_BIG() = 0 RETURN;
                    SET NOCOUNT ON;
                    IF NOT UPDATE({source.SourceColumn}) RETURN;
                    DECLARE @historyDate date = CONVERT(date, SYSUTCDATETIME());
                    DECLARE @previousDate date = DATEADD(day, -1, @historyDate);{availableDays}

                {operations}
                END
                """;
            return new SqlEntityTriggers.Definition(source.SourceTable.Schema!, source.SourceTable.Name, name, create.ReplaceLineEndings("\n"), null, owner, null);
        }

        /// <summary>Validates the source and history columns and maps them to SQL identifiers.</summary>
        /// <param name="context">The context with the finalized entity model.</param>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="rule">The history declaration to map.</param>
        /// <returns>The mapped columns and the query of actual changes.</returns>
        private static HistoryColumns MapHistory(BlueprintDatabaseContext context, ISqlGenerationHelper sql, ValueHistoryTrigger rule)
        {
            IModel model = context.GetService<IDesignTimeModel>().Model;
            IEntityType source = model.FindEntityType(context.EntityTypes.Types[rule.Source])!;
            IEntityType history = model.FindEntityType(context.EntityTypes.Types[rule.History])!;
            StoreObjectIdentifier sourceTable = StoreObjectIdentifier.Table(source.GetTableName()!, source.GetSchema());
            StoreObjectIdentifier historyTable = StoreObjectIdentifier.Table(history.GetTableName()!, history.GetSchema());
            IProperty? foreignKey = history.FindProperty(rule.HistoryForeignKey);
            if (foreignKey == null || foreignKey.IsNullable || !history.GetForeignKeys().Any(key =>
                key.PrincipalEntityType == source && key.PrincipalKey.IsPrimaryKey() && key.Properties.Count == 1 && key.Properties[0] == foreignKey))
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

            IProperty? sourceValue = source.FindProperty(rule.SourceValue);
            IProperty? historyValue = history.FindProperty(rule.HistoryValue);
            string? storeType = sourceValue?.GetColumnType();
            if (sourceValue == null || historyValue == null || sourceValue.IsKey() || sourceValue.ValueGenerated == ValueGenerated.OnAddOrUpdate
                || historyValue == historyDate || historyValue.IsKey() || historyValue.IsForeignKey() || historyValue.ValueGenerated != ValueGenerated.Never
                || (sourceValue.IsNullable && !historyValue.IsNullable) || storeType == null
                || !string.Equals(storeType, historyValue.GetColumnType(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Trigger '{rule.Name}' requires compatible stored source and writable history values.");
            }

            string baseType = storeType.Split('(', 2)[0].Trim().ToLowerInvariant();
            if (baseType is "text" or "ntext" or "image" or "xml" or "geography" or "geometry" or "json")
            {
                throw new InvalidOperationException($"Trigger '{rule.Name}' requires a comparable SQL value. '{storeType}' is not supported.");
            }

            string sourceName = sql.DelimitIdentifier(sourceTable.Name, sourceTable.Schema);
            string historyName = sql.DelimitIdentifier(historyTable.Name, historyTable.Schema);
            string sourceID = sql.DelimitIdentifier(source.FindPrimaryKey()!.Properties.Single().GetColumnName(sourceTable)!);
            string sourceColumn = sql.DelimitIdentifier(sourceValue.GetColumnName(sourceTable)!);
            string foreignKeyColumn = sql.DelimitIdentifier(foreignKey.GetColumnName(historyTable)!);
            string dateColumn = sql.DelimitIdentifier(historyDate.GetColumnName(historyTable)!);
            string historyColumn = sql.DelimitIdentifier(historyValue.GetColumnName(historyTable)!);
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
            return new HistoryColumns(source, sourceTable, sourceValue, sourceName, sourceID, sourceColumn, historyName, foreignKeyColumn, dateColumn,
                historyColumn, storeType, changedRows);
        }

        /// <summary>Writes the new value for today and fills an absent yesterday with the previous value.</summary>
        /// <param name="history">The mapped source and history columns.</param>
        /// <returns>The SQL statements for one history write.</returns>
        private static string BuildHistoryWrite(HistoryColumns history)
        {
            return $"""
                    UPDATE history SET {history.Value} = changes.NewValue
                    FROM {history.HistoryName} AS history
                    JOIN ({history.ChangedRows}) AS changes ON changes.SourceID = history.{history.ForeignKey}
                    WHERE history.{history.Date} = @historyDate;

                    INSERT {history.HistoryName} ({history.ForeignKey}, {history.Date}, {history.Value})
                    SELECT changes.SourceID, pending.HistoryDate, pending.HistoryValue
                    FROM ({history.ChangedRows}) AS changes
                    CROSS APPLY (VALUES (@previousDate, changes.PreviousValue), (@historyDate, changes.NewValue)) AS pending(HistoryDate, HistoryValue)
                    WHERE NOT EXISTS (
                        SELECT 1 FROM {history.HistoryName} AS history
                        WHERE history.{history.ForeignKey} = changes.SourceID AND history.{history.Date} = pending.HistoryDate
                    );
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
            IProperty? target = history.Source.FindProperty(minimum.Target);
            if (target == null || target == history.SourceValue || target.IsKey() || target.IsForeignKey()
                || target.GetComputedColumnSql() != null || !string.Equals(history.StoreType, target.GetColumnType(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Trigger '{name}' requires a distinct stored minimum target with the same SQL type as the source value.");
            }

            string targetColumn = sql.DelimitIdentifier(target.GetColumnName(history.SourceTable)!);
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
                    FROM {history.SourceName} AS source
                    JOIN ({history.ChangedRows}) AS changes ON changes.SourceID = source.{history.SourceID}
                    CROSS APPLY (
                        SELECT MIN(history.{history.Value}) AS HistoryMinimum
                        FROM {history.HistoryName} AS history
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

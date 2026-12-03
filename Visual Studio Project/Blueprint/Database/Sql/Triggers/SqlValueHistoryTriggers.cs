// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Entities.Triggers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Blueprint.Database.Sql.Triggers
{
    /// <summary>Builds update-only triggers that keep the last changed value for each row and UTC date.</summary>
    internal static class SqlValueHistoryTriggers
    {
        internal const string OWNER = "Blueprint.MaintainValueHistory";

        /// <summary>Validates the mapped history columns and generates set-based SQL for changed source rows.</summary>
        /// <param name="context">The context with the finalized entity model.</param>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="rule">The declaration of the watched value and history columns.</param>
        /// <returns>The owned trigger definition without initial history rows.</returns>
        /// <exception cref="InvalidOperationException">A relationship, column or unique index is incompatible.</exception>
        internal static SqlEntityTriggers.Definition Build(BlueprintDatabaseContext context, ISqlGenerationHelper sql, ValueHistoryTrigger rule)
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
            string triggerName = sql.DelimitIdentifier(rule.Name, sourceTable.Schema);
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
                SELECT currentRow.{sourceID} AS SourceID, {newValue} AS NewValue
                FROM inserted AS currentRow
                JOIN deleted AS previousRow ON previousRow.{sourceID} = currentRow.{sourceID}
                WHERE EXISTS ({comparison})
                """;
            string create = $"""
                CREATE TRIGGER {triggerName} ON {sourceName} AFTER UPDATE
                AS
                BEGIN
                    IF ROWCOUNT_BIG() = 0 RETURN;
                    SET NOCOUNT ON;
                    IF NOT UPDATE({sourceColumn}) RETURN;
                    DECLARE @historyDate date = CONVERT(date, SYSUTCDATETIME());

                    UPDATE history SET {historyColumn} = changes.NewValue
                    FROM {historyName} AS history
                    JOIN ({changedRows}) AS changes ON changes.SourceID = history.{foreignKeyColumn}
                    WHERE history.{dateColumn} = @historyDate;

                    INSERT {historyName} ({foreignKeyColumn}, {dateColumn}, {historyColumn})
                    SELECT changes.SourceID, @historyDate, changes.NewValue
                    FROM ({changedRows}) AS changes
                    WHERE NOT EXISTS (
                        SELECT 1 FROM {historyName} AS history
                        WHERE history.{foreignKeyColumn} = changes.SourceID AND history.{dateColumn} = @historyDate
                    );
                END
                """;
            return new SqlEntityTriggers.Definition(sourceTable.Schema!, sourceTable.Name, rule.Name, create.ReplaceLineEndings("\n"), null, OWNER, null);
        }
    }
}

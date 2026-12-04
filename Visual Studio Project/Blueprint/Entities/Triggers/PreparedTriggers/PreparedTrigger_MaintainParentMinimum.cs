// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database;
using Blueprint.Database.Sql.Triggers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using System.Globalization;

namespace Blueprint.Entities.Triggers.PreparedTriggers
{
    /// <summary>Maintains a parent's minimum decimal value from its related rows in a UTC date window.</summary>
    /// <typeparam name="TSource">The entity that stores the dated values.</typeparam>
    /// <typeparam name="TParent">The entity that stores the minimum.</typeparam>
    public sealed class PreparedTrigger_MaintainParentMinimum<TSource, TParent> : BlueprintEntityTrigger
        where TSource : BlueprintEntity
        where TParent : BlueprintEntity
    {
        private readonly string fForeignKey;
        private readonly string fHistoryDate;
        private readonly string fTarget;
        private readonly int fDays;
        private readonly bool fIncludeToday;

        /// <summary>Defines the minimum to maintain when a related row is inserted, changed or deleted.</summary>
        /// <param name="name">The SQL trigger name prefix. Each trigger appends its event, for example <c>_Insert</c>.</param>
        /// <param name="value">The decimal or nullable decimal property to aggregate.</param>
        /// <param name="foreignKey">The source property that references the parent's ID.</param>
        /// <param name="historyDate">The source property that stores the UTC date of the value.</param>
        /// <param name="target">The nullable decimal property on the parent that receives the minimum.</param>
        /// <param name="days">The number of UTC dates in the window, counting today as its last date.</param>
        /// <param name="includeToday">Whether to include values dated today.</param>
        /// <exception cref="ArgumentNullException">A required name is null.</exception>
        /// <exception cref="ArgumentException">A name is invalid or the trigger name prefix cannot fit its event suffix.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The window is less than one day.</exception>
        public PreparedTrigger_MaintainParentMinimum(string name, string value, string foreignKey, string historyDate, string target,
            int days, bool includeToday = true)
            : base(name, value, [EBlueprintEntityTriggerConditions.Insert, EBlueprintEntityTriggerConditions.Update, EBlueprintEntityTriggerConditions.Delete])
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(foreignKey);
            ArgumentException.ThrowIfNullOrWhiteSpace(historyDate);
            ArgumentException.ThrowIfNullOrWhiteSpace(target);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(days);
            if (name.Length > 128 - "_Insert".Length)
            {
                throw new ArgumentException("The trigger name prefix must leave room for the event suffix.", nameof(name));
            }

            fForeignKey = foreignKey;
            fHistoryDate = historyDate;
            fTarget = target;
            fDays = days;
            fIncludeToday = includeToday;
        }

        /// <summary>Installs the missing event triggers and populates the minimum for existing parents.</summary>
        /// <param name="database">The SQL Server database with both entities registered.</param>
        /// <remarks>Declaring the trigger installs it on registration. Entity API writes require the source table to omit SQL Server's direct OUTPUT clause.</remarks>
        /// <exception cref="ArgumentNullException">The database is null.</exception>
        /// <exception cref="NotSupportedException">The provider is not SQL Server.</exception>
        /// <exception cref="InvalidOperationException">The entity mappings or installation context are incompatible.</exception>
        public override void Install(BlueprintDatabase database)
        {
            setSqlStatement(SqlPreparedTriggers.Install(database, BuildPlan));
        }

        /// <summary>Builds the three event triggers and their shared initialization statement from the mapped columns.</summary>
        /// <param name="context">The context with the finalized entity model.</param>
        /// <returns>The trigger definitions and the backfill statement.</returns>
        /// <exception cref="InvalidOperationException">The relationship, date, value or target is incompatible.</exception>
        private SqlPreparedTriggers.Plan BuildPlan(BlueprintDatabaseContext context)
        {
            ISqlGenerationHelper sql = context.GetService<ISqlGenerationHelper>();
            IEntityType source = context.Model.FindEntityType(BlueprintDatabase.ResolveType<TSource>(context))!;
            IEntityType parent = context.Model.FindEntityType(BlueprintDatabase.ResolveType<TParent>(context))!;
            StoreObjectIdentifier sourceTable = StoreObjectIdentifier.Table(source.GetTableName()!, source.GetSchema());
            StoreObjectIdentifier parentTable = StoreObjectIdentifier.Table(parent.GetTableName()!, parent.GetSchema());
            IProperty foreignKey = ResolveForeignKey(source, parent);
            IProperty? date = source.FindProperty(fHistoryDate);
            IProperty? value = source.FindProperty(PropertyName);
            IProperty? target = parent.FindProperty(fTarget);
            if (date?.ClrType != typeof(DateOnly) || date.ValueGenerated == ValueGenerated.OnAddOrUpdate
                || !string.Equals(date.GetColumnType(), "date", StringComparison.OrdinalIgnoreCase)
                || value == null || (value.ClrType != typeof(decimal) && value.ClrType != typeof(decimal?))
                || value.ValueGenerated == ValueGenerated.OnAddOrUpdate
                || target?.ClrType != typeof(decimal?) || target.IsKey() || target.IsForeignKey()
                || target.GetComputedColumnSql() != null || !string.Equals(value.GetColumnType(), target.GetColumnType(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Trigger '{Name}' requires a stored UTC date, a decimal source value, and a writable nullable decimal target with the same SQL type.");
            }

            string sourceName = sql.DelimitIdentifier(sourceTable.Name, sourceTable.Schema);
            string parentName = sql.DelimitIdentifier(parentTable.Name, parentTable.Schema);
            string sourceID = sql.DelimitIdentifier(source.FindPrimaryKey()!.Properties.Single().GetColumnName(sourceTable)!);
            string parentID = sql.DelimitIdentifier(parent.FindPrimaryKey()!.Properties.Single().GetColumnName(parentTable)!);
            string foreignKeyColumn = sql.DelimitIdentifier(foreignKey.GetColumnName(sourceTable)!);
            string dateColumn = sql.DelimitIdentifier(date.GetColumnName(sourceTable)!);
            string valueColumn = sql.DelimitIdentifier(value.GetColumnName(sourceTable)!);
            string targetColumn = sql.DelimitIdentifier(target.GetColumnName(parentTable)!);
            string daysBack = (fDays - 1).ToString(CultureInfo.InvariantCulture);
            string end = fIncludeToday ? "<=" : "<";
            string dates = $"""
                DECLARE @today date = CONVERT(date, SYSUTCDATETIME());
                DECLARE @availableDays int = DATEDIFF(day, DATEFROMPARTS(1, 1, 1), @today);
                DECLARE @firstDate date = DATEADD(day, -CASE WHEN {daysBack} < @availableDays THEN {daysBack} ELSE @availableDays END, @today);
                """;
            string changedParents = $"""
                SELECT DISTINCT affected.ParentID
                FROM inserted AS newRow
                FULL JOIN deleted AS previousRow ON previousRow.{sourceID} = newRow.{sourceID}
                CROSS APPLY (VALUES (newRow.{foreignKeyColumn}), (previousRow.{foreignKeyColumn})) AS affected(ParentID)
                WHERE affected.ParentID IS NOT NULL AND (
                    newRow.{sourceID} IS NULL OR previousRow.{sourceID} IS NULL
                    OR EXISTS (
                        SELECT newRow.{valueColumn}, newRow.{dateColumn}, newRow.{foreignKeyColumn}
                        EXCEPT SELECT previousRow.{valueColumn}, previousRow.{dateColumn}, previousRow.{foreignKeyColumn}
                    )
                )
                """;

            return new SqlPreparedTriggers.Plan(
                [
                    BuildTrigger("Insert", $"SELECT DISTINCT {foreignKeyColumn} AS ParentID FROM inserted WHERE {foreignKeyColumn} IS NOT NULL"),
                    BuildTrigger("Update", changedParents),
                    BuildTrigger("Delete", $"SELECT DISTINCT {foreignKeyColumn} AS ParentID FROM deleted WHERE {foreignKeyColumn} IS NOT NULL")
                ],
                dates + "\n" + BuildUpdate(string.Empty));

            /// <summary>Builds the minimum update for all parents or just the affected parents of an event.</summary>
            /// <param name="scope">The optional join that selects the affected parent rows.</param>
            /// <returns>The update statement that shares the UTC date declarations.</returns>
            string BuildUpdate(string scope)
            {
                return $"""
                    UPDATE parent SET {targetColumn} = calculated.MinimumValue
                    FROM {parentName} AS parent
                    {scope}
                    CROSS APPLY (
                        SELECT MIN(history.{valueColumn}) AS MinimumValue
                        FROM {sourceName} AS history WITH (HOLDLOCK)
                        WHERE history.{foreignKeyColumn} = parent.{parentID}
                            AND history.{dateColumn} >= @firstDate AND history.{dateColumn} {end} @today
                    ) AS calculated
                    WHERE EXISTS (SELECT calculated.MinimumValue EXCEPT SELECT parent.{targetColumn});
                    """;
            }

            /// <summary>Builds a named trigger for a single source event.</summary>
            /// <param name="eventName">The event used in the SQL statement and trigger name.</param>
            /// <param name="parents">The query selecting the affected parent IDs.</param>
            /// <returns>The generated trigger definition.</returns>
            SqlPreparedTriggers.Definition BuildTrigger(string eventName, string parents)
            {
                string triggerName = sql.DelimitIdentifier(Name + "_" + eventName, sourceTable.Schema);
                string update = BuildUpdate($"JOIN affected AS a ON a.ParentID = parent.{parentID}");
                string create = $"""
                    CREATE TRIGGER {triggerName} ON {sourceName} AFTER {eventName.ToUpperInvariant()}
                    AS
                    BEGIN
                        IF ROWCOUNT_BIG() = 0 RETURN;
                        SET NOCOUNT ON;
                        {dates}
                        ;WITH affected AS (
                            {parents}
                        )
                        {update}
                    END
                    """;
                return new SqlPreparedTriggers.Definition(triggerName, sourceName, create.ReplaceLineEndings("\n"));
            }
        }

        /// <summary>Finds the mapped source property that references the parent's primary key.</summary>
        /// <param name="source">The dated entity mapping.</param>
        /// <param name="parent">The parent entity mapping.</param>
        /// <returns>The mapped foreign key property.</returns>
        /// <exception cref="InvalidOperationException">The property does not map to the primary key of a distinct parent.</exception>
        private IProperty ResolveForeignKey(IEntityType source, IEntityType parent)
        {
            IProperty? key = source.FindProperty(fForeignKey);
            if (key != null && source != parent)
            {
                foreach (IForeignKey foreignKey in source.FindForeignKeys([key]))
                {
                    if (foreignKey.PrincipalEntityType == parent && foreignKey.PrincipalKey.IsPrimaryKey())
                    {
                        return key;
                    }
                }
            }

            throw new InvalidOperationException($"Trigger '{Name}' requires a mapped foreign key to '{typeof(TParent).Name}.ID'.");
        }
    }
}

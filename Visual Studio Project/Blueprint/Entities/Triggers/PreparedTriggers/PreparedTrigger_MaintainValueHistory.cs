// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database;
using Blueprint.Database.Sql.Triggers;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Blueprint.Entities.Triggers.PreparedTriggers
{
    /// <summary>Records actual changes to a stored value by UTC date and can maintain a rolling decimal minimum.</summary>
    /// <typeparam name="TSource">The entity whose value is watched.</typeparam>
    /// <typeparam name="THistory">The distinct entity that stores one row per source and day.</typeparam>
    public sealed class PreparedTrigger_MaintainValueHistory<TSource, THistory> : BlueprintEntityTrigger
        where TSource : BlueprintEntity
        where THistory : BlueprintEntity
    {
        private readonly ValueHistoryTrigger fRule;

        /// <summary>Defines the watched value, its history fields, and an optional rolling minimum.</summary>
        /// <param name="name">The trigger name, unique within the source's SQL schema.</param>
        /// <param name="sourceValue">The name of the stored source property to watch.</param>
        /// <param name="historyForeignKey">The name of the required history foreign key to the source ID.</param>
        /// <param name="historyDate">The name of the UTC date property, uniquely indexed together with the foreign key.</param>
        /// <param name="historyValue">The name of the property that receives the stored value.</param>
        /// <param name="minimumTarget">The optional nullable decimal source property that receives the minimum.</param>
        /// <param name="minimumDays">The positive number of UTC dates to consider, including today, when maintaining a minimum.</param>
        /// <exception cref="ArgumentNullException">A required name is null.</exception>
        /// <exception cref="ArgumentException">A name is invalid, the history and source types are equal, or only one minimum argument is supplied.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The minimum window is less than one day.</exception>
        public PreparedTrigger_MaintainValueHistory(string name, string sourceValue, string historyForeignKey, string historyDate, string historyValue,
            string? minimumTarget = null, int? minimumDays = null)
            : base(name, sourceValue, [EBlueprintEntityTriggerConditions.Update])
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(historyForeignKey);
            ArgumentException.ThrowIfNullOrWhiteSpace(historyDate);
            ArgumentException.ThrowIfNullOrWhiteSpace(historyValue);
            if (typeof(TSource) == typeof(THistory))
            {
                throw new ArgumentException("Value history requires a history entity distinct from the source.");
            }
            if ((minimumTarget != null) != minimumDays.HasValue)
            {
                throw new ArgumentException("Supply both a minimum target and a minimum window.");
            }

            ValueHistoryMinimum? minimum = null;
            if (minimumTarget != null && minimumDays.HasValue)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(minimumTarget);
                ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimumDays.Value, nameof(minimumDays));
                minimum = new ValueHistoryMinimum(minimumTarget, minimumDays.Value);
            }
            fRule = new ValueHistoryTrigger(name, typeof(TSource), typeof(THistory), PropertyName, historyForeignKey, historyDate, historyValue, minimum);
        }

        /// <summary>Installs the missing history trigger for future changes.</summary>
        /// <param name="database">The SQL Server database with both entities registered.</param>
        /// <remarks>Each history table needs one writer rule. Entity API writes require a source mapping that omits SQL Server's direct OUTPUT clause.</remarks>
        /// <exception cref="ArgumentNullException">The database is null.</exception>
        /// <exception cref="NotSupportedException">The provider is not SQL Server.</exception>
        /// <exception cref="InvalidOperationException">Installation is requested inside another operation or a required mapping is missing or incompatible.</exception>
        public override void Install(BlueprintDatabase database)
        {
            setSqlStatement(SqlPreparedTriggers.Install(database, BuildPlan));
        }

        /// <summary>Builds the prepared statement from the two registered entity mappings.</summary>
        /// <param name="context">The context containing the registered source and history entities.</param>
        /// <returns>The prepared history trigger plan.</returns>
        private SqlPreparedTriggers.Plan BuildPlan(BlueprintDatabaseContext context)
        {
            BlueprintDatabase.ResolveType<TSource>(context);
            BlueprintDatabase.ResolveType<THistory>(context);
            return SqlValueHistoryTriggers.Build(context, context.GetService<ISqlGenerationHelper>(), fRule with { ChangeFlag = ChangeFlag });
        }

        /// <summary>The optional stored Boolean source property set to true after recording an actual change.</summary>
        public string? ChangeFlag { get; init; }
    }
}

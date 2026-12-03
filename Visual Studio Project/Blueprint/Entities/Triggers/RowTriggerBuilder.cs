// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using System.Linq.Expressions;

namespace Blueprint.Entities.Triggers
{
    /// <summary>Declares the steps for a single source-table event.</summary>
    public sealed class RowTriggerBuilder<TEntity, TValue> where TEntity : BlueprintEntity
    {
        private readonly List<ParentMinimumStep> fSteps;

        internal RowTriggerBuilder(List<ParentMinimumStep> steps)
        {
            fSteps = steps;
        }

        /// <summary>Stores the minimum of the selected source value for each affected parent in the UTC window.</summary>
        /// <typeparam name="TParent">The registered parent entity.</typeparam>
        /// <param name="foreignKey">The source foreign key to the parent's ID.</param>
        /// <param name="historyDate">The source property holding the UTC date of the value.</param>
        /// <param name="target">The nullable decimal property that receives the minimum.</param>
        /// <param name="days">The number of UTC dates in the window, counting today as its last date.</param>
        /// <param name="includeToday">Whether values dated today participate in the minimum.</param>
        /// <exception cref="ArgumentException">The selected value type or a property selector is invalid.</exception>
        /// <exception cref="ArgumentNullException">A property selector is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The window is less than one day.</exception>
        public void MaintainParentMinimum<TParent>(Expression<Func<TEntity, long>> foreignKey, Expression<Func<TEntity, DateOnly>> historyDate,
            Expression<Func<TParent, decimal?>> target, int days, bool includeToday = true) where TParent : BlueprintEntity
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(days);
            if (typeof(TValue) != typeof(decimal) && typeof(TValue) != typeof(decimal?))
            {
                throw new ArgumentException("A parent minimum requires a decimal or nullable decimal source value.");
            }
            fSteps.Add(new ParentMinimumStep(typeof(TParent), EntityTriggerBuilder<TEntity>.GetProperty(foreignKey),
                EntityTriggerBuilder<TEntity>.GetProperty(historyDate), EntityTriggerBuilder<TParent>.GetProperty(target), days, includeToday));
        }
    }
}

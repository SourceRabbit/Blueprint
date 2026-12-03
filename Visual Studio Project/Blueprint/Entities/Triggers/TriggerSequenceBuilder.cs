// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using System.Linq.Expressions;

namespace Blueprint.Entities.Triggers
{
    /// <summary>Declares the steps that run in order after the watched property changes.</summary>
    public sealed class TriggerSequenceBuilder<TEntity, TValue> where TEntity : BlueprintEntity
    {
        private readonly string fName;
        private readonly string fSourceValue;
        private readonly List<TriggerSequenceStep> fSteps;

        internal TriggerSequenceBuilder(string name, string sourceValue, List<TriggerSequenceStep> steps)
        {
            fName = name;
            fSourceValue = sourceValue;
            fSteps = steps;
        }

        /// <summary>Appends an assignment of a constant to a stored field of each changed source row.</summary>
        /// <typeparam name="TField">The type of the target field.</typeparam>
        /// <param name="target">A mapped scalar property distinct from the watched property.</param>
        /// <param name="value">The constant to store, including null for a nullable target.</param>
        /// <exception cref="ArgumentException">The selector is not a direct property access.</exception>
        /// <exception cref="ArgumentNullException">The selector is null.</exception>
        public void UpdateField<TField>(Expression<Func<TEntity, TField>> target, TField value)
        {
            fSteps.Add(new UpdateFieldStep(EntityTriggerBuilder<TEntity>.GetProperty(target), value));
        }

        /// <summary>Appends a step that records the watched value by UTC date.</summary>
        /// <typeparam name="THistory">The registered entity that stores the daily values.</typeparam>
        /// <param name="historyForeignKey">The required foreign key to the source entity's ID.</param>
        /// <param name="historyDate">The UTC date, uniquely indexed together with the foreign key.</param>
        /// <param name="historyValue">The writable history property that receives the value.</param>
        /// <returns>The recorded history, which later steps may use.</returns>
        /// <exception cref="ArgumentException">A selector is not a direct property access.</exception>
        /// <exception cref="ArgumentNullException">A selector is null.</exception>
        public ValueHistoryStep MaintainValueHistory<THistory>(Expression<Func<THistory, long>> historyForeignKey,
            Expression<Func<THistory, DateOnly>> historyDate, Expression<Func<THistory, TValue>> historyValue) where THistory : BlueprintEntity
        {
            ValueHistoryTrigger history = new ValueHistoryTrigger(fName, typeof(TEntity), typeof(THistory), fSourceValue,
                EntityTriggerBuilder<TEntity>.GetProperty(historyForeignKey), EntityTriggerBuilder<TEntity>.GetProperty(historyDate),
                EntityTriggerBuilder<TEntity>.GetProperty(historyValue));
            fSteps.Add(new WriteValueHistoryStep(history));
            return new ValueHistoryStep(history, fSteps);
        }

        /// <summary>Identifies a history in the sequence for use in subsequent steps.</summary>
        public sealed class ValueHistoryStep
        {
            private readonly ValueHistoryTrigger fHistory;
            private readonly List<TriggerSequenceStep> fSteps;

            internal ValueHistoryStep(ValueHistoryTrigger history, List<TriggerSequenceStep> steps)
            {
                fHistory = history;
                fSteps = steps;
            }

            /// <summary>Appends a step that stores the minimum of the current value and recent history.</summary>
            /// <param name="target">The nullable decimal property that receives the minimum.</param>
            /// <param name="days">The number of UTC dates to consider, including today.</param>
            /// <returns>The same history for declaring additional steps.</returns>
            /// <exception cref="ArgumentException">The watched type or target selector is invalid.</exception>
            /// <exception cref="ArgumentNullException">The target selector is null.</exception>
            /// <exception cref="ArgumentOutOfRangeException">The window is less than one day.</exception>
            public ValueHistoryStep MaintainMinimum(Expression<Func<TEntity, decimal?>> target, int days)
            {
                return MaintainMinimum(target, days, includeToday: true);
            }

            /// <summary>Appends a step that stores the minimum of recent history, optionally including the current value.</summary>
            /// <param name="target">The nullable decimal property that receives the minimum.</param>
            /// <param name="days">The number of UTC dates in the window, counting today as its last date.</param>
            /// <param name="includeToday">Whether the current value participates in the minimum.</param>
            /// <returns>The same history for declaring additional steps.</returns>
            /// <exception cref="ArgumentException">The watched type or target selector is invalid.</exception>
            /// <exception cref="ArgumentNullException">The target selector is null.</exception>
            /// <exception cref="ArgumentOutOfRangeException">The window is less than one day.</exception>
            public ValueHistoryStep MaintainMinimum(Expression<Func<TEntity, decimal?>> target, int days, bool includeToday)
            {
                ArgumentOutOfRangeException.ThrowIfNegativeOrZero(days);
                if (typeof(TValue) != typeof(decimal) && typeof(TValue) != typeof(decimal?))
                {
                    throw new ArgumentException("A history minimum requires a decimal or nullable decimal watched value.", nameof(target));
                }

                ValueHistoryMinimum minimum = new ValueHistoryMinimum(EntityTriggerBuilder<TEntity>.GetProperty(target), days, includeToday);
                fSteps.Add(new MaintainHistoryMinimumStep(fHistory, minimum));
                return this;
            }
        }
    }
}

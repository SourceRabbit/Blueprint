// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using System.Linq.Expressions;
using System.Reflection;

namespace Blueprint.Entities.Triggers
{
    /// <summary>Declares database triggers on changes to rows of a source entity.</summary>
    /// <typeparam name="TEntity">The entity on which the trigger runs.</typeparam>
    public sealed class EntityTriggerBuilder<TEntity> where TEntity : BlueprintEntity
    {
        private readonly EntityTriggerDeclarations fTriggers;

        /// <summary>Collects rules while Blueprint registers the entity model.</summary>
        /// <param name="triggers">The rules of the current model.</param>
        internal EntityTriggerBuilder(EntityTriggerDeclarations triggers)
        {
            fTriggers = triggers;
        }

        /// <summary>Maintains a target entity's integer counter on inserts, updates and deletes of matching source rows.</summary>
        /// <typeparam name="TTarget">The entity referenced by the foreign key.</typeparam>
        /// <param name="name">The SQL trigger name, unique within its schema.</param>
        /// <param name="foreignKey">A mapped long or nullable long foreign key referencing the target ID.</param>
        /// <param name="counter">A stored integer property on the target.</param>
        /// <param name="include">Optional predicate over non-nullable Boolean, enum and integer fields and literal constants.</param>
        /// <exception cref="ArgumentException">The name or a property selector is invalid.</exception>
        public void MaintainCount<TTarget>(string name, Expression<Func<TEntity, long?>> foreignKey, Expression<Func<TTarget, int>> counter, Expression<Func<TEntity, bool>>? include = null) where TTarget : BlueprintEntity
        {
            ValidateName(name);
            fTriggers.Counts.Add(new CountTrigger(name, typeof(TEntity), typeof(TTarget), GetProperty(foreignKey), GetProperty(counter), include));
        }

        /// <summary>Copies a value from the first source row to its parent, or clears it when no source rows remain.</summary>
        /// <typeparam name="TTarget">The entity referenced by the source foreign key.</typeparam>
        /// <typeparam name="TValue">The shared scalar value type, including null for a missing source row.</typeparam>
        /// <param name="name">The SQL trigger name, unique within the source schema.</param>
        /// <param name="foreignKey">The source property referencing the target's ID.</param>
        /// <param name="orderBy">The integer source property to sort ascending, with the source ID breaking ties.</param>
        /// <param name="value">The stored scalar property to copy from the selected source row.</param>
        /// <param name="target">The nullable stored property to maintain on the parent.</param>
        /// <exception cref="ArgumentException">The name or a property selector is invalid.</exception>
        public void MaintainFirstValue<TTarget, TValue>(string name, Expression<Func<TEntity, long?>> foreignKey, Expression<Func<TEntity, int>> orderBy, Expression<Func<TEntity, TValue>> value, Expression<Func<TTarget, TValue>> target) where TTarget : BlueprintEntity
        {
            ValidateName(name);
            fTriggers.FirstValues.Add(new FirstValueTrigger(name, typeof(TEntity), typeof(TTarget), GetProperty(foreignKey), GetProperty(orderBy), GetProperty(value), GetProperty(target)));
        }

        /// <summary>Maintains the depth of each node when a hierarchy is inserted or reparented.</summary>
        /// <param name="name">The trigger name, unique within the entity's SQL schema.</param>
        /// <param name="parentID">The nullable foreign key referencing another row of this entity.</param>
        /// <param name="level">The stored integer depth. A root has level zero.</param>
        public void MaintainHierarchyLevel(string name, Expression<Func<TEntity, long?>> parentID, Expression<Func<TEntity, int>> level)
        {
            ValidateName(name);
            fTriggers.HierarchyLevels.Add(new HierarchyLevelTrigger(name, typeof(TEntity), GetProperty(parentID), GetProperty(level)));
        }

        /// <summary>Maintains one target row per distinct non-null key in a composable relational projection.</summary>
        /// <typeparam name="TKey">The named key projection shared by the target and change queries.</typeparam>
        /// <typeparam name="TRow">The named projection of desired keys and optional child values.</typeparam>
        /// <param name="name">Name of the generated synchronization procedure within the target schema.</param>
        /// <param name="key">An anonymous projection of target properties covered by a unique index.</param>
        /// <param name="rows">A SQL-translatable projection containing the same named key fields and optional child value.</param>
        /// <returns>The declaration of affected source tables and optional child values.</returns>
        public DistinctRowsBuilder<TKey, TRow> MaintainDistinctRows<TKey, TRow>(string name, Expression<Func<TEntity, TKey>> key, Func<DistinctRowsQuery, IQueryable<TRow>> rows)
        {
            ValidateName(name);
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(rows);
            string[] properties = DistinctRowsRule.Properties(key);
            if (properties.Any(property => typeof(TRow).GetProperty(property)?.PropertyType != typeof(TEntity).GetProperty(property)?.PropertyType
                || typeof(TKey).GetProperty(property) == null))
            {
                throw new ArgumentException("The key and rows projections must expose the named target key properties with their mapped types.", nameof(key));
            }
            DistinctRowsRule rule = new DistinctRowsRule(name, typeof(TEntity), properties, query => rows(query));
            fTriggers.DistinctRows.Add(rule);
            return new DistinctRowsBuilder<TKey, TRow>(rule);
        }

        /// <summary>Maintains a stored decimal from decimal arithmetic on the row and its referenced rows.</summary>
        /// <typeparam name="TValue">A decimal or nullable decimal.</typeparam>
        /// <param name="name">The name of the trigger on the maintained entity.</param>
        /// <param name="target">The stored property that receives the result.</param>
        /// <param name="value">The formula using mapped properties, decimal literals and arithmetic.</param>
        public void MaintainValue<TValue>(string name, Expression<Func<TEntity, TValue>> target, Expression<Func<TEntity, TValue>> value)
        {
            ValidateName(name);
            if (typeof(TValue) != typeof(decimal) && typeof(TValue) != typeof(decimal?))
            {
                throw new ArgumentException("MaintainValue requires a decimal or nullable decimal target.", nameof(target));
            }
            ArgumentNullException.ThrowIfNull(value);
            fTriggers.Values.Add(new ValueTrigger(name, typeof(TEntity), GetProperty(target), value));
        }

        /// <summary>Records today's value on each actual change and fills a missing previous UTC date with the value before the change.</summary>
        /// <typeparam name="THistory">The registered entity that stores the history rows.</typeparam>
        /// <typeparam name="TValue">The mapped scalar type shared by the source and history values.</typeparam>
        /// <param name="name">The trigger name, unique within the source's SQL schema.</param>
        /// <param name="sourceValue">The stored property to watch for changes.</param>
        /// <param name="historyForeignKey">The required foreign key to the source entity's ID.</param>
        /// <param name="historyDate">The UTC date, uniquely indexed together with the foreign key.</param>
        /// <param name="historyValue">The writable history property that receives the new value.</param>
        /// <exception cref="ArgumentException">The name or a property selector is invalid.</exception>
        /// <exception cref="ArgumentNullException">A property selector is null.</exception>
        public void MaintainValueHistory<THistory, TValue>(string name, Expression<Func<TEntity, TValue>> sourceValue,
            Expression<Func<THistory, long>> historyForeignKey, Expression<Func<THistory, DateOnly>> historyDate,
            Expression<Func<THistory, TValue>> historyValue) where THistory : BlueprintEntity
        {
            ValidateName(name);
            fTriggers.ValueHistories.Add(new ValueHistoryTrigger(name, typeof(TEntity), typeof(THistory), GetProperty(sourceValue),
                GetProperty(historyForeignKey), GetProperty(historyDate), GetProperty(historyValue)));
        }

        /// <summary>On an actual value change, records daily history and maintains the lowest decimal value in a UTC window.</summary>
        /// <typeparam name="THistory">The registered history entity.</typeparam>
        /// <typeparam name="TValue">The decimal or nullable decimal stored by the source and history entities.</typeparam>
        /// <param name="name">The trigger name, unique within the source's SQL schema.</param>
        /// <param name="sourceValue">The stored value to watch for changes.</param>
        /// <param name="historyForeignKey">The required foreign key to the source entity's ID.</param>
        /// <param name="historyDate">The UTC date, uniquely indexed together with the foreign key.</param>
        /// <param name="historyValue">The writable history property that receives the new value.</param>
        /// <param name="minimumTarget">The nullable stored decimal property on the source that receives the minimum.</param>
        /// <param name="minimumDays">The positive number of UTC dates to consider, including today.</param>
        /// <exception cref="ArgumentException">The name, value type, or a property selector is invalid.</exception>
        /// <exception cref="ArgumentNullException">A property selector is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The window is less than one day.</exception>
        public void MaintainValueHistory<THistory, TValue>(string name, Expression<Func<TEntity, TValue>> sourceValue,
            Expression<Func<THistory, long>> historyForeignKey, Expression<Func<THistory, DateOnly>> historyDate,
            Expression<Func<THistory, TValue>> historyValue, Expression<Func<TEntity, decimal?>> minimumTarget, int minimumDays) where THistory : BlueprintEntity
        {
            ValidateName(name);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimumDays);
            if (typeof(TValue) != typeof(decimal) && typeof(TValue) != typeof(decimal?))
            {
                throw new ArgumentException("A history minimum requires a decimal or nullable decimal source value.", nameof(sourceValue));
            }

            ValueHistoryMinimum minimum = new ValueHistoryMinimum(GetProperty(minimumTarget), minimumDays);
            fTriggers.ValueHistories.Add(new ValueHistoryTrigger(name, typeof(TEntity), typeof(THistory), GetProperty(sourceValue),
                GetProperty(historyForeignKey), GetProperty(historyDate), GetProperty(historyValue), minimum));
        }

        /// <summary>Declares ordered SQL steps that run in one trigger when the watched value changes.</summary>
        /// <typeparam name="TValue">The type of the watched value.</typeparam>
        /// <param name="name">The trigger name, unique within the source's SQL schema.</param>
        /// <param name="whenUpdate">The stored source property to compare before and after the update.</param>
        /// <param name="steps">The steps to register in execution order.</param>
        /// <exception cref="ArgumentException">The name or selector is invalid, or the sequence has no steps.</exception>
        /// <exception cref="ArgumentNullException">The selector or the step configuration is null.</exception>
        public void TriggerSequence<TValue>(string name, Expression<Func<TEntity, TValue>> whenUpdate, Action<TriggerSequenceBuilder<TEntity, TValue>> steps)
        {
            ValidateName(name);
            ArgumentNullException.ThrowIfNull(steps);
            string sourceValue = GetProperty(whenUpdate);
            List<TriggerSequenceStep> orderedSteps = new List<TriggerSequenceStep>();
            steps(new TriggerSequenceBuilder<TEntity, TValue>(name, sourceValue, orderedSteps));
            if (orderedSteps.Count == 0)
            {
                throw new ArgumentException("A trigger sequence must declare at least one step.", nameof(steps));
            }
            fTriggers.Sequences.Add(new TriggerSequenceRule(name, typeof(TEntity), sourceValue, orderedSteps.ToArray()));
        }

        /// <summary>Declares the ordered steps for one insert, update, or delete trigger.</summary>
        /// <typeparam name="TValue">The type of the selected source property.</typeparam>
        /// <param name="steps">The steps to register in execution order.</param>
        /// <param name="whenInsert">The source property for an insert trigger.</param>
        /// <param name="whenUpdate">The watched source property for an update trigger.</param>
        /// <param name="whenDelete">The source property for a delete trigger.</param>
        /// <exception cref="ArgumentException">The declaration must specify one event, a mapped property, and at least one step.</exception>
        /// <exception cref="ArgumentNullException">The step configuration is null.</exception>
        public void Add<TValue>(Action<RowTriggerBuilder<TEntity, TValue>> steps, Expression<Func<TEntity, TValue>>? whenInsert = null,
            Expression<Func<TEntity, TValue>>? whenUpdate = null, Expression<Func<TEntity, TValue>>? whenDelete = null)
        {
            ArgumentNullException.ThrowIfNull(steps);
            (ERowTriggerEvent triggerEvent, Expression<Func<TEntity, TValue>> selector) = (whenInsert, whenUpdate, whenDelete) switch
            {
                ({ } insert, null, null) => (ERowTriggerEvent.Insert, insert),
                (null, { } update, null) => (ERowTriggerEvent.Update, update),
                (null, null, { } delete) => (ERowTriggerEvent.Delete, delete),
                _ => throw new ArgumentException("Supply exactly one of whenInsert, whenUpdate, or whenDelete.")
            };

            string property = GetProperty(selector);
            string name = $"TR_{typeof(TEntity).Name}_{property}_{triggerEvent}";
            ValidateName(name);
            List<ParentMinimumStep> minimums = new List<ParentMinimumStep>();
            steps(new RowTriggerBuilder<TEntity, TValue>(minimums));
            if (minimums.Count == 0)
            {
                throw new ArgumentException("An entity trigger must declare at least one step.", nameof(steps));
            }
            fTriggers.RowTriggers.Add(new RowTriggerRule(name, typeof(TEntity), property, triggerEvent, minimums.ToArray()));
        }

        /// <summary>Validates a SQL Server trigger identifier before registration.</summary>
        internal static void ValidateName(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (name.Length > 128 || name != name.Trim() || name.Any(char.IsControl))
            {
                throw new ArgumentException("A trigger name must be a SQL identifier of at most 128 characters.", nameof(name));
            }
        }

        /// <summary>Resolves a direct property selector, including a required key lifted to nullable long.</summary>
        /// <param name="selector">The source or target selector.</param>
        /// <returns>The mapped property's CLR name.</returns>
        /// <exception cref="ArgumentException">The selector is not a direct property access.</exception>
        internal static string GetProperty(LambdaExpression selector)
        {
            ArgumentNullException.ThrowIfNull(selector);
            Expression body = selector.Body;
            if (body is UnaryExpression { NodeType: ExpressionType.Convert, Type: Type type } conversion && Nullable.GetUnderlyingType(type) == conversion.Operand.Type)
            {
                body = conversion.Operand;
            }
            if (body is not MemberExpression { Member: PropertyInfo property } member || member.Expression != selector.Parameters[0])
            {
                throw new ArgumentException("Select a property directly on the entity.", nameof(selector));
            }
            return property.Name;
        }
    }
}

// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database;
using Blueprint.Database.Sql.Triggers;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using System.Linq.Expressions;

namespace Blueprint.Entities.Triggers.PreparedTriggers
{
    /// <summary>Maintains a stored decimal value calculated from the entity and its direct references.</summary>
    /// <typeparam name="TEntity">The entity that stores the calculated value.</typeparam>
    public sealed class PreparedTrigger_MaintainValue<TEntity> : BlueprintEntityTrigger where TEntity : BlueprintEntity
    {
        private readonly ValueFormula fFormula;

        /// <summary>Defines a calculation to maintain on insert and update.</summary>
        /// <param name="name">The primary trigger name, unique within the entity's SQL schema.</param>
        /// <param name="target">The name of the mapped decimal or nullable decimal destination property.</param>
        /// <param name="value">The arithmetic expression used to calculate the value.</param>
        /// <exception cref="ArgumentNullException">The name, destination property name, or formula is null.</exception>
        /// <exception cref="ArgumentException">The name, destination property name, or formula is invalid.</exception>
        public PreparedTrigger_MaintainValue(string name, string target, Expression<Func<TEntity, decimal?>> value)
            : base(name, target, [EBlueprintEntityTriggerConditions.Insert, EBlueprintEntityTriggerConditions.Update])
        {
            ArgumentNullException.ThrowIfNull(value);
            fFormula = new ValueFormula(name, typeof(TEntity), PropertyName, value);
        }

        /// <summary>Installs the missing primary and dependency triggers and calculates existing values in one transaction.</summary>
        /// <param name="database">The SQL Server database with the entity and its references registered.</param>
        /// <remarks>Install upstream formula rules before dependent rules. Entity API writes require mappings that omit SQL Server's direct OUTPUT clause on the triggered tables.</remarks>
        /// <exception cref="ArgumentNullException">The database is null.</exception>
        /// <exception cref="NotSupportedException">The database is not SQL Server.</exception>
        /// <exception cref="InvalidOperationException">Installation is requested inside another operation or a required mapping is missing or incompatible.</exception>
        public override void Install(BlueprintDatabase database)
        {
            setSqlStatement(SqlPreparedTriggers.Install(database, BuildPlan));
        }

        /// <summary>Builds the installation statements from the registered physical mappings.</summary>
        /// <param name="context">The context containing the registered entity mappings.</param>
        /// <returns>The prepared plan for the formula.</returns>
        private SqlPreparedTriggers.Plan BuildPlan(BlueprintDatabaseContext context)
        {
            BlueprintDatabase.ResolveType<TEntity>(context);
            return SqlValueTriggers.Build(context, context.GetService<ISqlGenerationHelper>(), fFormula);
        }
    }
}

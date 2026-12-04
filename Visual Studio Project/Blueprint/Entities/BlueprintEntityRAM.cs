// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Entities.Triggers;

namespace Blueprint.Entities
{
    /// <summary>Defines a SQL-persisted entity read through QueryExecutor_RAM, including AutoIncludes, with SQL fallback for transactions.</summary>
    public abstract class BlueprintEntityRAM : BlueprintEntity
    {
        /// <summary>Declares the database triggers to install at registration.</summary>
        /// <returns>An empty list unless the entity overrides this method.</returns>
        public override List<BlueprintEntityTrigger> getDatabaseTriggers()
        {
            return [];
        }
    }
}

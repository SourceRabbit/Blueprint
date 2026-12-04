// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Entities.Triggers;

namespace Blueprint.Entities
{
    /// <summary>Defines an entity read through QueryExecutor_Database, including when loaded as an AutoInclude.</summary>
    public abstract class BlueprintEntityDB : BlueprintEntity
    {
        /// <summary>Declares the database triggers to install at registration.</summary>
        /// <returns>An empty list unless the entity overrides this method.</returns>
        public override List<BlueprintEntityTrigger> getDatabaseTriggers()
        {
            return [];
        }
    }
}

// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

namespace Blueprint.Entities.Triggers
{
    /// <summary>Holds the name and creation SQL of an entity trigger.</summary>
    public sealed class BlueprintEntityTrigger
    {
        /// <summary>Creates a trigger definition with its name and SQL.</summary>
        /// <param name="name">The trigger name.</param>
        /// <param name="sql">The SQL statement that creates the trigger.</param>
        /// <exception cref="ArgumentNullException">The name or SQL is null.</exception>
        /// <exception cref="ArgumentException">The name or SQL is empty or consists only of white space.</exception>
        public BlueprintEntityTrigger(string name, string sql)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentException.ThrowIfNullOrWhiteSpace(sql);

            Name = name;
            Sql = sql;
        }

        /// <summary>The trigger name.</summary>
        public string Name { get; }

        /// <summary>The SQL statement that creates the trigger.</summary>
        public string Sql { get; }
    }
}

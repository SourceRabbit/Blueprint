// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database;

namespace Blueprint.Entities.Triggers
{
    /// <summary>Defines an entity trigger for a mapped property and one or more data changes.</summary>
    public abstract class BlueprintEntityTrigger
    {
        private readonly string fName;
        private string? fSqlStatement;
        private readonly string fPropertyName;
        private readonly IReadOnlyList<EBlueprintEntityTriggerConditions> fConditions;

        /// <summary>Creates a trigger definition with the property and events it watches.</summary>
        /// <param name="name">The trigger name.</param>
        /// <param name="sql">The SQL statement that creates the trigger.</param>
        /// <param name="propertyName">The name of the mapped entity property.</param>
        /// <param name="conditions">The data changes that fire the trigger, with one event per list entry.</param>
        /// <exception cref="ArgumentNullException">The name, SQL, property name, or list of conditions is null.</exception>
        /// <exception cref="ArgumentException">The trigger name is invalid or the SQL or property name is empty or consists only of white space.</exception>
        /// <exception cref="ArgumentOutOfRangeException">No condition is selected or the selection includes unsupported conditions.</exception>
        protected BlueprintEntityTrigger(string name, string sql, string propertyName, List<EBlueprintEntityTriggerConditions> conditions) : this(name, propertyName, conditions)
        {
            setSqlStatement(sql);
        }

        /// <summary>Creates a trigger definition that generates SQL for its database during installation.</summary>
        /// <param name="name">The trigger name.</param>
        /// <param name="propertyName">The name of the mapped entity property.</param>
        /// <param name="conditions">The data changes that fire the trigger, with one event per list entry.</param>
        /// <exception cref="ArgumentNullException">The name, property name, or list of conditions is null.</exception>
        /// <exception cref="ArgumentException">The trigger name is invalid or the property name is empty or consists only of white space.</exception>
        /// <exception cref="ArgumentOutOfRangeException">No condition is selected or the selection includes unsupported conditions.</exception>
        protected BlueprintEntityTrigger(string name, string propertyName, List<EBlueprintEntityTriggerConditions> conditions)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (name.Length > 128 || name != name.Trim() || name.Any(char.IsControl))
            {
                throw new ArgumentException("A trigger name must be a SQL identifier of at most 128 characters.", nameof(name));
            }
            ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
            ArgumentNullException.ThrowIfNull(conditions);

            EBlueprintEntityTriggerConditions[] conditionSnapshot = conditions.ToArray();
            if (conditionSnapshot.Length == 0 || !Array.TrueForAll(conditionSnapshot, Enum.IsDefined))
            {
                throw new ArgumentOutOfRangeException(nameof(conditions), "Select one or more supported trigger conditions.");
            }

            fName = name;
            fPropertyName = propertyName;
            fConditions = Array.AsReadOnly(conditionSnapshot);
        }

        /// <summary>Installs the trigger in the specified database.</summary>
        /// <param name="database">The database where the trigger should be installed.</param>
        public abstract void Install(BlueprintDatabase database);

        /// <summary>Stores the generated SQL statement for this trigger.</summary>
        /// <param name="sql">The SQL statement that creates the trigger.</param>
        /// <exception cref="ArgumentNullException">The SQL statement is null.</exception>
        /// <exception cref="ArgumentException">The SQL statement is empty or consists only of white space.</exception>
        protected void setSqlStatement(string sql)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sql);
            fSqlStatement = sql;
        }

        /// <summary>The trigger name.</summary>
        public string Name
        {
            get
            {
                return fName;
            }
        }

        /// <summary>The SQL statement that creates the trigger.</summary>
        /// <exception cref="InvalidOperationException">A prepared trigger has not generated its SQL yet.</exception>
        public string SqlStatement
        {
            get
            {
                return fSqlStatement ?? throw new InvalidOperationException("The trigger has not generated its SQL statement yet.");
            }
        }

        /// <summary>The name of the mapped entity property the trigger watches.</summary>
        public string PropertyName
        {
            get
            {
                return fPropertyName;
            }
        }

        /// <summary>The read-only list of data changes that fire the trigger.</summary>
        public IReadOnlyList<EBlueprintEntityTriggerConditions> Conditions
        {
            get
            {
                return fConditions;
            }
        }
    }
}

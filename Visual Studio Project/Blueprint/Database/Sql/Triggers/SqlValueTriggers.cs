// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Entities.Triggers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Blueprint.Database.Sql.Triggers
{
    /// <summary>Generates set-based updates for the row containing a formula and tables supplying its inputs.</summary>
    internal static class SqlValueTriggers
    {
        private sealed record Reference(INavigation Navigation, string Alias, string Table, string Key, string ForeignKey);

        /// <summary>Resolves the formula through the EF model and builds the primary trigger and its dependency triggers.</summary>
        /// <param name="context">The context containing the registered entity mappings.</param>
        /// <param name="sql">The SQL Server identifier helper.</param>
        /// <param name="rule">The validated formula and its destination property.</param>
        /// <returns>The definitions and the single backfill statement for this formula.</returns>
        internal static SqlPreparedTriggers.Plan Build(BlueprintDatabaseContext context, ISqlGenerationHelper sql, ValueFormula rule)
        {
            IEntityType entity = context.Model.FindEntityType(context.EntityTypes.ResolveType(rule.Entity))!;
            StoreObjectIdentifier table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
            string owner = sql.DelimitIdentifier(table.Name, table.Schema);
            IProperty? target = entity.FindProperty(rule.Target);
            if (target == null || (target.ClrType != typeof(decimal) && target.ClrType != typeof(decimal?))
                || target.IsForeignKey() || target.GetComputedColumnSql() != null)
            {
                throw new InvalidOperationException($"MaintainValue '{rule.Name}' requires a writable stored decimal target '{rule.Entity.Name}.{rule.Target}'.");
            }
            string targetColumn = sql.DelimitIdentifier(target.GetColumnName(table)!);
            string key = sql.DelimitIdentifier(entity.FindPrimaryKey()!.Properties.Single().GetColumnName(table)!);
            Dictionary<string, Reference> references = new Dictionary<string, Reference>(StringComparer.Ordinal);
            foreach (ValueInput input in rule.Inputs.Where(input => input.Navigation != null))
            {
                string name = input.Navigation!.Name;
                if (references.ContainsKey(name))
                {
                    continue;
                }
                INavigation? navigation = entity.FindNavigation(name);
                if (navigation == null || !navigation.IsOnDependent || navigation.ForeignKey.Properties.Count != 1 || navigation.ForeignKey.PrincipalKey.Properties.Count != 1)
                {
                    throw new InvalidOperationException($"MaintainValue '{rule.Name}' requires a mapped single-column reference '{name}'.");
                }
                IEntityType principal = navigation.TargetEntityType;
                StoreObjectIdentifier related = StoreObjectIdentifier.Table(principal.GetTableName()!, principal.GetSchema());
                references.Add(name, new Reference(navigation, "p" + references.Count, sql.DelimitIdentifier(related.Name, related.Schema),
                    sql.DelimitIdentifier(navigation.ForeignKey.PrincipalKey.Properties.Single().GetColumnName(related)!),
                    sql.DelimitIdentifier(navigation.ForeignKey.Properties.Single().GetColumnName(table)!)));
            }

            Dictionary<ValueInput, string> columns = new Dictionary<ValueInput, string>();
            bool requiresNestedTriggers = false;
            foreach (ValueInput input in rule.Inputs)
            {
                IEntityType source = input.Navigation == null ? entity : references[input.Navigation.Name].Navigation.TargetEntityType;
                IProperty property = source.FindProperty(input.Property.Name) ?? throw new InvalidOperationException($"MaintainValue '{rule.Name}' requires a stored decimal '{input.Property.Name}'.");
                columns.Add(input, sql.DelimitIdentifier(property.GetColumnName(StoreObjectIdentifier.Table(source.GetTableName()!, source.GetSchema()))!));
                requiresNestedTriggers |= property.ValueGenerated == ValueGenerated.OnAddOrUpdate;
            }
            string formula = rule.Translate(input => (input.Navigation == null ? "r" : references[input.Navigation.Name].Alias) + "." + columns[input]);
            string joins = string.Join("\n", references.Values.Select(reference =>
                $"LEFT JOIN {reference.Table} AS {reference.Alias} WITH (HOLDLOCK) ON {reference.Alias}.{reference.Key} = r.{reference.ForeignKey}"));
            string Update(string scope) => $"""
                UPDATE r SET {targetColumn} = calculated.amount
                FROM {owner} AS r
                {scope}
                {joins}
                CROSS APPLY (VALUES (CONVERT({target.GetColumnType()}, {formula}))) AS calculated(amount)
                WHERE EXISTS (SELECT r.{targetColumn} EXCEPT SELECT calculated.amount);
                """;
            string backfill = Update(string.Empty);
            IEnumerable<string> watched = columns.Where(pair => pair.Key.Navigation == null).Select(pair => pair.Value)
                .Concat(references.Values.Select(reference => reference.ForeignKey)).Append(targetColumn);
            List<SqlPreparedTriggers.Definition> definitions =
            [
                Create(sql, rule.Name, entity, watched, Update($"JOIN inserted AS i ON i.{key} = r.{key}"))
            ];

            foreach ((string name, Reference reference) in references)
            {
                IEnumerable<string> inputs = columns.Where(pair => pair.Key.Navigation?.Name == name).Select(pair => pair.Value);
                string dependencyName = rule.Name + "_" + name;
                if (dependencyName.Length > 128)
                {
                    throw new InvalidOperationException($"MaintainValue dependency trigger '{dependencyName}' exceeds 128 characters.");
                }
                definitions.Add(Create(sql, dependencyName, reference.Navigation.TargetEntityType, inputs,
                    Update($"JOIN inserted AS i ON i.{reference.Key} = r.{reference.ForeignKey}")));
            }
            return new SqlPreparedTriggers.Plan(definitions, backfill, requiresNestedTriggers);
        }

        /// <summary>Restricts updates to affected rows and columns and avoids firing another update for an equal value.</summary>
        private static SqlPreparedTriggers.Definition Create(ISqlGenerationHelper sql, string name, IEntityType entity, IEnumerable<string> inputs, string update)
        {
            string triggerName = sql.DelimitIdentifier(name, entity.GetSchema());
            string sourceName = sql.DelimitIdentifier(entity.GetTableName()!, entity.GetSchema());
            string guard = string.Join(" OR ", inputs.Distinct(StringComparer.Ordinal).Select(column => $"UPDATE({column})"));
            string create = $"""
                CREATE TRIGGER {triggerName} ON {sourceName} AFTER INSERT, UPDATE
                AS
                BEGIN
                    IF ROWCOUNT_BIG() = 0 RETURN;
                    SET NOCOUNT ON;
                    IF NOT ({guard}) RETURN;
                    {update}
                END
                """;
            return new SqlPreparedTriggers.Definition(triggerName, sourceName, create.ReplaceLineEndings("\n"));
        }
    }
}

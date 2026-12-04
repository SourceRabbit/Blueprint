// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database;
using Blueprint.Database.Sql.Triggers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Blueprint.Entities.Triggers.PreparedTriggers
{
    /// <summary>Maintains the stored depth of each row in a self-referencing hierarchy.</summary>
    /// <typeparam name="TEntity">The entity that stores the parent ID and depth.</typeparam>
    public sealed class PreparedTrigger_MaintainHierarchyLevel<TEntity> : BlueprintEntityTrigger where TEntity : BlueprintEntity
    {
        private readonly string fLevel;

        /// <summary>Defines a trigger that recalculates the levels of affected subtrees.</summary>
        /// <param name="name">The trigger name, unique within the entity's SQL schema.</param>
        /// <param name="parentID">The name of the nullable foreign key referencing another row of the same entity.</param>
        /// <param name="level">The name of the stored integer depth, with zero for a root.</param>
        /// <exception cref="ArgumentNullException">The name or a property name is null.</exception>
        /// <exception cref="ArgumentException">The trigger name is invalid or a property name is empty or consists only of white space.</exception>
        public PreparedTrigger_MaintainHierarchyLevel(string name, string parentID, string level)
            : base(name, parentID, [EBlueprintEntityTriggerConditions.Insert, EBlueprintEntityTriggerConditions.Update])
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(level);
            fLevel = level;
        }

        /// <summary>Installs the missing trigger and populates levels for the existing hierarchy.</summary>
        /// <param name="database">The SQL Server database with the hierarchy entity registered.</param>
        /// <remarks>Entity API writes to this table require a mapping configured to omit SQL Server's direct OUTPUT clause.</remarks>
        /// <exception cref="ArgumentNullException">The database is null.</exception>
        /// <exception cref="NotSupportedException">The database is not SQL Server.</exception>
        /// <exception cref="InvalidOperationException">Installation is requested inside another operation or a required mapping is missing or incompatible.</exception>
        public override void Install(BlueprintDatabase database)
        {
            setSqlStatement(SqlPreparedTriggers.Install(database, BuildSql));
        }

        /// <summary>Resolves the self-reference and builds set-based maintenance for the affected subtrees.</summary>
        /// <param name="context">The context containing the physical table and column mappings.</param>
        /// <returns>The qualified trigger and table names and the statements used during installation.</returns>
        private (string TriggerName, string SourceName, string Create, string Backfill) BuildSql(BlueprintDatabaseContext context)
        {
            ISqlGenerationHelper sql = context.GetService<ISqlGenerationHelper>();
            IEntityType entity = context.Model.FindEntityType(BlueprintDatabase.ResolveType<TEntity>(context))!;
            StoreObjectIdentifier table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
            IProperty parentKey = ResolveParentKey(entity);
            IProperty? levelProperty = entity.FindProperty(fLevel);
            if (levelProperty?.ClrType != typeof(int))
            {
                throw new InvalidOperationException($"Trigger '{Name}' requires a mapped integer level on '{typeof(TEntity).Name}.{fLevel}'.");
            }

            string name = sql.DelimitIdentifier(table.Name, table.Schema);
            string trigger = sql.DelimitIdentifier(Name, table.Schema);
            string id = sql.DelimitIdentifier(entity.FindPrimaryKey()!.Properties.Single().GetColumnName(table)!);
            string parent = sql.DelimitIdentifier(parentKey.GetColumnName(table)!);
            string level = sql.DelimitIdentifier(levelProperty.GetColumnName(table)!);

            const string declareNodes = """
                DECLARE @nodes TABLE (nodeID bigint PRIMARY KEY, parentID bigint NULL, wave int NOT NULL,
                    INDEX ix_parent NONCLUSTERED (parentID), INDEX ix_wave NONCLUSTERED (wave));
                """;
            // Every affected node has exactly one path from a boundary. A cycle has no boundary.
            string calculateLevels = $"""
                DECLARE @levels TABLE (nodeID bigint PRIMARY KEY, depth int NOT NULL);
                ;WITH depths AS (
                    SELECT n.nodeID, COALESCE(p.{level} + 1, 0) AS depth
                    FROM @nodes AS n
                    LEFT JOIN {name} AS p WITH (UPDLOCK, HOLDLOCK) ON p.{id} = n.parentID
                    WHERE NOT EXISTS (SELECT 1 FROM @nodes AS insideTree WHERE insideTree.nodeID = n.parentID)
                      AND (n.parentID IS NULL OR p.{id} IS NOT NULL)
                    UNION ALL
                    SELECT child.nodeID, d.depth + 1
                    FROM depths AS d JOIN @nodes AS child ON child.parentID = d.nodeID
                )
                INSERT @levels (nodeID, depth) SELECT nodeID, depth FROM depths OPTION (MAXRECURSION 0);
                IF EXISTS (SELECT nodeID FROM @nodes EXCEPT SELECT nodeID FROM @levels)
                    THROW 51001, 'MaintainHierarchyLevel requires a rooted hierarchy without cycles.', 1;
                UPDATE t SET {level} = d.depth
                FROM {name} AS t JOIN @levels AS d ON d.nodeID = t.{id}
                WHERE t.{level} <> d.depth;
                """;

            string create = $"""
                CREATE TRIGGER {trigger} ON {name} AFTER INSERT, UPDATE
                AS
                BEGIN
                    IF ROWCOUNT_BIG() = 0 RETURN;
                    SET NOCOUNT ON;
                    IF NOT (UPDATE({parent}) OR UPDATE({level})) RETURN;
                    {declareNodes}
                    INSERT @nodes (nodeID, parentID, wave)
                    SELECT i.{id}, i.{parent}, 0 FROM inserted AS i LEFT JOIN deleted AS d ON d.{id} = i.{id}
                    WHERE d.{id} IS NULL OR EXISTS (SELECT i.{parent}, i.{level} EXCEPT SELECT d.{parent}, d.{level});
                    IF @@ROWCOUNT = 0 RETURN;

                    DECLARE @wave int = 0;
                    WHILE 1 = 1
                    BEGIN
                        INSERT @nodes (nodeID, parentID, wave)
                        SELECT c.{id}, c.{parent}, @wave + 1
                        FROM @nodes AS n JOIN {name} AS c WITH (UPDLOCK, HOLDLOCK) ON c.{parent} = n.nodeID
                        WHERE n.wave = @wave AND NOT EXISTS (SELECT 1 FROM @nodes AS seen WHERE seen.nodeID = c.{id});
                        IF @@ROWCOUNT = 0 BREAK;
                        SET @wave += 1;
                    END;
                    {calculateLevels}
                END
                """;
            string backfill = $"""
                {declareNodes}
                INSERT @nodes (nodeID, parentID, wave) SELECT {id}, {parent}, 0 FROM {name};
                {calculateLevels}
                """;
            return (trigger, name, create.ReplaceLineEndings("\n"), backfill);
        }

        /// <summary>Resolves the nullable source property that references the entity's own primary key.</summary>
        /// <param name="entity">The registered hierarchy entity mapping.</param>
        /// <returns>The nullable, single-column parent foreign key.</returns>
        /// <exception cref="InvalidOperationException">The parent property does not map to the entity's own primary key.</exception>
        private IProperty ResolveParentKey(IEntityType entity)
        {
            IProperty? parent = entity.FindProperty(PropertyName);
            if (parent?.ClrType == typeof(long?))
            {
                foreach (IForeignKey foreignKey in entity.FindForeignKeys([parent]))
                {
                    if (foreignKey.PrincipalEntityType == entity && foreignKey.PrincipalKey.IsPrimaryKey())
                    {
                        return parent;
                    }
                }
            }
            throw new InvalidOperationException($"Trigger '{Name}' requires a nullable self-referencing foreign key on '{typeof(TEntity).Name}.{PropertyName}'.");
        }
    }
}

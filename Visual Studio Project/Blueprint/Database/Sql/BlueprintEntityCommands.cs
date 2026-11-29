// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database.Queries;
using Blueprint.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using System.Data;
using System.Linq.Expressions;

namespace Blueprint.Database.Sql
{
    /// <summary>Persists entity changes immediately through SQL and invalidates cached snapshots.</summary>
    /// <typeparam name="TEntity">The registered entity class.</typeparam>
    internal sealed class BlueprintEntityCommands<TEntity> where TEntity : BlueprintEntity
    {
        private readonly long fLanguage;

        /// <summary>Binds write operations to a validated entity type and language.</summary>
        /// <param name="language">The language used by predicate deletes.</param>
        internal BlueprintEntityCommands(long language)
        {
            fLanguage = language;
        }

        /// <summary>Inserts an entity and populates its ID when it is zero.</summary>
        /// <param name="entity">The entity to persist.</param>
        /// <returns>The number of rows inserted.</returns>
        public int Insert(TEntity entity)
        {
            ArgumentNullException.ThrowIfNull(entity);
            return Insert(new[] { entity });
        }

        /// <summary>Inserts entities in one SaveChanges call with new IDs from database sequences.</summary>
        /// <param name="entities">The entities to persist.</param>
        /// <returns>The number of inserted rows.</returns>
        /// <exception cref="DbUpdateException">Insertion fails or a key constraint is violated.</exception>
        /// <exception cref="ArgumentException">A new entity already has an ID assigned.</exception>
        public int Insert(IEnumerable<TEntity> entities)
        {
            ArgumentNullException.ThrowIfNull(entities);
            BlueprintDatabase database = BlueprintDatabase.ACTIVE_INSTANCE;
            return database.ExecuteOperation(context =>
            {
                List<TEntity> items = ValidateEntities(context, entities);
                if (items.Any(entity => entity.ID != 0))
                {
                    throw new ArgumentException("New entities must have ID = 0. The database generates their IDs during insertion.", nameof(entities));
                }
                return SaveNewEntities(database, context, items);
            });
        }

        /// <summary>Obtains IDs from the entity's SQL sequence before preparing and publishing the new rows.</summary>
        /// <param name="entities">New independent entities.</param>
        /// <param name="prepare">Preparation that must finish before any row becomes visible.</param>
        /// <returns>The number of inserted rows.</returns>
        /// <exception cref="ArgumentException">The inputs contain duplicate or non-new entities.</exception>
        /// <exception cref="InvalidOperationException">The operation is nested or preparation changed an ID.</exception>
        internal async Task<int> InsertWithReservedIDsAsync(IReadOnlyList<TEntity> entities, Func<IReadOnlyList<long>, Task> prepare)
        {
            ArgumentNullException.ThrowIfNull(entities);
            ArgumentNullException.ThrowIfNull(prepare);
            BlueprintDatabase database = BlueprintDatabase.ACTIVE_INSTANCE;
            if (database.IsExecutingOperation || System.Transactions.Transaction.Current != null)
            {
                throw new InvalidOperationException("Reserve IDs outside an existing database operation or transaction.");
            }
            if (entities.Count == 0)
            {
                return 0;
            }
            TEntity[] items = entities.ToArray();
            long[] ids = database.ExecuteOperation(context =>
            {
                ValidateEntities(context, items);
                if (items.Any(item => item.ID != 0) || items.Distinct(ReferenceEqualityComparer.Instance).Count() != items.Length)
                {
                    throw new ArgumentException("Each reserved ID needs a distinct new entity.", nameof(entities));
                }
                IEntityType type = context.Model.FindEntityType(items[0].GetType())!;
                string sequence = context.GetService<ISqlGenerationHelper>().DelimitIdentifier(type.GetTableName() + "_ID", type.GetSchema());
                SqlParameter first = new SqlParameter("@first", SqlDbType.Variant) { Direction = ParameterDirection.Output };
                context.Database.ExecuteSqlRaw("EXEC sys.sp_sequence_get_range @sequence_name=@sequence, @range_size=@count, @range_first_value=@first OUTPUT",
                    new SqlParameter("@sequence", sequence), new SqlParameter("@count", (long)items.Length), first);
                long start = (long)first.Value;
                return Enumerable.Range(0, items.Length).Select(index => checked(start + index)).ToArray();
            });

            await prepare(Array.AsReadOnly(ids)).ConfigureAwait(false);
            return database.ExecuteOperation(context =>
            {
                if (items.Any(item => item.ID != 0))
                {
                    throw new InvalidOperationException("Preparation must leave entity IDs at zero.");
                }
                for (int index = 0; index < items.Length; index++)
                {
                    items[index].ID = ids[index];
                }
                try
                {
                    return SaveNewEntities(database, context, items);
                }
                catch
                {
                    foreach (TEntity item in items)
                    {
                        item.ID = 0;
                    }
                    throw;
                }
            });
        }

        /// <summary>Saves the supplied new rows together and releases tracked state after the attempt.</summary>
        /// <param name="database">The owning database and cache.</param>
        /// <param name="context">The current SQL context.</param>
        /// <param name="items">The validated new entities.</param>
        /// <returns>The number of rows saved.</returns>
        /// <exception cref="DbUpdateException">SQL Server rejected the insert.</exception>
        private static int SaveNewEntities(BlueprintDatabase database, BlueprintDatabaseContext context, IEnumerable<TEntity> items)
        {
            try
            {
                foreach (TEntity entity in items)
                {
                    context.Entry(entity).State = EntityState.Added;
                }
                return context.SaveChanges();
            }
            finally
            {
                context.ChangeTracker.Clear();
                database.InvalidateCache();
            }
        }

        /// <summary>Updates a row using its full primary key.</summary>
        /// <param name="entity">The entity with new values.</param>
        /// <returns>One if the row was found; otherwise zero.</returns>
        public int Update(TEntity entity)
        {
            ArgumentNullException.ThrowIfNull(entity);
            return Update(new[] { entity });
        }

        /// <summary>Updates existing rows and all their translations using the unique ID.</summary>
        /// <param name="entities">The entities with new values.</param>
        /// <returns>The number of rows updated.</returns>
        /// <exception cref="DbUpdateException">The update fails.</exception>
        public int Update(IEnumerable<TEntity> entities)
        {
            ArgumentNullException.ThrowIfNull(entities);
            BlueprintDatabase database = BlueprintDatabase.ACTIVE_INSTANCE;
            return database.ExecuteOperation(context =>
            {
                List<TEntity> items = ValidateEntities(context, entities);
                Type concreteType = BlueprintDatabase.ResolveType<TEntity>(context);
                IReadOnlyList<IProperty> keys = context.Model.FindEntityType(concreteType)!.FindPrimaryKey()!.Properties;
                List<(TEntity Source, object Stored)> updated = new List<(TEntity Source, object Stored)>();
                try
                {
                    foreach (TEntity entity in items)
                    {
                        object?[] values = keys.Select(key => key.PropertyInfo!.GetValue(entity)).ToArray();
                        object? stored = context.Find(concreteType, values);
                        if (stored == null)
                        {
                            continue;
                        }
                        EntityEntry entry = context.Entry(stored);
                        entry.CurrentValues.SetValues(entity);
                        foreach (IProperty property in entry.Metadata.GetProperties().Where(property => property.IsConcurrencyToken))
                        {
                            entry.Property(property.Name).OriginalValue = property.PropertyInfo!.GetValue(entity);
                        }
                        entry.State = EntityState.Modified;
                        updated.Add((entity, stored));
                    }
                    int count = context.SaveChanges();
                    foreach ((TEntity source, object stored) in updated)
                    {
                        foreach (IProperty property in context.Entry(stored).Metadata.GetProperties().Where(property => property.ValueGenerated != ValueGenerated.Never))
                        {
                            property.PropertyInfo!.SetValue(source, property.PropertyInfo.GetValue(stored));
                        }
                    }
                    return count;
                }
                finally
                {
                    context.ChangeTracker.Clear();
                    database.InvalidateCache();
                }
            });
        }

        /// <summary>Deletes matching rows directly in SQL Server, translating multilingual reads and explicit text searches.</summary>
        /// <param name="predicate">The required delete filter.</param>
        /// <returns>The number of rows deleted.</returns>
        public int Delete(Expression<Func<TEntity, bool>> predicate)
        {
            ArgumentNullException.ThrowIfNull(predicate);
            BlueprintDatabase database = BlueprintDatabase.ACTIVE_INSTANCE;
            return database.ExecuteOperation(context =>
            {
                _ = context.EntityTypes.getLanguage(fLanguage);
                Expression translated = new MultilingualQuery(fLanguage, context.EntityTypes.DefaultLanguageID).Visit(predicate)!;
                Expression<Func<TEntity, bool>> filter = (Expression<Func<TEntity, bool>>)new TextSearchQuery().Visit(translated)!;
                try
                {
                    return context.Query<TEntity>().Where(filter).ExecuteDelete();
                }
                finally
                {
                    database.InvalidateCache();
                }
            });
        }

        /// <summary>Validates types before ID generation or persistence begins.</summary>
        /// <param name="context">The active context.</param>
        /// <param name="entities">The entities that will be persisted.</param>
        /// <returns>The validated entities.</returns>
        /// <exception cref="ArgumentException">An entity is null or was not generated by BlueprintDatabase.</exception>
        private static List<TEntity> ValidateEntities(BlueprintDatabaseContext context, IEnumerable<TEntity> entities)
        {
            Type type = BlueprintDatabase.ResolveType<TEntity>(context);
            List<TEntity> items = entities.ToList();
            if (items.Any(entity => entity == null || entity.GetType() != type))
            {
                throw new ArgumentException("Entities must be created through their Entity API Create() method.", nameof(entities));
            }
            return items;
        }

    }
}

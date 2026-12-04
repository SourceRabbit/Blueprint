# Entity Triggers

Declare a trigger in C# when a stored value must stay in sync with other rows or columns. SQL Server applies the rule in the same transaction as the write, including writes from another SQL client. A rollback also rolls back the change made by the trigger.

## Contents

- [Declare a trigger](#declare-a-trigger)
- [Prepared count trigger](#prepared-count-trigger)
- [Prepared hierarchy-level trigger](#prepared-hierarchy-level-trigger)
- [Prepared value trigger](#prepared-value-trigger)
- [Prepared value-history trigger](#prepared-value-history-trigger)
- [Prepared parent minimum trigger](#prepared-parent-minimum-trigger)
- [Prepared first-value trigger](#prepared-first-value-trigger)
- [Registration and existing rows](#registration-and-existing-rows)
- [Related topics](#related-topics)

## Declare a trigger

Override `getDatabaseTriggers()` on the source entity and return a `List<BlueprintEntityTrigger>`. SQL Server registration discovers the lists on registered entities and their mapped relationships, then installs each list in order after creating the schema. Use a trigger name that is unique within its SQL schema. For EF writes to a table with triggers, set `UseSqlOutputClause = false` on its `[Entity]` attribute.

The examples below are independent models and use these common imports.

```csharp
using Blueprint.Entities;
using Blueprint.Entities.Annotations;
using Blueprint.Entities.Triggers;
using Microsoft.EntityFrameworkCore;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations.Schema;
```

## Prepared count trigger

Use `PreparedTrigger_MaintainCount<TSource, TTarget>` on the entity whose rows you want to count. Here each product with a `BrandID` contributes one to that brand’s `ProductsCount`. A product with a null `BrandID` contributes zero. Moving a product to another brand decrements the old brand and increments the new one. Deleting the product removes its contribution.

```csharp
using Blueprint.Entities.Triggers.PreparedTriggers;

[Entity("Brands")]
public abstract class Brand : BlueprintEntityDB
{
    [DefaultValue(0), DatabaseGenerated(DatabaseGeneratedOption.Computed)]
    public abstract int ProductsCount { get; }
}

[Entity("Products", UseSqlOutputClause = false)]
public abstract class Product : BlueprintEntityDB
{
    /// <summary>Defines the trigger that maintains each brand's product count.</summary>
    /// <returns>The prepared count trigger.</returns>
    public override List<BlueprintEntityTrigger> getDatabaseTriggers()
    {
        return [new PreparedTrigger_MaintainCount<Product, Brand>("TR_Products_BrandProductsCount", nameof(BrandID), nameof(Brand.ProductsCount))];
    }

    public abstract long? BrandID { get; set; }

    [ForeignKey(nameof(BrandID))]
    public abstract Brand? Brand { get; set; }

    public abstract bool IsActive { get; set; }
}
```

The foreign key must be a mapped `long` or `long?` referencing the target ID. Declare the stored `int` counter with the attributes shown to configure its zero default and database-generated value.

Register the source contract on an initialized SQL Server database. The mapped reference brings in `Brand`.

```csharp
database.RegisterEntities(typeof(Product));
```

The first installation creates the trigger and counts existing rows in one transaction. Repeating the call with the same trigger name on the same table leaves the existing trigger and counts in place. To take over the same count from an earlier application version, use the existing SQL trigger name. Apply a schema migration when changing the installed definition or renaming the trigger.

By default, the trigger counts every assigned product. The optional `include` predicate can restrict the count to active products. It supports comparisons of mapped, non-nullable Boolean, enum and integer properties with literals, combined with `&&`, `||` and `!`.

Bulk writes must fire triggers to update the count.

## Prepared hierarchy-level trigger

Use `PreparedTrigger_MaintainHierarchyLevel<TEntity>` for a tree with a nullable `long` foreign key to the same entity and a stored `int` level. Expose the level as a getter with `[DefaultValue(0), DatabaseGenerated(DatabaseGeneratedOption.Computed)]`. Import `Blueprint.Entities.Triggers.PreparedTriggers` and place this method inside `Category`.

```csharp
/// <summary>Defines the trigger that maintains the category hierarchy levels.</summary>
/// <returns>The prepared hierarchy-level trigger.</returns>
public override List<BlueprintEntityTrigger> getDatabaseTriggers()
{
    return [new PreparedTrigger_MaintainHierarchyLevel<Category>("TR_Categories_Level", nameof(ParentID), nameof(Level))];
}
```

Register `Category` to install its trigger. The first installation calculates levels for existing rows in the same transaction that creates the trigger. An existing cycle causes installation to roll back.

A root has level zero. Inserting a node or changing its parent updates the depth of the affected subtree in the same transaction. Multi-row operations use the final parent relationships, including moves that affect overlapping subtrees. A cyclic change fails and rolls back. Ordinary edits to unrelated columns leave the levels in place.

## Prepared value trigger

Use `PreparedTrigger_MaintainValue<TEntity>` on the entity that stores the result. Pass the destination property name and the calculation as a C# expression. The two rules below form a chain. The VAT category derives its multiplier from the rate. The product multiplies its net price by the multiplier of its assigned category.

```csharp
using Blueprint.Entities.Triggers.PreparedTriggers;
using System;
using System.Linq.Expressions;

[Entity("ProductVatCategories", UseSqlOutputClause = false)]
public abstract class ProductVatCategory : BlueprintEntityDB
{
    /// <summary>Defines the trigger that converts the VAT percentage into a price multiplier.</summary>
    /// <returns>The prepared multiplier trigger.</returns>
    public override List<BlueprintEntityTrigger> getDatabaseTriggers()
    {
        ParameterExpression category = Expression.Parameter(typeof(ProductVatCategory), "category");
        BinaryExpression fraction = Expression.Divide(Expression.Property(category, nameof(Rate)), Expression.Constant(100m));
        UnaryExpression formula = Expression.Convert(Expression.Add(Expression.Constant(1m), fraction), typeof(decimal?));
        return [new PreparedTrigger_MaintainValue<ProductVatCategory>("TR_ProductVatCategories_PriceMultiplier", nameof(PriceMultiplier),
            Expression.Lambda<Func<ProductVatCategory, decimal?>>(formula, category))];
    }

    [Precision(5, 2)]
    public abstract decimal Rate { get; set; }

    [Precision(5, 4), DefaultValue(typeof(decimal), "1")]
    [DatabaseGenerated(DatabaseGeneratedOption.Computed)]
    public abstract decimal PriceMultiplier { get; }
}

[Entity("Products", UseSqlOutputClause = false)]
public abstract class Product : BlueprintEntityDB
{
    /// <summary>Defines the trigger that calculates the price including VAT.</summary>
    /// <returns>The prepared price trigger.</returns>
    public override List<BlueprintEntityTrigger> getDatabaseTriggers()
    {
        ParameterExpression product = Expression.Parameter(typeof(Product), "product");
        MemberExpression multiplier = Expression.Property(Expression.Property(product, nameof(VatCategory)), nameof(ProductVatCategory.PriceMultiplier));
        BinaryExpression formula = Expression.Multiply(Expression.Property(product, nameof(NetPrice)), Expression.Convert(multiplier, typeof(decimal?)));
        return [new PreparedTrigger_MaintainValue<Product>("TR_Products_PriceWithVAT", nameof(PriceWithVAT),
            Expression.Lambda<Func<Product, decimal?>>(formula, product))];
    }

    [Precision(18, 2)]
    public abstract decimal? NetPrice { get; set; }

    public abstract long VatCategoryID { get; set; }

    [ForeignKey(nameof(VatCategoryID))]
    public abstract ProductVatCategory VatCategory { get; set; }

    [Precision(18, 2), DatabaseGenerated(DatabaseGeneratedOption.Computed)]
    public abstract decimal? PriceWithVAT { get; }
}
```

Register the entities with the multiplier source first.

```csharp
database.RegisterEntities(typeof(ProductVatCategory), typeof(Product));
```

Each call installs the missing primary and dependency triggers for its formula and backfills existing rows in one transaction. The product rule installs its primary trigger on `Products` and a dependency trigger on `ProductVatCategories`. `SqlStatement` exposes the primary definition. Entity API writes to these tables require mappings that disable SQL Server's direct `OUTPUT` clause.

With a net price of `100.00` and a rate of `24.00`, the stored price is `124.00`. Updating just the category’s `Rate` to `13.00` changes its `PriceMultiplier` to `1.1300` and the product’s `PriceWithVAT` to `113.00`. The same update reaches every product in that category. Changing a single product’s net price or assigning it a different VAT category recalculates that product’s price. SQL Server’s `nested triggers` option must be enabled for chained rules.

The formula supports decimal literals, stored `decimal` or `decimal?` properties on the entity or a direct reference, and the operators `+`, `-`, `*` and `/`. SQL Server rounds the result to the destination column’s scale. A null net price produces a null result and a zero net price produces `0.00`. Give a required generated column a database default for the initial insert, as shown on `PriceMultiplier`. Keep dependencies between separately installed rules acyclic.

## Prepared value-history trigger

Use `PreparedTrigger_MaintainValueHistory<TSource, THistory>` to record each day's last changed value in UTC. Import `Blueprint.Entities.Triggers.PreparedTriggers` and place this method inside `Product`.

```csharp
/// <summary>Defines the daily history of changes to the product's net price.</summary>
/// <returns>The prepared value-history trigger.</returns>
public override List<BlueprintEntityTrigger> getDatabaseTriggers()
{
    return [new PreparedTrigger_MaintainValueHistory<Product, ProductPriceHistory>(
        name: "TR_Products_DailyNetPriceHistory",
        sourceValue: nameof(NetPrice),
        historyForeignKey: nameof(ProductPriceHistory.ProductID),
        historyDate: nameof(ProductPriceHistory.PriceDate),
        historyValue: nameof(ProductPriceHistory.NetPrice))];
}
```

Register both entities. Give the history entity a required foreign key to the source ID, a mapped `DateOnly` column, a unique index on those two columns, and a single writer rule. Use the same SQL type for both value columns, and make the history value nullable if the source value is nullable.

History starts with the first update that changes the value, including a change to or from `null`. The trigger writes the new value for today in UTC and fills a missing yesterday row with the value just before the update. Further changes on the same UTC date replace today's value and preserve any existing yesterday row. These writes run in the source update's transaction. Installation creates a missing trigger and preserves existing history rows.

For decimal values, add `minimumTarget: nameof(Lowest30DaysNetPrice)` and `minimumDays: 30` to store the minimum on the source entity. Declare the nullable decimal property with `[DatabaseGenerated(DatabaseGeneratedOption.Computed)]` and the same SQL precision and scale as the source value. The window includes the current value for today and the recorded values from the preceding 29 UTC dates. The calculation ignores `null` values and stores `null` if there is no value in the window.

A new source row has empty history and a null minimum until its watched value changes. The passage of time alone does not run this trigger.

## Prepared parent minimum trigger

Use `PreparedTrigger_MaintainParentMinimum<TSource, TParent>` on a dated child entity to maintain a nullable decimal minimum on its parent. Specify the decimal value, the foreign key to the parent ID, the stored UTC `DateOnly` date, and the target with the same SQL precision and scale. Return the prepared trigger from the child's `getDatabaseTriggers()`. For a child table written through the Entity API, set `UseSqlOutputClause = false` on its `[Entity]` attribute.

The rule uses three SQL triggers named by appending `_Insert`, `_Update`, and `_Delete` to the supplied name. When a row moves, both parents are recalculated. Null values are ignored and the stored minimum becomes null when the window contains no non-null values. Use `days: 30, includeToday: false` to count the dates from 29 days ago through yesterday. The first installation recalculates existing parents. The passage of time alone does not run this trigger.

## Prepared first-value trigger

Use `PreparedTrigger_MaintainFirstValue<TSource, TTarget>` on a child entity to store a value from its first row on the parent. The following method belongs inside `ProductPhoto` and copies the first photo's URL into `Product.PrimaryImageURL`. Import `Blueprint.Entities.Triggers.PreparedTriggers`.

```csharp
/// <summary>Defines how to maintain the first photo's URL on each product.</summary>
/// <returns>The prepared first-value trigger.</returns>
public override List<BlueprintEntityTrigger> getDatabaseTriggers()
{
    return [new PreparedTrigger_MaintainFirstValue<ProductPhoto, Product>(
        "TR_ProductPhotos_PrimaryImageURL", nameof(ProductID), nameof(SortOrder), nameof(URL), nameof(Product.PrimaryImageURL))];
}
```

Use a foreign key to the parent ID, a mapped integer sort column, and compatible mapped scalar columns for the value and the nullable target. Give the target a getter and mark it with `[DatabaseGenerated(DatabaseGeneratedOption.Computed)]`. The trigger sorts ascending by the specified column and then by the source ID. If the parent has no source rows, it stores `null`.

Register `ProductPhoto` to install its trigger. The first installation populates existing products in the same transaction that creates the trigger. Subsequent inserts, updates, and deletes recalculate the affected parents. Moving a row refreshes both parents.

## Registration and existing rows

Registration creates missing triggers. The count, first-value, hierarchy-level, calculated-value and parent minimum rules also populate existing rows when they install. The value-history rule begins recording with the first qualifying change after installation. Prepared triggers also support explicit `Install(database)` calls for registered entities. Manage any trigger already present in the database with an explicit SQL migration when its definition needs to change. [Schema Synchronization](Database-SchemaSynchronization.md)

## Related topics

[Data Annotations](Entitites-DataAnnotations.md) · [Relationships](Entitites-Relationships.md) · [Transactions](Database-Transactions.md)

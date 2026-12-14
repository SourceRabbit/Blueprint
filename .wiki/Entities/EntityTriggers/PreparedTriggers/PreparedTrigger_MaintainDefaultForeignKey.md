# PreparedTrigger_MaintainDefaultForeignKey

Use `PreparedTrigger_MaintainDefaultForeignKey<TSource, TTarget>` when a parent stores one choice from a collection of assignments. For example, a product can appear in several categories and use one of them for pricing. A manual selection stays in effect while the product belongs to that category.

## Declare the rule

Import `Blueprint.Entities.Triggers.PreparedTriggers` alongside the [common imports](../Entitites-EntityTriggers.md#declare-a-trigger). Put this override in `ProductCategoryAssignment`, the entity that links a product to a category. Set `UseSqlOutputClause = false` on its `[Entity]` attribute.

```csharp
/// <summary>
/// Maintains each product's selected category as assignments change.
/// </summary>
/// <returns>The assignment triggers to install during registration.</returns>
public override List<BlueprintEntityTrigger> getDatabaseTriggers()
{
    return [new PreparedTrigger_MaintainDefaultForeignKey<ProductCategoryAssignment, Product>(
        "TR_ProductCategoryAssignments_DefaultCategory", nameof(ProductID), nameof(ProductCategoryID),
        nameof(Product.DefaultCategoryID), changeFlag: nameof(Product.NetBasketPriceHasChanged))];
}
```

The example requires two mapped references on the assignment, one to `Product` and one to `ProductCategory`. On `Product`, map `DefaultCategoryID` as a writable `long?` reference to `ProductCategory`. The example also uses a stored `bool` named `NetBasketPriceHasChanged`. Omit `changeFlag` if no other process needs to react to a replacement.

## Constructor parameters

All parameters name C# properties except for the SQL trigger name. Blueprint resolves mapped table and column names at installation.

| Parameter | Type | Meaning |
| --- | --- | --- |
| `name` | `string` | Trigger name unique in the source schema. |
| `foreignKey` | `string` | Source foreign key referencing the ID of the distinct parent entity. |
| `value` | `string` | Required source foreign key identifying an available choice. |
| `target` | `string` | Writable nullable foreign key on the parent referencing the same principal key as `value`. |
| `orderBy` | `string` | Ascending `int` or `long` source property for replacements. Defaults to `ID`. Ties use the assignment ID. |
| `changeFlag` | `string?` | Optional writable Boolean on the parent. Defaults to `null`. The rule sets it to true when it changes the selection. The application clears it. |

## Selection and installation

Register the source entity to install the SQL Server trigger. The first installation also repairs missing and invalid defaults in the same transaction. Calling `Install(database)` again leaves an existing trigger and its data alone. Incompatible mappings raise `InvalidOperationException`.

An insert, update or delete checks the affected parents, including both parents when a link moves. A valid selection remains unchanged, even if a different assignment now sorts first. With no valid selection, the rule takes the first available value or clears the column if no assignment remains. It skips unchanged parent rows.

| Action | Available categories in assignment ID order | Selected category |
| --- | --- | --- |
| Assign A, then B | A, B | A |
| Select B on the product | A, B | B |
| Assign C | A, B, C | B |
| Remove B | A, C | A |
| Remove A and C together | None | `null` |

The trigger runs on the assignment table. Validate direct changes to the parent in your application. If a parent already names a category that you plan to assign in a sequence of separate statements, insert that assignment first. Each statement evaluates the links available at that point. Read the parent again to see changes made by SQL Server.

## Related topics

[Entity triggers](../Entitites-EntityTriggers.md) · [Relationships](../../Entitites-Relationships.md) · [MaintainFirstValue](PreparedTrigger_MaintainFirstValue.md) · [Transactions](../../../Database/Database-Transactions.md)

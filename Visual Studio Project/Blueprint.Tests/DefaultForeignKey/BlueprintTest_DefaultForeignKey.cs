// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using Blueprint.Database;
using Blueprint.Database.TransactionFactory;
using Blueprint.Entities;
using Blueprint.Entities.Annotations;
using Blueprint.Entities.Triggers.PreparedTriggers;
using Blueprint.Fundamentals;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics;

namespace Blueprint.Tests.DefaultForeignKey
{
    /// <summary>
    /// Checks the selected category before and after changes to product assignments.
    /// </summary>
    public sealed class BlueprintTest_DefaultForeignKey : BlueprintTest
    {
        /// <summary>
        /// Creates the default foreign key test.
        /// </summary>
        /// <param name="connectionString">The runner's SQL Server connection string.</param>
        public BlueprintTest_DefaultForeignKey(string connectionString) : base(connectionString)
        {
        }

        /// <summary>
        /// Installs the rule on existing assignments, then exercises manual and automatic selections.
        /// </summary>
        /// <returns>The elapsed test time in milliseconds.</returns>
        /// <exception cref="InvalidOperationException">The selected category or change flag is incorrect.</exception>
        /// <exception cref="Microsoft.Data.SqlClient.SqlException">The test database cannot be initialized or removed.</exception>
        public override long Run()
        {
            DeleteDB();
            InitializeDB([typeof(Assignment)], [new BlueprintLanguage(1, string.Empty)]);
            try
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                Category a = Category.Create();
                Category b = Category.Create();
                Category c = Category.Create();
                Category.Insert([a, b, c]);
                Product product = Product.Create();
                Product.Insert(product);
                Assignment first = Assign(product, a);
                Assignment second = Assign(product, b);

                BlueprintDatabase database = BlueprintDatabase.ACTIVE_INSTANCE;
                PreparedTrigger_MaintainDefaultForeignKey<Assignment, Product> rule =
                    new PreparedTrigger_MaintainDefaultForeignKey<Assignment, Product>("TR_DefaultCategory",
                        nameof(Assignment.ProductID), nameof(Assignment.CategoryID), nameof(Product.DefaultCategoryID),
                        changeFlag: nameof(Product.Changed));
                rule.Install(database);
                product = CheckDefault(a.ID, true);
                product.DefaultCategoryID = b.ID;
                product.Changed = false;
                Product.Update(product);
                rule.Install(database);
                Assignment third = Assign(product, c);
                CheckDefault(b.ID, false);

                DeleteAssignment(second);
                CheckDefault(a.ID, true);
                first.CategoryID = b.ID;
                Assignment.Update(first);
                CheckDefault(b.ID, true);
                DeleteAssignment(first);
                CheckDefault(c.ID, true);
                DeleteAssignment(third);
                CheckDefault(null, true);
                Assign(product, a);
                CheckDefault(a.ID, true);
                return stopwatch.ElapsedMilliseconds;
            }
            finally
            {
                DeleteDB();
            }
        }

        /// <summary>
        /// Inserts one assignment using existing parent and category keys.
        /// </summary>
        /// <param name="product">The product receiving the assignment.</param>
        /// <param name="category">The available category.</param>
        /// <returns>The new assignment.</returns>
        private static Assignment Assign(Product product, Category category)
        {
            Assignment link = Assignment.Create();
            link.ProductID = product.ID;
            link.CategoryID = category.ID;
            Assignment.Insert(link);
            return link;
        }

        /// <summary>
        /// Deletes a single persisted link.
        /// </summary>
        /// <param name="link">The assignment to remove.</param>
        private static void DeleteAssignment(Assignment link)
        {
            DatabaseTransactionFactory factory = BlueprintDatabase.ACTIVE_INSTANCE.TransactionFactory;
            DatabaseTransaction batch = factory.CreateNewTransaction();
            batch.AddDelete(link);
            factory.ExecuteTransactionAsync(batch).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Reads the stored product again to observe changes made by SQL Server.
        /// </summary>
        /// <param name="expected">The expected category ID, or null when no assignment remains.</param>
        /// <param name="changed">The expected state of the change flag.</param>
        /// <returns>The stored product.</returns>
        /// <exception cref="InvalidOperationException">The stored selection or flag differs from the expected value.</exception>
        private static Product CheckDefault(long? expected, bool changed)
        {
            Product? product = Product.SingleOrDefault();
            if (product == null || product.DefaultCategoryID != expected || product.Changed != changed)
            {
                throw new InvalidOperationException($"Expected category {expected} and flag {changed}, found {product?.DefaultCategoryID} and {product?.Changed}.");
            }
            return product;
        }

        /// <summary>
        /// The database reserved for this test.
        /// </summary>
        protected override string DatabaseName
        {
            get
            {
                return "BlueprintDefaultForeignKeyTest";
            }
        }
    }

    [Entity("Categories")]
    public abstract class Category : BlueprintEntityDB
    {
    }

    [Entity("Products")]
    public abstract class Product : BlueprintEntityDB
    {
        public abstract long? DefaultCategoryID { get; set; }
        [ForeignKey(nameof(DefaultCategoryID))]
        public abstract Category? DefaultCategory { get; set; }
        public abstract bool Changed { get; set; }
    }

    [Entity("Assignments", UseSqlOutputClause = false)]
    public abstract class Assignment : BlueprintEntityDB
    {
        public abstract long ProductID { get; set; }
        [ForeignKey(nameof(ProductID))]
        public abstract Product Product { get; set; }
        public abstract long CategoryID { get; set; }
        [ForeignKey(nameof(CategoryID))]
        public abstract Category Category { get; set; }
    }
}

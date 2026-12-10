using Blueprint.Entities;
using Blueprint.Entities.Annotations;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Blueprint.Tests.DeleteEntitiesPerformance
{
    /// <summary>
    /// Defines the product data used by the product deletion test.
    /// </summary>
    [Entity("Products")]
    public abstract class Product : BlueprintEntityDB
    {
        [Multilingual, MaxLength(64)]
        public abstract string Title { get; set; }

        [Multilingual, MaxLength(128)]
        public abstract string ShortDescription { get; set; }

        [Multilingual]
        public abstract string Description { get; set; }

        [Precision(18, 2)]
        public abstract decimal Price { get; set; }

        public abstract int VATPercent { get; set; }

        [Precision(18, 2)]
        public abstract decimal PriceWithVAT { get; set; }

        [Column(TypeName = "datetime2(0)")]
        public abstract DateTime DateTimeInsertedUTC { get; set; }
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StockFlow.Domain.Common;

namespace StockFlow.Infrastructure.Persistence.Configurations;

internal static class ConfigurationHelpers
{
    /// <summary>Standard RowVersion column (BR-GEN-06).</summary>
    public static void HasRowVersion<T>(this EntityTypeBuilder<T> b) where T : class, IHasRowVersion =>
        b.Property(e => e.RowVersion).IsRowVersion();

    public static PropertyBuilder<decimal> Amount(this PropertyBuilder<decimal> p) => p.HasPrecision(18, 2);

    public static PropertyBuilder<decimal> Percent(this PropertyBuilder<decimal> p) => p.HasPrecision(5, 2);

    public static PropertyBuilder Varchar(this PropertyBuilder p, int length) => p.HasMaxLength(length).IsUnicode(false);

    /// <summary>Check constraint "Col BETWEEN min AND max" for a tinyint enumeration.</summary>
    public static string EnumRange(string column, int min, int max) => $"[{column}] BETWEEN {min} AND {max}";
}

internal static class DefaultValueExtensions
{
    /// <summary>
    /// Column DEFAULT in the schema, but EF always sends the entity's value (ValueGeneratedNever), so a CLR value
    /// equal to the type default (false, 0) is stored as-is instead of being replaced by the database default.
    /// </summary>
    public static PropertyBuilder<T> HasDbDefault<T>(this PropertyBuilder<T> p, object value) =>
        p.HasDefaultValue(value).ValueGeneratedNever();
}

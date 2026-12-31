using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kupro.Api.Data;

internal static class JsonColumns
{
    /// <summary>Keeps a list of records as <c>jsonb</c>, compared by value.</summary>
    public static PropertyBuilder<IReadOnlyList<T>> HasJsonList<T>(this PropertyBuilder<IReadOnlyList<T>> property) where T : notnull =>
        property.HasColumnType("jsonb").HasConversion(
            list => JsonSerializer.Serialize(list, JsonSerializerOptions.Web),
            json => JsonSerializer.Deserialize<List<T>>(json, JsonSerializerOptions.Web)!,
            new ValueComparer<IReadOnlyList<T>>(
                (a, b) => a == b || (a != null && b != null && a.SequenceEqual(b)), list => list.Aggregate(0, HashCode.Combine), list => list.ToList()));
}

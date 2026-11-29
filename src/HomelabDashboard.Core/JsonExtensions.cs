using System.Text.Json;

namespace HomelabDashboard.Core;

/// <summary>
/// Tolerant JSON readers: third-party APIs (Pi-hole, wg-easy) add, rename and drop fields between
/// releases, so a missing field becomes null instead of an exception that blanks the whole card.
/// </summary>
internal static class JsonExtensions
{
    public static JsonElement GetPropertyOrDefault(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    public static long? GetInt64OrNull(this JsonElement element, string name)
    {
        var value = element.GetPropertyOrDefault(name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var result) ? result : null;
    }

    public static double? GetDoubleOrNull(this JsonElement element, string name)
    {
        var value = element.GetPropertyOrDefault(name);
        return value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
    }

    public static string? GetStringOrNull(this JsonElement element, string name)
    {
        var value = element.GetPropertyOrDefault(name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    public static bool? GetBoolOrNull(this JsonElement element, string name)
    {
        var value = element.GetPropertyOrDefault(name);
        return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
    }
}

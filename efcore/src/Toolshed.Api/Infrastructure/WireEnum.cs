using System.Reflection;
using System.Text.Json.Serialization;

namespace Toolshed.Api.Infrastructure;

/// <summary>Maps enum values to and from their spec strings ([JsonStringEnumMemberName]).</summary>
public static class WireEnum
{
    public static string Name<T>(T value) where T : struct, Enum => Cache<T>.ToName[value];

    public static bool TryParse<T>(string text, out T value) where T : struct, Enum =>
        Cache<T>.FromName.TryGetValue(text, out value);

    public static T Parse<T>(string text) where T : struct, Enum =>
        TryParse<T>(text, out var value) ? value : throw new FormatException($"'{text}' is not a {typeof(T).Name}.");

    public static IReadOnlyList<string> Names<T>() where T : struct, Enum => Cache<T>.Names;

    private static class Cache<T> where T : struct, Enum
    {
        public static readonly Dictionary<T, string> ToName = typeof(T)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .ToDictionary(
                f => (T)f.GetValue(null)!,
                f => f.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()?.Name
                     ?? throw new InvalidOperationException($"{typeof(T).Name}.{f.Name} has no wire name."));

        public static readonly Dictionary<string, T> FromName =
            ToName.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);

        public static readonly string[] Names = ToName.Values.ToArray();
    }
}

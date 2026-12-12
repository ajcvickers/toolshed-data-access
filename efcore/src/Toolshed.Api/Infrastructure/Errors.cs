namespace Toolshed.Api.Infrastructure;

/// <summary>Collects validation errors keyed by input name (GEN-7): every invalid input, and only those.</summary>
public sealed class Errors
{
    private readonly Dictionary<string, List<string>> _errors = new(StringComparer.Ordinal);

    public bool Any => _errors.Count > 0;

    public bool Has(string key) => _errors.ContainsKey(key);

    public void Add(string key, string message)
    {
        if (!_errors.TryGetValue(key, out var messages)) _errors[key] = messages = [];
        messages.Add(message);
    }

    public IReadOnlyDictionary<string, string[]> ToDictionary() =>
        _errors.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.Ordinal);

    /// <summary>Adds a "required" error when the input is absent or null (GEN-2).</summary>
    public void RequireIfMissing<T>(string key, Input<T> input)
    {
        if (input.Missing) Add(key, "is required.");
    }
}

namespace Toolshed.Api.Infrastructure;

/// <summary>Collects every invalid input of a request before one 400 is thrown (GEN-7).</summary>
public sealed class ValidationErrors
{
    private readonly Dictionary<string, List<string>> _errors = new(StringComparer.Ordinal);

    public bool Any => _errors.Count > 0;

    public void Add(string key, string message)
    {
        if (!_errors.TryGetValue(key, out var messages))
            _errors[key] = messages = [];
        messages.Add(message);
    }

    public bool Has(string key) => _errors.ContainsKey(key);

    public void ThrowIfAny()
    {
        if (Any) throw Problems.Validation(this);
    }

    public IReadOnlyDictionary<string, string[]> ToDictionary() =>
        _errors.ToDictionary(e => e.Key, e => e.Value.ToArray(), StringComparer.Ordinal);
}

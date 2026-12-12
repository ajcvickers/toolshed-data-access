using Toolshed.Infrastructure.Errors;

namespace Toolshed.Infrastructure.Json;

/// <summary>
/// Collects GEN-7 validation errors: each invalid input (body property, query parameter or header name) maps to one or
/// more messages. Handlers validate every input, then call <see cref="ThrowIfAny"/>.
/// </summary>
public sealed class ValidationErrors
{
    private readonly Dictionary<string, List<string>> _errors = new(StringComparer.Ordinal);

    public bool Any => _errors.Count > 0;

    public bool Has(string key) => _errors.ContainsKey(key);

    public void Add(string key, string message)
    {
        if (!_errors.TryGetValue(key, out var messages))
        {
            _errors[key] = messages = [];
        }
        messages.Add(message);
    }

    public void ThrowIfAny()
    {
        if (Any)
        {
            throw Problem.Validation(_errors.ToDictionary(e => e.Key, e => e.Value.ToArray(), StringComparer.Ordinal));
        }
    }
}

namespace Toolshed.Infrastructure.Json;

public enum FieldState
{
    /// <summary>The property is not in the body.</summary>
    Absent,

    /// <summary>The property is JSON <c>null</c>.</summary>
    Null,

    /// <summary>The value has the wrong type or cannot be parsed; an error has been recorded and no further rule applies (GEN-7).</summary>
    Invalid,

    /// <summary>A parsed value is in <see cref="Field{T}.Value"/>.</summary>
    Value,
}

/// <summary>The outcome of reading one body property.</summary>
public readonly record struct Field<T>(FieldState State, T? Value = default)
{
    public bool HasValue => State == FieldState.Value;

    public bool IsAbsentOrNull => State is FieldState.Absent or FieldState.Null;
}

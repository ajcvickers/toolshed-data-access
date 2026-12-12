namespace Toolshed.Api.Infrastructure;

/// <summary>How an input appeared in the request.</summary>
public enum Presence
{
    Absent,
    Null,
    Value,
    /// <summary>Present but unparseable or of the wrong type; an error has already been recorded.</summary>
    Invalid,
}

/// <summary>A parsed request input. Value is meaningful only when Presence is Value.</summary>
public readonly record struct Input<T>(Presence Presence, T Value)
{
    public bool Ok => Presence == Presence.Value;
    public bool Missing => Presence is Presence.Absent or Presence.Null;

    public static Input<T> Absent => new(Presence.Absent, default!);
    public static Input<T> Null => new(Presence.Null, default!);
    public static Input<T> Invalid => new(Presence.Invalid, default!);
    public static Input<T> Of(T value) => new(Presence.Value, value);
}

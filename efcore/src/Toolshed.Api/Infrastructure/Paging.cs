using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Toolshed.Api.Infrastructure;

/// <summary>
/// Opaque, tamper-evident pagination cursors (PAGE-1..3). A cursor carries a hash of the endpoint and the
/// effective filters and sort, and the keyset position (sort-key values of the last item, then its id).
/// It is signed with a key stored in the database (ServerSecret.CursorKey), so cursors stay valid across restarts
/// and between server processes.
/// Token = base64url(payload ‖ HMAC-SHA256(payload)[..16]), so it uses only ID characters.
/// Position strings are stored whole (PAGE-2 needs the exact sort key), each as UTF-8 or as packed 21-bit code
/// points, whichever is shorter, so the longest key (100 code points of 4 UTF-8 bytes each) fits in 512 characters.
/// </summary>
public sealed class CursorCodec
{
    private const int MacLength = 16;
    private const int FilterHashLength = 12;
    private const int MaxLength = 512;
    private const byte NullValue = 0, Utf8Value = 1, PackedValue = 2;
    public const int KeyLength = 32;

    // Replaced at startup by the shared key (UseKey); a random key until then, e.g. in unit tests.
    private byte[] _key = RandomNumberGenerator.GetBytes(KeyLength);

    public void UseKey(byte[] key) => _key = key.Length == KeyLength ? key : throw new ArgumentException("Wrong key length.", nameof(key));

    public string Encode(string endpoint, string filterKey, IReadOnlyList<string?> position)
    {
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(FilterHash(endpoint, filterKey));
            writer.Write((byte)position.Count);
            foreach (var value in position) WriteValue(writer, value);
        }
        var payload = buffer.ToArray();
        var token = Base64Url.EncodeToString([.. payload, .. Mac(payload)]);
        if (token.Length > MaxLength) throw new InvalidOperationException("Cursor position is too large.");
        return token.Length >= 16 ? token : throw new InvalidOperationException("Cursor is too short.");
    }

    private static void WriteValue(BinaryWriter writer, string? value)
    {
        if (value is null)
        {
            writer.Write(NullValue);
            return;
        }
        var utf8 = Encoding.UTF8.GetBytes(value);
        var codePoints = value.EnumerateRunes().Select(r => r.Value).ToArray();
        var packed = Pack(codePoints);
        if (packed.Length < utf8.Length)
        {
            writer.Write(PackedValue);
            writer.Write7BitEncodedInt(codePoints.Length);
            writer.Write(packed);
        }
        else
        {
            writer.Write(Utf8Value);
            writer.Write7BitEncodedInt(utf8.Length);
            writer.Write(utf8);
        }
    }

    /// <summary>Reads one position value, or throws FormatException for anything Encode could not have written.</summary>
    private static string? ReadValue(BinaryReader reader)
    {
        switch (reader.ReadByte())
        {
            case NullValue:
                return null;
            case Utf8Value:
                var length = reader.Read7BitEncodedInt();
                var bytes = reader.ReadBytes(length);
                if (bytes.Length != length) throw new EndOfStreamException();
                return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            case PackedValue:
                var count = reader.Read7BitEncodedInt();
                if (count is < 0 or > MaxLength) throw new FormatException();
                var packed = reader.ReadBytes(PackedLength(count));
                if (packed.Length != PackedLength(count)) throw new EndOfStreamException();
                return Unpack(packed, count);
            default:
                throw new FormatException();
        }
    }

    private static int PackedLength(int count) => (count * 21 + 7) / 8;

    private static byte[] Pack(int[] codePoints)
    {
        var bytes = new byte[PackedLength(codePoints.Length)];
        for (var i = 0; i < codePoints.Length; i++)
            for (var bit = 0; bit < 21; bit++)
                if ((codePoints[i] >> bit & 1) != 0)
                {
                    var at = i * 21 + bit;
                    bytes[at / 8] |= (byte)(1 << at % 8);
                }
        return bytes;
    }

    private static string Unpack(byte[] bytes, int count)
    {
        var text = new StringBuilder(count);
        for (var i = 0; i < count; i++)
        {
            var value = 0;
            for (var bit = 0; bit < 21; bit++)
            {
                var at = i * 21 + bit;
                if ((bytes[at / 8] >> at % 8 & 1) != 0) value |= 1 << bit;
            }
            if (!Rune.TryCreate(value, out var rune)) throw new FormatException();
            text.Append(rune.ToString());
        }
        return text.ToString();
    }

    public bool TryDecode(string cursor, string endpoint, string filterKey, out string?[] position)
    {
        position = [];
        if (cursor.Length is < 16 or > MaxLength) return false;
        byte[] bytes;
        try { bytes = Base64Url.DecodeFromChars(cursor); }
        catch (FormatException) { return false; }
        // Reject non-canonical encodings (e.g. altered padding bits) so that any edit is detected.
        if (bytes.Length <= MacLength || Base64Url.EncodeToString(bytes) != cursor) return false;

        var payload = bytes[..^MacLength];
        if (!CryptographicOperations.FixedTimeEquals(Mac(payload), bytes.AsSpan()[^MacLength..])) return false;

        try
        {
            using var reader = new BinaryReader(new MemoryStream(payload), Encoding.UTF8);
            if (!reader.ReadBytes(FilterHashLength).AsSpan().SequenceEqual(FilterHash(endpoint, filterKey))) return false;
            var values = new string?[reader.ReadByte()];
            for (var i = 0; i < values.Length; i++) values[i] = ReadValue(reader);
            if (reader.BaseStream.Position != payload.Length) return false;
            position = values;
            return true;
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or FormatException or DecoderFallbackException)
        {
            return false;
        }
    }

    private byte[] Mac(byte[] payload) => HMACSHA256.HashData(_key, payload)[..MacLength];

    private static byte[] FilterHash(string endpoint, string filterKey) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(endpoint + "\n" + filterKey))[..FilterHashLength];
}

/// <summary>
/// The canonical form of a list request's effective filters and sort (PAGE-3). Callers add parsed values
/// and leave out defaults and values that mean the same as absent.
/// </summary>
public sealed class FilterKey
{
    private readonly SortedDictionary<string, object> _values = new(StringComparer.Ordinal);

    public FilterKey Add(string name, string? value)
    {
        if (value is not null) _values[name] = value;
        return this;
    }

    /// <summary>A repeatable filter: compared as a set, so order and duplicates don't matter.</summary>
    public FilterKey AddSet(string name, IEnumerable<string> values)
    {
        var set = values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (set.Length > 0) _values[name] = set;
        return this;
    }

    public override string ToString() => JsonSerializer.Serialize(_values);
}

/// <summary>The limit and cursor parameters of a paginated list (PAGE-1).</summary>
public sealed record PageRequest(int Limit, string? Cursor)
{
    public const int DefaultLimit = 20;

    public static PageRequest Read(QueryReader query)
    {
        var limit = query.Integer("limit", 1, 100);
        var cursor = query.Single("cursor", emptyIsAbsent: true);
        return new PageRequest(limit.Ok ? (int)limit.Value : DefaultLimit, cursor.Ok ? cursor.Value : null);
    }
}

/// <summary>The response of a paginated list.</summary>
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);

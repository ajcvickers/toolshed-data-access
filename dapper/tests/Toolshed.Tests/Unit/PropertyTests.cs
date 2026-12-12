using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Npgsql;
using Toolshed.Infrastructure;
using Toolshed.Infrastructure.Errors;
using Toolshed.Infrastructure.Idempotency;
using Toolshed.Infrastructure.Paging;

namespace Toolshed.Tests.Unit;

/// <summary>
/// Properties of the pure building blocks, checked over generated inputs (FsCheck, 100 cases each). Strings are built from
/// pieces chosen to hit the edge cases: non-ASCII letters, supplementary characters, Unicode white space, U+0000, unpaired
/// surrogates and JSON metacharacters.
/// </summary>
[Properties(Arbitrary = [typeof(PropertyTests.Generators)])]
public class PropertyTests
{
    public static class Generators
    {
        private static readonly string[] Pieces =
        [
            "a", "Z", "7", "\u00e9", "\u00c9", "\u03a9", "\u00df", "\u0130", "\u0000", " ", "\u2003", "\u00a0", "\t", "\n",
            "\ud83d\ude00", "\ud801\udc00", "\ud800", "\udc00", "-", "%", "\\", "\"", "_",
        ];

        public static Arbitrary<string> Text() => Gen.Elements(Pieces).ArrayOf().Select(string.Concat).ToArbitrary();
    }

    private static readonly NpgsqlDataSource NoDatabase = NpgsqlDataSource.Create("Host=unused.invalid");
    private static readonly CursorCodec Codec = new(NoDatabase, RandomNumberGenerator.GetBytes(32));
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The string with every unpaired surrogate removed, so it is well-formed Unicode.</summary>
    private static string WellFormed(string? value)
    {
        var builder = new StringBuilder();
        foreach (var rune in (value ?? "").EnumerateRunes())
        {
            if (rune != Rune.ReplacementChar || (value ?? "").Contains('�')) builder.Append(rune.ToString());
        }
        return builder.ToString();
    }

    private static byte[] Fingerprint(string body) => Toolshed.Infrastructure.Idempotency.Fingerprint.Compute("POST", "/loans", Encoding.UTF8.GetBytes(body));

    private static string ObjectJson(IEnumerable<(string Key, string Value)> properties, string space) =>
        "{" + space + string.Join("," + space, properties.Select(p => $"\"{p.Key}\"{space}:{space}{p.Value}")) + space + "}";

    // ---- Fingerprint (IDEM-2) ----

    [Property]
    public bool Property_order_and_whitespace_never_change_a_fingerprint(int[] values, int seed)
    {
        var properties = (values ?? []).Select((value, i) => ($"k{i}", value.ToString())).ToList();
        var random = new Random(seed);
        var shuffled = properties.OrderBy(_ => random.Next()).ToList();

        return Fingerprint(ObjectJson(properties, "")).AsSpan().SequenceEqual(Fingerprint(ObjectJson(shuffled, " \n\t")));
    }

    [Property]
    public bool A_number_is_compared_by_value(int value) =>
        Fingerprint($"{{\"n\":{value}}}").AsSpan().SequenceEqual(Fingerprint($"{{\"n\":{value}.0}}"))
        && Fingerprint($"{{\"n\":{value}}}").AsSpan().SequenceEqual(Fingerprint($"{{\"n\":{value}e0}}"));

    [Property]
    public bool Different_numbers_have_different_fingerprints(int a, int b) =>
        a == b || !Fingerprint($"{{\"n\":{a}}}").AsSpan().SequenceEqual(Fingerprint($"{{\"n\":{b}}}"));

    [Property]
    public bool How_a_string_is_escaped_never_changes_a_fingerprint(string? text)
    {
        var value = WellFormed(text);
        var escaped = JsonSerializer.Serialize(new { s = value });
        var relaxed = JsonSerializer.Serialize(new { s = value }, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        return Fingerprint(escaped).AsSpan().SequenceEqual(Fingerprint(relaxed));
    }

    // ---- Cursors (PAGE-1, PAGE-3) ----

    private static string[] SortKeys(string?[]? keys) =>
        (keys ?? []).Take(3)
            .Select(key => string.Concat(WellFormed(key).EnumerateRunes().Take(20).Select(rune => rune.ToString()))) // well-formed, like stored values
            .Append("id").ToArray();

    [Property]
    public bool A_cursor_returns_exactly_the_sort_keys_it_was_given(string?[]? keys)
    {
        var sortKeys = SortKeys(keys);
        var cursor = Codec.EncodeAsync("GET /x", new { q = "a" }, sortKeys).GetAwaiter().GetResult();

        return Codec.DecodeAsync("GET /x", new { q = "a" }, cursor).GetAwaiter().GetResult().SequenceEqual(sortKeys);
    }

    [Property]
    public bool Changing_any_one_character_of_a_cursor_invalidates_it(string?[]? keys, PositiveInt position, PositiveInt replacement)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        var cursor = Codec.EncodeAsync("GET /x", new { q = "a" }, SortKeys(keys)).GetAwaiter().GetResult();
        var index = position.Get % cursor.Length;
        var swapped = alphabet[(alphabet.IndexOf(cursor[index]) + 1 + replacement.Get % (alphabet.Length - 1)) % alphabet.Length];
        var tampered = cursor[..index] + swapped + cursor[(index + 1)..];

        try
        {
            Codec.DecodeAsync("GET /x", new { q = "a" }, tampered).GetAwaiter().GetResult();
            return false;
        }
        catch (ApiException e)
        {
            return e.TypeName == "invalid-cursor";
        }
    }

    [Property]
    public bool A_cursor_is_invalid_with_any_other_filter_value(string? issued, string? used)
    {
        var a = WellFormed(issued);
        var b = WellFormed(used);
        var cursor = Codec.EncodeAsync("GET /x", new { q = a }, ["k", "id"]).GetAwaiter().GetResult();
        try
        {
            Codec.DecodeAsync("GET /x", new { q = b }, cursor).GetAwaiter().GetResult();
            return a == b;
        }
        catch (ApiException e)
        {
            return a != b && e.TypeName == "invalid-cursor";
        }
    }

    // ---- Text rules (GEN-10) ----

    [Property]
    public bool Storable_means_well_formed_unicode_without_u0000(string? text)
    {
        var value = text ?? "";
        bool wellFormed;
        try
        {
            StrictUtf8.GetBytes(value);
            wellFormed = true;
        }
        catch (EncoderFallbackException)
        {
            wellFormed = false;
        }

        return TextRules.IsStorable(value) == (wellFormed && !value.Contains('\0'));
    }

    [Property]
    public bool Lower_casing_is_the_simple_mapping_of_each_code_point(string? text)
    {
        var value = WellFormed(text);
        return TextRules.Lower(value) == string.Concat(value.EnumerateRunes().Select(rune => Rune.ToLowerInvariant(rune).ToString()));
    }

    [Property]
    public bool Trimming_removes_only_white_space_at_the_ends(string? text)
    {
        var value = text ?? "";
        var trimmed = TextRules.Trim(value);
        var start = value.IndexOf(trimmed, StringComparison.Ordinal);

        return start >= 0
            && value[..start].All(char.IsWhiteSpace)
            && value[(start + trimmed.Length)..].All(char.IsWhiteSpace)
            && (trimmed.Length == 0 || (!char.IsWhiteSpace(trimmed[0]) && !char.IsWhiteSpace(trimmed[^1])));
    }

    [Property]
    public bool Length_counts_code_points(string? text)
    {
        var value = WellFormed(text);
        return TextRules.Length(value) == value.Length - value.Count(char.IsLowSurrogate);
    }
}

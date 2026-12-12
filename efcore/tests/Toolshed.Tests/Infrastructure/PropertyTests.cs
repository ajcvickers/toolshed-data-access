using System.Globalization;
using System.Text;
using System.Text.Json;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Infrastructure;

/// <summary>
/// Property-style tests: many generated inputs (fixed seeds, so a failure reproduces) checked against a rule, for code
/// whose input space is too large for examples alone. No property-testing library is available offline.
/// </summary>
public class PropertyTests
{
    private const int Runs = 2000;

    /// <summary>Text mixing ASCII, accented and CJK BMP characters, and astral code points, 0 to maxLength code points.</summary>
    private static string RandomText(Random random, int maxLength)
    {
        var text = new StringBuilder();
        var length = random.Next(maxLength + 1);
        for (var i = 0; i < length; i++)
        {
            var codePoint = random.Next(4) switch
            {
                0 => random.Next(0x20, 0x7F),
                1 => random.Next(0xA0, 0x250),
                2 => random.Next(0x4E00, 0x9FFF),
                _ => random.Next(0x10000, 0x10FFFE),
            };
            text.Append(char.ConvertFromUtf32(codePoint));
        }
        return text.ToString();
    }

    [Fact]
    public void PAGE_1_any_position_roundtrips_through_a_cursor_within_512_characters()
    {
        var codec = new CursorCodec();
        var random = new Random(1);
        for (var run = 0; run < Runs; run++)
        {
            // Sort keys of up to 100 code points (TOOL-2 names) and a 32-character id, as the lists produce.
            string?[] position = [random.Next(10) == 0 ? null : RandomText(random, 100), Convert.ToHexStringLower(
                BitConverter.GetBytes(random.NextInt64())) + Convert.ToHexStringLower(BitConverter.GetBytes(random.NextInt64()))];
            var filter = RandomText(random, 30);
            var cursor = codec.Encode("tools", filter, position);

            Assert.InRange(cursor.Length, 16, 512);
            Assert.True(codec.TryDecode(cursor, "tools", filter, out var decoded), $"run {run}");
            Assert.Equal(position, decoded);
            Assert.False(codec.TryDecode(cursor, "loans", filter, out _), $"run {run}: another endpoint");
            Assert.False(codec.TryDecode(cursor, "tools", filter + "x", out _), $"run {run}: other filters");
        }
    }

    [Fact]
    public void PAGE_3_any_single_character_replaced_inserted_or_removed_in_a_cursor_is_rejected()
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_.~";
        var codec = new CursorCodec();
        var random = new Random(2);
        for (var run = 0; run < Runs; run++)
        {
            var cursor = codec.Encode("members", "", [RandomText(random, 20), "id" + run]);
            var at = random.Next(cursor.Length);
            var character = alphabet[random.Next(alphabet.Length)];
            var changed = (run % 3) switch
            {
                0 => cursor[..at] + character + cursor[(at + 1)..],
                1 => cursor[..at] + character + cursor[at..],
                _ => cursor[..at] + cursor[(at + 1)..],
            };
            if (changed == cursor) continue;
            Assert.False(codec.TryDecode(changed, "members", "", out _), $"run {run}: {changed}");
        }
    }

    /// <summary>A JSON value and, separately, the same value written another way: other key order, whitespace, number forms.</summary>
    private static (string Plain, string Variant) RandomJson(Random random, int depth)
    {
        switch (depth > 3 ? random.Next(4) : random.Next(6))
        {
            case 0:
                return ("null", "null");
            case 1:
                return random.Next(2) == 0 ? ("true", "true") : ("false", "false");
            case 2:
                var s = JsonSerializer.Serialize(RandomText(random, 8));
                return (s, s);
            case 3:
                return RandomNumber(random);
            case 4:
                var items = Enumerable.Range(0, random.Next(4)).Select(_ => RandomJson(random, depth + 1)).ToList();
                return ("[" + string.Join(",", items.Select(i => i.Plain)) + "]",
                    "[ " + string.Join(" ,\n", items.Select(i => i.Variant)) + " ]");
            default:
                var properties = Enumerable.Range(0, random.Next(4))
                    .Select(i => (Name: JsonSerializer.Serialize("p" + i + RandomText(random, 3)), Value: RandomJson(random, depth + 1)))
                    .ToList();
                var shuffled = properties.OrderBy(_ => random.Next()).ToList();
                return ("{" + string.Join(",", properties.Select(p => p.Name + ":" + p.Value.Plain)) + "}",
                    "{\t" + string.Join(" , ", shuffled.Select(p => p.Name + " : " + p.Value.Variant)) + "}");
        }
    }

    /// <summary>An integer or decimal, and the same number in another notation (trailing zeros, exponent).</summary>
    private static (string Plain, string Variant) RandomNumber(Random random)
    {
        var mantissa = random.NextInt64(-999_999_999, 1_000_000_000);
        var scale = random.Next(0, 4); // value = mantissa / 10^scale
        var plain = (mantissa / (decimal)Math.Pow(10, scale)).ToString(CultureInfo.InvariantCulture);
        var variant = random.Next(3) switch
        {
            0 => plain + (plain.Contains('.', StringComparison.Ordinal) ? "000" : ".0"),
            1 => mantissa.ToString(CultureInfo.InvariantCulture) + "e-" + scale.ToString(CultureInfo.InvariantCulture),
            _ => (mantissa * 100).ToString(CultureInfo.InvariantCulture) + "E-" + (scale + 2).ToString(CultureInfo.InvariantCulture),
        };
        return (plain, variant);
    }

    private static string Canonical(string json)
    {
        using var document = JsonDocument.Parse(json, JsonBody.DocumentOptions);
        return CanonicalJson.Write(document.RootElement);
    }

    [Fact]
    public void IDEM_2_equal_json_values_written_differently_have_one_canonical_form()
    {
        var random = new Random(3);
        for (var run = 0; run < Runs; run++)
        {
            var (plain, variant) = RandomJson(random, 0);
            Assert.True(Canonical(plain) == Canonical(variant), $"run {run}:\n{plain}\n{variant}");
        }
    }

    [Fact]
    public void IDEM_2_different_numbers_have_different_canonical_forms()
    {
        var random = new Random(4);
        for (var run = 0; run < Runs; run++)
        {
            var (a, _) = RandomNumber(random);
            var (b, _) = RandomNumber(random);
            var equal = decimal.Parse(a, CultureInfo.InvariantCulture) == decimal.Parse(b, CultureInfo.InvariantCulture);
            Assert.Equal(equal, Canonical(a) == Canonical(b));
        }
    }
}

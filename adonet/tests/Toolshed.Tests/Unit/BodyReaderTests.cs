using System.Text.Json;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Tests.Unit;

public class BodyReaderTests
{
    private static (BodyReader Reader, ValidationErrors Errors) Read(string json, string prefix = "")
    {
        var errors = new ValidationErrors();
        return (new BodyReader(JsonDocument.Parse(json).RootElement.Clone(), errors, prefix), errors);
    }

    [Fact]
    public void GEN7_required_string_missing_null_or_wrong_type_is_keyed()
    {
        var (r, e) = Read("""{"b": null, "c": 5, "d": "ok"}""");

        Assert.Null(r.RequiredString("a"));
        Assert.Null(r.RequiredString("b"));
        Assert.Null(r.RequiredString("c"));
        Assert.Equal("ok", r.RequiredString("d"));
        Assert.Equal(["a", "b", "c"], e.ToDictionary().Keys.Order());
    }

    [Fact]
    public void GEN2_optional_string_null_means_absent()
    {
        var (r, e) = Read("""{"b": null}""");

        Assert.Null(r.OptionalString("a"));
        Assert.Null(r.OptionalString("b"));
        Assert.False(e.Any);
    }

    [Fact]
    public void GEN11_integer_accepts_integral_float_and_rejects_fraction_and_strings()
    {
        var (r, e) = Read("""{"a": 300.0, "b": 1.5, "c": "300", "d": 1e299, "e": 7}""");

        Assert.Equal(300, r.RequiredInteger("a", 0, 1000));
        Assert.Null(r.RequiredInteger("b", 0, 1000));
        Assert.Null(r.RequiredInteger("c", 0, 1000));
        Assert.Null(r.RequiredInteger("d", 0, 1000));
        Assert.Null(r.RequiredInteger("e", 10, 1000));
        Assert.Equal(["b", "c", "d", "e"], e.ToDictionary().Keys.Order());
    }

    [Fact]
    public void GEN7_one_error_per_key_and_prefix_applied()
    {
        var (r, e) = Read("""{"name": 5}""", "tools[3].");

        r.RequiredString("name");
        r.RequiredString("name");

        var errors = e.ToDictionary();
        Assert.Equal(["tools[3].name"], errors.Keys);
        Assert.Single(errors["tools[3].name"]);
        Assert.True(r.Failed("name"));
    }

    [Fact]
    public void GEN2_patch_string_reports_presence_and_null()
    {
        var (r, e) = Read("""{"b": null, "c": "x"}""");

        Assert.Equal(new Patch<string>(false, false, null), r.PatchString("a"));
        Assert.Equal(new Patch<string>(true, true, null), r.PatchString("b"));
        Assert.Equal(new Patch<string>(true, false, "x"), r.PatchString("c"));
        Assert.False(e.Any);
    }

    [Fact]
    public void GEN13_enums_are_case_sensitive_and_dates_validated()
    {
        var (r, e) = Read("""{"role": "Admin", "ok": "staff", "d": "2026-02-30", "d2": "2026-02-28"}""");

        Assert.Null(r.RequiredEnum("role", ["member", "staff", "admin"]));
        Assert.Equal("staff", r.OptionalEnum("ok", ["member", "staff", "admin"]));
        Assert.Null(r.RequiredDate("d"));
        Assert.Equal(new DateOnly(2026, 2, 28), r.RequiredDate("d2"));
        Assert.Equal(["d", "role"], e.ToDictionary().Keys.Order());
    }
}

using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Toolshed.Infrastructure.Errors;
using Toolshed.Infrastructure.Json;

namespace Toolshed.Tests.Unit;

public class BodyReaderTests
{
    private static (BodyReader Reader, ValidationErrors Errors) ReaderFor(string json, string keyPrefix = "")
    {
        var errors = new ValidationErrors();
        return (new BodyReader(JsonDocument.Parse(json).RootElement, errors, keyPrefix), errors);
    }

    [Theory]
    [InlineData("""{"n":300}""")]
    [InlineData("""{"n":300.0}""")]
    [InlineData("""{"n":3e2}""")]
    public void Integer_accepts_integral_json_numbers(string json)
    {
        var (reader, errors) = ReaderFor(json);

        var field = reader.Integer("n", required: true, min: 0, max: 100000);

        Assert.Equal(FieldState.Value, field.State);
        Assert.Equal(300, field.Value);
        Assert.False(errors.Any);
    }

    [Theory]
    [InlineData("""{"n":300.5}""")]
    [InlineData("""{"n":"300"}""")]
    [InlineData("""{"n":true}""")]
    [InlineData("""{"n":[300]}""")]
    [InlineData("""{"n":1e300}""")]
    [InlineData("""{"n":-1e300}""")]
    [InlineData("""{"n":100001}""")]
    [InlineData("""{"n":-1}""")]
    [InlineData("""{"n":9007199254740993}""")]
    [InlineData("""{"n":1e-300}""")]
    [InlineData("""{"n":1e-29}""")]
    [InlineData("""{"n":0.000001}""")]
    public void Integer_rejects_non_integers_and_out_of_range_values(string json)
    {
        var (reader, errors) = ReaderFor(json);

        var field = reader.Integer("n", required: true, min: 0, max: 100000);

        Assert.Equal(FieldState.Invalid, field.State);
        Assert.True(errors.Has("n"));
    }

    [Fact]
    public void Integer_without_stated_maximum_rejects_values_above_2_pow_53_minus_1()
    {
        var (reader, errors) = ReaderFor("""{"n":9007199254740992}""");

        reader.Integer("n", required: true, min: 1, max: BodyReader.MaxSafeInteger);

        Assert.True(errors.Has("n"));
    }

    [Theory]
    [InlineData("{}", FieldState.Absent)]
    [InlineData("""{"n":null}""", FieldState.Null)]
    public void Missing_required_field_is_keyed(string json, FieldState expected)
    {
        var (reader, errors) = ReaderFor(json);

        var field = reader.Integer("n", required: true, min: 0, max: 10);

        Assert.Equal(expected, field.State);
        Assert.True(errors.Has("n"));
    }

    [Theory]
    [InlineData("{}", FieldState.Absent)]
    [InlineData("""{"s":null}""", FieldState.Null)]
    public void Missing_optional_field_is_not_an_error(string json, FieldState expected)
    {
        var (reader, errors) = ReaderFor(json);

        var field = reader.String("s", required: false);

        Assert.Equal(expected, field.State);
        Assert.True(field.IsAbsentOrNull);
        Assert.False(errors.Any);
    }

    [Fact]
    public void String_rejects_other_types()
    {
        var (reader, errors) = ReaderFor("""{"s":5}""");

        Assert.Equal(FieldState.Invalid, reader.String("s", required: true).State);
        Assert.True(errors.Has("s"));
    }

    [Fact]
    public void String_returns_the_value_untouched()
    {
        var (reader, _) = ReaderFor("""{"s":"  Pat \n"}""");

        Assert.Equal("  Pat \n", reader.String("s", required: true).Value);
    }

    [Fact]
    public void Enum_is_case_sensitive()
    {
        var (reader, errors) = ReaderFor("""{"e":"Good","f":"good"}""");

        Assert.Equal(FieldState.Invalid, reader.Enum("e", required: true, ["good", "worn"]).State);
        Assert.Equal("good", reader.Enum("f", required: true, ["good", "worn"]).Value);
        Assert.True(errors.Has("e"));
        Assert.False(errors.Has("f"));
    }

    [Fact]
    public void Date_must_be_a_string_in_yyyy_mm_dd_form()
    {
        var (reader, errors) = ReaderFor("""{"a":"2026-03-10","b":"2026-02-30","c":20260310}""");

        Assert.Equal(new DateOnly(2026, 3, 10), reader.Date("a", required: true).Value);
        Assert.Equal(FieldState.Invalid, reader.Date("b", required: true).State);
        Assert.Equal(FieldState.Invalid, reader.Date("c", required: true).State);
        Assert.False(errors.Has("a"));
        Assert.True(errors.Has("b"));
        Assert.True(errors.Has("c"));
    }

    [Fact]
    public void StringArray_rejects_non_string_elements_under_the_array_key()
    {
        var (reader, errors) = ReaderFor("""{"ok":["a","b"],"bad":["a",1],"notArray":"a"}""");

        Assert.Equal(["a", "b"], reader.StringArray("ok", required: false).Value);
        Assert.Equal(FieldState.Invalid, reader.StringArray("bad", required: false).State);
        Assert.Equal(FieldState.Invalid, reader.StringArray("notArray", required: false).State);
        Assert.True(errors.Has("bad"));
        Assert.True(errors.Has("notArray"));
        Assert.False(errors.Has("ok"));
    }

    [Fact]
    public void Raw_returns_any_json_value()
    {
        var (reader, errors) = ReaderFor("""{"id":{"x":1}}""");

        var field = reader.Raw("id");

        Assert.Equal(FieldState.Value, field.State);
        Assert.Equal(JsonValueKind.Object, field.Value.ValueKind);
        Assert.False(errors.Any);
    }

    [Fact]
    public void Key_prefix_is_applied_to_error_keys()
    {
        var (reader, errors) = ReaderFor("""{"n":"x"}""", keyPrefix: "tools[2].");

        reader.Integer("n", required: true, min: 0, max: 10);

        Assert.True(errors.Has("tools[2].n"));
        Assert.False(errors.Has("n"));
    }

    [Fact]
    public void ThrowIfAny_throws_validation_problem_with_every_key()
    {
        var errors = new ValidationErrors();
        errors.Add("a", "bad");
        errors.Add("b", "bad");
        errors.Add("a", "worse");

        var problem = Assert.Throws<ApiException>(errors.ThrowIfAny);

        Assert.Equal(400, problem.Status);
        Assert.Equal("validation", problem.TypeName);
        Assert.Equal(["a", "b"], problem.Errors!.Keys.Order());
        Assert.Equal(["bad", "worse"], problem.Errors["a"]);
    }

    [Fact]
    public void ThrowIfAny_does_nothing_without_errors()
    {
        new ValidationErrors().ThrowIfAny();
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("null")]
    [InlineData("{\"a\":")]
    [InlineData("{} {}")]
    public async Task JsonBody_rejects_bodies_that_are_not_a_json_object(string body)
    {
        var problem = await Assert.ThrowsAsync<ApiException>(() => JsonBody.ReadObjectAsync(RequestWith(body), default));

        Assert.Equal(400, problem.Status);
        Assert.Equal("validation", problem.TypeName);
        Assert.NotNull(problem.Errors);
    }

    [Fact]
    public async Task JsonBody_rejects_bytes_that_are_not_utf8()
    {
        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream([.."{\"s\":\""u8, 0xFF, .."\"}"u8]);

        var problem = await Assert.ThrowsAsync<ApiException>(() => JsonBody.ReadObjectAsync(context.Request, default));

        Assert.Equal("validation", problem.TypeName);
    }

    [Fact]
    public async Task JsonBody_returns_the_object()
    {
        var root = await JsonBody.ReadObjectAsync(RequestWith(""" { "a": 1 } """), default);

        Assert.Equal(1, root.GetProperty("a").GetInt32());
    }

    [Fact]
    public void Non_nullable_optional_field_rejects_null()
    {
        var (reader, errors) = ReaderFor("""{"x":null}""");

        var field = reader.String("x", required: false, nullable: false);

        Assert.Equal(FieldState.Invalid, field.State);
        Assert.True(errors.Has("x"));
    }

    [Fact]
    public void Non_nullable_optional_field_may_be_absent()
    {
        var (reader, errors) = ReaderFor("{}");

        var field = reader.Enum("x", required: false, ["a"], nullable: false);

        Assert.Equal(FieldState.Absent, field.State);
        Assert.False(errors.Any);
    }

    private static HttpRequest RequestWith(string body)
    {
        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.Request.ContentType = "application/json";
        return context.Request;
    }
}

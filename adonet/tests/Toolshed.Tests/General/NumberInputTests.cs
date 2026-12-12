using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.General;

public class NumberInputTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    private Task<HttpResponseMessage> CreateWithFeeAsync(string rawFee)
    {
        var body = JsonSerializer.Serialize(ApiClient.ToolBody()).Replace("\"dailyFeeCents\":300", $"\"dailyFeeCents\":{rawFee}");
        return Api.PostAsync("/tools", ApiClient.AdminKey, rawBody: body);
    }

    [Theory]
    [InlineData("300.0", 300)]
    [InlineData("3e2", 300)]
    [InlineData("3.00E+2", 300)]
    [InlineData("-0", 0)]
    public async Task GEN11_integral_numbers_are_accepted(string raw, long expected)
    {
        var response = await CreateWithFeeAsync(raw);

        Assert.Equal(201, (int)response.StatusCode);
        Assert.Equal(expected, (await ApiClient.JsonAsync(response)).GetProperty("dailyFeeCents").GetInt64());
    }

    [Theory]
    [InlineData("\"300\"")]
    [InlineData("1.5")]
    [InlineData("1e299")]
    [InlineData("-1e299")]
    [InlineData("1e-30")]
    [InlineData("123456789012345")]
    [InlineData("true")]
    [InlineData("[300]")]
    public async Task GEN11_other_values_are_validation_errors_never_500(string raw) =>
        await Problem.AssertValidationAsync(await CreateWithFeeAsync(raw), "dailyFeeCents");
}

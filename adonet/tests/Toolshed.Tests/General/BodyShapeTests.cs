using System.Text.Json;
using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.General;

public class BodyShapeTests(ApiFixture fixture) : ApiTestBase(fixture)
{
    [Theory]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("null")]
    [InlineData("5")]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("{\"email\": }")]
    public async Task GEN7_body_that_is_not_a_json_object_is_400_with_errors_object(string body)
    {
        var response = await Api.PostAsync("/members", ApiClient.AdminKey, rawBody: body);

        var problem = await Problem.AssertAsync(response, 400, "validation");
        Assert.Equal(JsonValueKind.Object, problem.GetProperty("errors").ValueKind);
    }
}

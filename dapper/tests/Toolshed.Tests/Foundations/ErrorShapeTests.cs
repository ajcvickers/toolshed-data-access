using Toolshed.Tests.Infrastructure;

namespace Toolshed.Tests.Foundations;

public class ErrorShapeTests(ToolshedApp app) : IClassFixture<ToolshedApp>
{
    [Theory]
    [InlineData("/nope")]
    [InlineData("/members/x/nope")]
    public async Task Unknown_route_gives_404_problem(string path)
    {
        var response = await app.WithKey(ToolshedApp.AdminKey).GetAsync(path);

        await response.ShouldBeProblemAsync(404, "not-found");
    }
}

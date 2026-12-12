using Microsoft.EntityFrameworkCore;
using Toolshed.Api.Data;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Features.Members;

/// <summary>MEM-8: POST /members/{id}/api-key (admin, or the member themselves).</summary>
public static class RotateApiKey
{
    public static async Task<Reply> Handle(string id, ToolshedDb db)
    {
        var apiKey = ApiKeys.Generate();
        var hash = ApiKeys.Hash(apiKey);
        // The ETag is unaffected: the API key is not versioned (ETAG-1).
        await db.Members.Where(m => m.Id == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.ApiKeyHash, hash));
        return Reply.Ok(new { apiKey });
    }
}

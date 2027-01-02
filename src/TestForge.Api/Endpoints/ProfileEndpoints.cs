using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TestForge.Application;
using Results = Microsoft.AspNetCore.Http.Results;

namespace TestForge.Api;

internal static class ProfileEndpoints
{
    public static void MapProfiles(this RouteGroupBuilder api)
    {
        api.MapGet("/profiles", (ProfileService profiles) => profiles.List());
        api.MapPost("/profiles", (ProfileBody body, ProfileService profiles) => Results.Ok(profiles.Save(null, body)));
        api.MapPut("/profiles/{id:guid}", (Guid id, ProfileBody body, ProfileService profiles) => Results.Ok(profiles.Save(id, body)));
        api.MapDelete("/profiles/{id:guid}", (Guid id, ProfileService profiles) => { profiles.Delete(id); return Results.NoContent(); });
    }
}

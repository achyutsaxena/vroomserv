using Vroomserv.Server.Accounts;
using Vroomserv.Server.Events;

namespace Vroomserv.Server.Racing;

public static class RaceEndpoints
{
    public static void MapRace(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/race").RequireAuthorization();
        api.MapGet("", (HttpContext c, RaceManager race) =>
            race.StatusAsync(CurrentUser.From(c.User), c.Request.Host.Host));
        api.MapPost("/stop", async (ConfirmRequest body, HttpContext c, RaceManager race) =>
        {
            await race.StopRaceAsync(body.Confirm, CurrentUser.From(c.User));
            return await race.StatusAsync(CurrentUser.From(c.User), c.Request.Host.Host);
        });
    }
}

using Vroomserv.Server.Accounts;
using Vroomserv.Server.Racing;

namespace Vroomserv.Server.Events;

public record ConfirmRequest(bool Confirm);

public static class EventEndpoints
{
    public static void MapEvents(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/settings/schema", () => SettingsSchema.Groups).RequireAuthorization();

        var api = app.MapGroup("/api/events").RequireAuthorization();
        api.MapGet("", (HttpContext c, EventService events) => events.ListAsync(Who(c)));
        api.MapGet("/new", () => EventIni.Usual());
        api.MapGet("/{id:int}", async (int id, HttpContext c, EventService events) =>
            events.Detail(await events.FindAsync(id), Who(c)));
        api.MapPost("", (EventInput input, bool? prepare, HttpContext c, EventService events) =>
            events.CreateAsync(input, prepare == true, Who(c)));
        api.MapPut("/{id:int}", (int id, EventInput input, bool? prepare, HttpContext c, EventService events) =>
            events.UpdateAsync(id, input, prepare == true, Who(c)));
        api.MapDelete("/{id:int}", async (int id, HttpContext c, EventService events, RaceManager race) =>
        {
            await events.DeleteAsync(id, Who(c));
            await race.ForgetAsync(id);
            return Results.NoContent();
        });
        api.MapPost("/{id:int}/duplicate", (int id, HttpContext c, EventService events) => events.DuplicateAsync(id, Who(c)));
        api.MapPost("/{id:int}/get-ready", async (int id, HttpContext c, EventService events) =>
        {
            await events.PrepareAsync(id, Who(c));
            return Results.Accepted();
        });
        api.MapPost("/{id:int}/use-new-versions", (int id, HttpContext c, EventService events) =>
            events.UseNewVersionsAsync(id, Who(c)));
        api.MapPost("/{id:int}/start", async (int id, ConfirmRequest body, HttpContext c, RaceManager race) =>
        {
            await race.StartAsync(id, body.Confirm, Who(c));
            return await race.StatusAsync(Who(c), c.Request.Host.Host);
        });
    }

    private static CurrentUser Who(HttpContext context) => CurrentUser.From(context.User);
}

using Vroomserv.Server.Web;

namespace Vroomserv.Server.Catalogue;

public record CarView(string Id, string Name, string? Brand, bool Original, string? Problem,
    long SizeBytes, string? ThumbUrl, int SkinCount);
public record LayoutView(string Id, string Name, int? Pitboxes, string? Length, string? PreviewUrl, string? OutlineUrl);
public record TrackView(string Id, string Name, bool Original, long SizeBytes, IReadOnlyList<LayoutView> Layouts);

public static class CatalogueEndpoints
{
    public static void MapCatalogue(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        api.MapGet("/catalogue", (CatalogueStore store) =>
        {
            var data = store.Data;
            return new
            {
                updatedAt = data.UpdatedAt,
                cars = data.Cars.Select(c => new CarView(c.Id, c.Name, c.Brand, c.Original, c.Problem, c.SizeBytes,
                    CatalogueStore.ThumbUrl(c.ThumbHash), c.Skins.Count)),
                tracks = data.Tracks.Select(t => new TrackView(t.Id, t.Name, t.Original, t.SizeBytes,
                    t.Layouts.Select(l => new LayoutView(l.Id, l.Name, l.Pitboxes, l.Length,
                        CatalogueStore.ThumbUrl(l.PreviewHash), CatalogueStore.ThumbUrl(l.OutlineHash))).ToList())),
            };
        });

        api.MapGet("/catalogue/cars/{id}/skins", (string id, CatalogueStore store) =>
            (store.Data.Car(id) ?? throw ApiException.NotFound("That car is not in the catalogue."))
            .Skins.Select(s => new { id = s.Id, name = s.Name, thumbUrl = CatalogueStore.ThumbUrl(s.ThumbHash) }));

        api.MapGet("/thumbs/{hash}", (string hash, AppOptions options, HttpContext context) =>
        {
            if (!CatalogueStore.IsHash(hash) || !File.Exists(Path.Combine(options.ThumbsPath, hash)))
            {
                // It may arrive a moment later, so the browser must ask again.
                context.Response.Headers.CacheControl = "no-store";
                return Results.Json(new ErrorBody("That picture does not exist."), statusCode: 404);
            }
            var bytes = File.ReadAllBytes(Path.Combine(options.ThumbsPath, hash));
            context.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.Bytes(bytes, CatalogueStore.ImageType(bytes));
        });
    }
}

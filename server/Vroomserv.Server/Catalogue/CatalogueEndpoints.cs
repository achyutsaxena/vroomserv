using Vroomserv.Server.Accounts;
using Vroomserv.Server.Web;
using Vroomserv.Shared;

namespace Vroomserv.Server.Catalogue;

public record CarView(string Id, string Version, IReadOnlyList<int> Owners, string Name, string? Brand, bool Original, string? Problem,
    long SizeBytes, string? ThumbUrl, int SkinCount);
public record LayoutView(string Id, string Name, int? Pitboxes, string? Length, string? PreviewUrl, string? OutlineUrl);
public record TrackView(string Id, string Version, IReadOnlyList<int> Owners, string Name, bool Original, long SizeBytes, IReadOnlyList<LayoutView> Layouts);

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
                cars = data.Cars.Select(e => new CarView(e.Id, e.Version, e.Owners, e.Name, e.Car!.Brand, e.Original,
                    e.Car.Problem, e.SizeBytes, CatalogueStore.ThumbUrl(e.Car.ThumbHash), e.Car.Skins.Count)),
                tracks = data.Tracks.Select(e => new TrackView(e.Id, e.Version, e.Owners, e.Name, e.Original,
                    e.SizeBytes, e.Track!.Layouts.Select(l => new LayoutView(l.Id, l.Name, l.Pitboxes, l.Length,
                        CatalogueStore.ThumbUrl(l.PreviewHash), CatalogueStore.ThumbUrl(l.OutlineHash))).ToList())),
            };
        });

        api.MapGet("/catalogue/cars/{id}/skins", (string id, string? version, HttpContext c, CatalogueStore store) =>
            (store.Data.Find(ContentKind.Car, id, version, CurrentUser.From(c.User).Id)
                ?? throw ApiException.NotFound("That car is not in the catalogue."))
            .Car!.Skins.Select(s => new { id = s.Id, name = s.Name, thumbUrl = CatalogueStore.ThumbUrl(s.ThumbHash) }));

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

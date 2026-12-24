using Vroomserv.Server.Web;

namespace Vroomserv.Server.Branding;

/// <summary>A group's own logo: logo.png in the data folder. Public, as the sign-in page shows it.</summary>
public static class BrandingEndpoints
{
    public const int MaxLogoBytes = 1024 * 1024;
    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static void MapBranding(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/branding", (AppOptions options) => new { logo = ReadLogo(options) is not null });

        app.MapGet("/branding/logo", (AppOptions options, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-cache";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return ReadLogo(options) is { } bytes
                ? Results.Bytes(bytes, "image/png")
                : Results.Json(new ErrorBody("There is no logo."), statusCode: 404);
        });
    }

    /// <summary>The logo, or null when there is none or it is not a PNG within the limit.</summary>
    private static byte[]? ReadLogo(AppOptions options)
    {
        try
        {
            var file = new FileInfo(Path.Combine(options.DataPath, "logo.png"));
            if (!file.Exists || file.Length > MaxLogoBytes) return null;
            var bytes = File.ReadAllBytes(file.FullName);
            return bytes.AsSpan().StartsWith(Signature) ? bytes : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

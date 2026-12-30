using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using Vroomserv.Server.Accounts;
using Vroomserv.Server.Activity;
using Vroomserv.Server.Web;

namespace Vroomserv.Server.Branding;

/// <summary>A group's own name, pictures and colours. Reading is public, as the sign-in page shows them.</summary>
public static class BrandingEndpoints
{
    private const int MaxPictureRequest = 7 * 1024 * 1024 + BrandingStore.MaxTextBytes;

    public static void MapBranding(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/branding", (BrandingStore store) => View(store.Read()));
        foreach (var part in BrandingStore.Parts)
            app.MapGet("/branding/" + part, (BrandingStore store, HttpContext context) => Serve(store, part, context));

        var admin = app.MapGroup("/api/branding").RequireAuthorization(Auth.AdminPolicy);
        // Above the real limits, so that the checks can say why.
        admin.MapPut("", Change).WithMetadata(new RequestSizeLimitAttribute(2 * MaxPictureRequest));
        admin.MapGet("/brandfiles", Download);
        admin.MapPost("/brandfiles", Load).WithMetadata(new RequestSizeLimitAttribute(2 * Brandfiles.MaxBytes));
    }

    private static object View(Look look)
    {
        string? Address(string part) =>
            look.Pictures.TryGetValue(part, out var picture) ? $"/branding/{part}?v={picture.Version}" : null;
        return new
        {
            name = look.Name, logo = Address("logo"), background = Address("background"), icon = Address("icon"),
            colours = look.Colours,
        };
    }

    private static IResult Serve(BrandingStore store, string part, HttpContext context)
    {
        var headers = context.Response.Headers;
        headers.CacheControl = "no-cache";
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; sandbox";
        return store.Read().Pictures.TryGetValue(part, out var picture)
            ? Results.Bytes(picture.Bytes, PictureCheck.ContentType(picture.Extension),
                entityTag: new EntityTagHeaderValue($"\"{picture.Version}\""))
            : Results.Json(new ErrorBody("There is no picture."), statusCode: 404);
    }

    private static async Task<object> Change(HttpContext context, BrandingStore store, ActivityLog activity)
    {
        if (!context.Request.HasFormContentType) throw ApiException.BadRequest("The request was not understood.");
        IFormCollection form;
        try
        {
            form = await context.Request.ReadFormAsync(context.RequestAborted);
        }
        catch (Exception e) when (e is InvalidDataException or BadHttpRequestException)
        {
            throw ApiException.BadRequest("Those files are too large, or did not arrive whole.");
        }

        Look look;
        var reset = new List<string>();
        try
        {
            var json = Encoding.UTF8.GetBytes(form["branding"].ToString());
            look = BrandingStore.ReadText(json, strict: true);
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty("reset", out var list) && list.ValueKind != JsonValueKind.Null)
                reset = list.Deserialize<List<string>>()!;
        }
        catch (JsonException)
        {
            throw ApiException.BadRequest("The request was not understood.");
        }

        foreach (var part in BrandingStore.Parts)
        {
            if (form.Files.GetFile(part) is not { } file) continue;
            await using var stream = file.OpenReadStream();
            var bytes = await ReadUpTo(stream, PictureCheck.MaxBytes(part), context.RequestAborted);
            look.Pictures[part] = new Picture(bytes, PictureCheck.Check(part, bytes));
        }

        store.Save(look, reset, replaceAll: false);
        await activity.AddAsync($"{context.SignedInUser()!.Username} changed the branding.");
        return View(store.Read());
    }

    private static IResult Download(BrandingStore store)
    {
        var look = store.Read();
        var name = string.Join('-', new string((look.Name ?? "").ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return Results.File(Brandfiles.Write(look), "application/zip",
            $"{(name.Length > 0 ? name : "vroomserv")}-brandfiles.zip");
    }

    private static async Task<object> Load(HttpContext context, BrandingStore store, ActivityLog activity,
        bool check = false)
    {
        var tooLarge = new ApiException(400, "Brandfiles can be 10 MB at most.", "brandfiles");
        byte[] bytes;
        try
        {
            bytes = await ReadUpTo(context.Request.Body, Brandfiles.MaxBytes, context.RequestAborted);
        }
        catch (BadHttpRequestException)
        {
            throw tooLarge;
        }
        if (bytes.Length > Brandfiles.MaxBytes) throw tooLarge;

        var look = Brandfiles.Read(bytes);
        if (check)
            return new
            {
                name = look.Name,
                logo = look.Pictures.TryGetValue("logo", out var logo)
                    ? $"data:{PictureCheck.ContentType(logo.Extension)};base64,{Convert.ToBase64String(logo.Bytes)}"
                    : null,
            };
        store.Save(look, [], replaceAll: true);
        await activity.AddAsync($"{context.SignedInUser()!.Username} loaded brandfiles.");
        return View(store.Read());
    }

    /// <summary>The whole stream, or one byte more than the limit when it is longer.</summary>
    private static async Task<byte[]> ReadUpTo(Stream stream, int limit, CancellationToken cancel)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[65536];
        int read;
        while (buffer.Length <= limit && (read = await stream.ReadAsync(chunk, cancel)) > 0)
            buffer.Write(chunk, 0, (int)Math.Min(read, limit + 1 - buffer.Length));
        return buffer.ToArray();
    }
}

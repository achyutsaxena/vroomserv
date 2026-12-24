using System.Net;

namespace Vroomserv.Server.Tests;

public class BrandingTests
{
    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    [Fact]
    public async Task Without_a_logo_there_is_none_to_show()
    {
        await using var app = await TestApp.Start();
        using var anyone = new HttpClient { BaseAddress = app.Address };
        Assert.Equal("""{"logo":false}""", await anyone.GetStringAsync("/api/branding"));
        Assert.Equal(HttpStatusCode.NotFound, (await anyone.GetAsync("/branding/logo")).StatusCode);
    }

    [Fact]
    public async Task A_png_in_the_data_folder_is_shown_to_anyone()
    {
        await using var app = await TestApp.Start();
        File.WriteAllBytes(Path.Combine(app.DataPath, "logo.png"), Png);
        using var anyone = new HttpClient { BaseAddress = app.Address };
        Assert.Equal("""{"logo":true}""", await anyone.GetStringAsync("/api/branding"));

        var reply = await anyone.GetAsync("/branding/logo");
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        Assert.Equal("image/png", reply.Content.Headers.ContentType!.MediaType);
        Assert.Equal("no-cache", reply.Headers.CacheControl!.ToString());
        Assert.Equal("nosniff", Assert.Single(reply.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal(Png, await reply.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task The_logo_is_known_before_a_temporary_password_is_replaced()
    {
        await using var app = await TestApp.Start();
        var added = await app.Admin.Post("/api/users", new { username = "kim" });
        using var kim = new Browser(app.Address);
        await kim.Post("/api/auth/login", new { username = "kim", password = (string)added!["temporaryPassword"]! });
        await kim.Get("/api/branding");
    }

    [Theory]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'/>", 0)]
    [InlineData("", 0)]
    [InlineData(null, 1024 * 1024 + 1)]
    public async Task Another_kind_of_file_or_a_large_one_is_not_served(string? text, int size)
    {
        await using var app = await TestApp.Start();
        var bytes = text is null ? new byte[size] : System.Text.Encoding.UTF8.GetBytes(text);
        if (text is null) Png.CopyTo(bytes, 0);
        File.WriteAllBytes(Path.Combine(app.DataPath, "logo.png"), bytes);
        using var anyone = new HttpClient { BaseAddress = app.Address };
        Assert.Equal("""{"logo":false}""", await anyone.GetStringAsync("/api/branding"));
        Assert.Equal(HttpStatusCode.NotFound, (await anyone.GetAsync("/branding/logo")).StatusCode);
    }
}

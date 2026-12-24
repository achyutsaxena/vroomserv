using System.Net;

namespace Vroomserv.Server.Tests;

public class AccountTests
{
    [Fact]
    public async Task First_start_without_a_setup_password_fails_clearly()
    {
        var root = Path.Combine(Path.GetTempPath(), "vroomserv-test-" + Guid.NewGuid().ToString("N"));
        await using var app = Server.App.Build(["--environment=Testing"], builder =>
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Vroomserv:DataPath"] = root,
                ["Vroomserv:SetupPassword"] = "",
            }));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Server.App.InitializeAsync(app));
        Assert.Contains("SetupPassword", error.Message);
    }

    [Fact]
    public async Task A_temporary_password_only_allows_changing_it()
    {
        await using var app = await TestApp.Start();
        var added = await app.Admin.Post("/api/users", new { username = "sam" });
        using var sam = new Browser(app.Address);
        var me = await sam.Post("/api/auth/login",
            new { username = "SAM", password = (string)added!["temporaryPassword"]! });
        Assert.True((bool)me!["mustChangePassword"]!);
        Assert.Equal("driver", (string)me["role"]!);

        var refused = await sam.Get("/api/events", HttpStatusCode.Forbidden);
        Assert.Equal("mustChangePassword", (string)refused!["code"]!);
        await sam.Get("/api/auth/me");
        await sam.Post("/api/auth/change-password",
            new { currentPassword = (string)added["temporaryPassword"]!, newPassword = "short" }, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Drivers_and_strangers_are_refused_admin_and_private_routes()
    {
        await using var app = await TestApp.Start();
        using var sam = await app.AddDriver("sam");
        await sam.Get("/api/users", HttpStatusCode.Forbidden);
        await sam.Post("/api/users", new { username = "eve" }, HttpStatusCode.Forbidden);
        await sam.Get("/api/activity", HttpStatusCode.Forbidden);
        await sam.Post("/api/helper/pairing-code", null, HttpStatusCode.Forbidden);
        await sam.Post("/api/helper/disconnect", null, HttpStatusCode.Forbidden);

        using var stranger = new Browser(app.Address);
        foreach (var url in new[] { "/api/events", "/api/race", "/api/catalogue", "/api/auth/me", "/api/downloads/cars/x" })
            await stranger.Get(url, HttpStatusCode.Unauthorized);
        await stranger.Get("/healthz");
        await stranger.Get("/api/nothing-here", HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Resetting_or_removing_an_account_ends_its_sessions()
    {
        await using var app = await TestApp.Start();
        using var sam = await app.AddDriver("sam");
        using var kim = await app.AddDriver("kim");
        var users = (await app.Admin.Get("/api/users"))!.AsArray();
        int Id(string name) => (int)users.Single(u => (string)u!["username"]! == name)!["id"]!;

        await using var live = await sam.Listen();
        var closed = new TaskCompletionSource();
        live.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };

        await app.Admin.Post($"/api/users/{Id("sam")}/reset-password");
        await sam.Get("/api/auth/me", HttpStatusCode.Unauthorized);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await app.Admin.Send(HttpMethod.Delete, $"/api/users/{Id("kim")}", expect: HttpStatusCode.NoContent);
        await kim.Get("/api/auth/me", HttpStatusCode.Unauthorized);
        await app.Admin.Send(HttpMethod.Delete, $"/api/users/{Id("admin")}", expect: HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Repeated_wrong_passwords_are_slowed_down()
    {
        await using var app = await TestApp.Start();
        using var guesser = new Browser(app.Address);
        for (var i = 0; i < 5; i++)
            await guesser.Post("/api/auth/login", new { username = "admin", password = "wrong" }, HttpStatusCode.Unauthorized);
        await guesser.Post("/api/auth/login", new { username = "admin", password = TestApp.AdminPassword },
            HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Changes_from_another_site_are_refused_and_the_cookie_is_locked_down()
    {
        await using var app = await TestApp.Start();
        app.Admin.Http.DefaultRequestHeaders.Add("Origin", "http://evil.example");
        await app.Admin.Post("/api/users", new { username = "eve" }, HttpStatusCode.Forbidden);
        app.Admin.Http.DefaultRequestHeaders.Remove("Origin");
        app.Admin.Http.DefaultRequestHeaders.Add("Origin", app.Address.GetLeftPart(UriPartial.Authority));
        await app.Admin.Post("/api/users", new { username = "eve" });

        using var http = new HttpClient { BaseAddress = app.Address };
        var response = await http.PostAsync("/api/auth/login",
            System.Net.Http.Json.JsonContent.Create(new { username = "admin", password = TestApp.AdminPassword }));
        var cookie = response.Headers.GetValues("Set-Cookie").Single().ToLowerInvariant();
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=lax", cookie);
        Assert.DoesNotContain("secure", cookie);   // plain http must work
    }
}

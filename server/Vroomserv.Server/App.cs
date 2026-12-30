using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.FileProviders;
using Vroomserv.Server.Accounts;
using Vroomserv.Server.Activity;
using Vroomserv.Server.Branding;
using Vroomserv.Server.Catalogue;
using Vroomserv.Server.Data;
using Vroomserv.Server.Downloads;
using Vroomserv.Server.Events;
using Vroomserv.Server.HelperLink;
using Vroomserv.Server.Racing;
using Vroomserv.Server.Web;
using Vroomserv.Shared;

namespace Vroomserv.Server;

public static class App
{
    /// <param name="configure">Lets tests change the configuration or replace services.</param>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        // Quiet logs even without appsettings.json, as in the single-file program. Anything else overrides.
        builder.Configuration.Sources.Insert(0, new MemoryConfigurationSource
        {
            InitialData = new Dictionary<string, string?>
            {
                ["Logging:LogLevel:Microsoft.AspNetCore"] = "Warning",
                ["Logging:LogLevel:Microsoft.EntityFrameworkCore"] = "Warning",
            },
        });
        configure?.Invoke(builder);
        if (builder.Configuration["urls"] is null)
            builder.WebHost.UseUrls("http://*:8100");

        var options = builder.Configuration.GetSection("Vroomserv").Get<AppOptions>() ?? new AppOptions();
        options.DataPath = Path.GetFullPath(options.DataPath);
        Directory.CreateDirectory(options.DataPath);

        var services = builder.Services;
        services.AddSingleton(options);
        services.AddDbContextFactory<AppDb>(db =>
            db.UseSqlite($"Data Source={Path.Combine(options.DataPath, "vroomserv.db")}"));
        services.ConfigureHttpJsonOptions(json => json.SerializerOptions.Converters.Add(EnumConverter()));
        services.AddSignalR().AddJsonProtocol(json => json.PayloadSerializerOptions.Converters.Add(EnumConverter()));
        services.AddRequestDecompression();
        services.Configure<RouteHandlerOptions>(route => route.ThrowOnBadRequest = true);
        services.AddVroomservAuth(options);

        services.AddSingleton<Connections>();
        services.AddSingleton<Notifier>();
        services.AddSingleton<ActivityLog>();
        services.AddSingleton<BrandingStore>();
        services.AddSingleton<CatalogueStore>();
        services.AddSingleton<RaceFileStore>();
        services.AddSingleton<Transfers>();
        services.AddSingleton<HelperConnection>();
        services.AddSingleton<EventService>();
        services.AddSingleton<PrepareSignal>();
        services.AddSingleton<GetReady>();
        services.AddHostedService(sp => sp.GetRequiredService<GetReady>());
        services.AddSingleton<Importer>();
        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<PairingCodes>();
        if (services.All(s => s.ServiceType != typeof(IAcServer)))
            services.AddSingleton<IAcServer, AcServer>();
        if (services.All(s => s.ServiceType != typeof(RaceServerHash)))
            services.AddSingleton(RaceServerHash.Official);
        services.AddSingleton<RaceManager>();
        services.AddHostedService(sp => sp.GetRequiredService<RaceManager>());

        var app = builder.Build();

        // The single-file program carries the screens inside it; other builds read them from wwwroot.
        if (typeof(App).Assembly.GetManifestResourceNames().Contains("Microsoft.Extensions.FileProviders.Embedded.Manifest.xml"))
            app.Environment.WebRootFileProvider = new ManifestEmbeddedFileProvider(typeof(App).Assembly, "wwwroot");

        app.UseMiddleware<ErrorMiddleware>();
        app.UseMiddleware<OriginMiddleware>();
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseRouting();
        app.UseRequestDecompression();
        app.UseAuthentication();
        app.UseMiddleware<PasswordChangeMiddleware>();
        app.UseMiddleware<HelperTokenMiddleware>();
        app.UseAuthorization();

        app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));
        app.MapBranding();
        app.MapAccounts();
        app.MapCatalogue();
        app.MapEvents();
        app.MapRace();
        app.MapDownloads();
        app.MapHelperLink();
        app.MapActivity();
        app.MapHub<AppHub>("/hubs/app").RequireAuthorization();
        app.MapHub<HelperHub>(HelperProtocol.HubPath);

        // Unknown API and hub addresses are errors; everything else is a page of the web app.
        app.Map("/api/{**rest}", () => Results.Json(new ErrorBody("There is nothing at this address."), statusCode: 404));
        app.Map("/hubs/{**rest}", () => Results.NotFound());
        app.MapFallbackToFile("index.html");
        return app;
    }

    /// <summary>Everything that must happen before the first request.</summary>
    public static async Task InitializeAsync(WebApplication app)
    {
        var services = app.Services;
        var options = services.GetRequiredService<AppOptions>();
        Directory.CreateDirectory(options.EventsPath);
        foreach (var folder in Directory.GetDirectories(options.EventsPath)) FileTree.OpenResults(folder);
        Directory.CreateDirectory(options.ThumbsPath);
        if (Directory.Exists(options.TempPath)) Directory.Delete(options.TempPath, true);
        Directory.CreateDirectory(options.TempPath);

        await using (var db = await services.GetRequiredService<IDbContextFactory<AppDb>>().CreateDbContextAsync())
        {
            await db.Database.MigrateAsync();
            await FirstAdmin.CreateAsync(db, options);
            var adminId = await db.Users.Where(u => u.Role == Role.Admin).OrderBy(u => u.Id).Select(u => u.Id).FirstAsync();
            services.GetRequiredService<CatalogueStore>().Load(adminId);
            services.GetRequiredService<PairingCodes>().Seed(adminId, options.PairingCode);
        }
        services.GetRequiredService<RaceFileStore>().Cleanup();

        await services.GetRequiredService<Importer>().RunAsync();
    }

    private static JsonStringEnumConverter EnumConverter() => new(JsonNamingPolicy.CamelCase);
}

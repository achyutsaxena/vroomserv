using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Vroomserv.Server.Tests;

public class BrandingTests
{
    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
    private static readonly byte[] Webp = [.. "RIFF"u8, 4, 0, 0, 0, .. "WEBP"u8, 1];
    private static readonly byte[] Svg = Text("<svg xmlns='http://www.w3.org/2000/svg'><rect width='1' height='1'/></svg>");
    private const string Nothing = """{"name":null,"logo":null,"background":null,"icon":null,"colours":{}}""";
    private const string Ns = "xmlns='http://www.w3.org/2000/svg' xmlns:x='http://www.w3.org/1999/xlink'";

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    private static HttpClient Anyone(TestApp app) => new() { BaseAddress = app.Address };

    private static Task<string> Look(HttpClient http) => http.GetStringAsync("/api/branding");

    private static async Task<JsonNode> Put(Browser by, string json, HttpStatusCode expect = HttpStatusCode.OK,
        params (string Part, byte[] Bytes)[] files)
    {
        var form = new MultipartFormDataContent { { new StringContent(json), "branding" } };
        foreach (var (part, bytes) in files) form.Add(new ByteArrayContent(bytes), part, "anything.bin");
        var reply = await by.Http.PutAsync("/api/branding", form);
        var text = await reply.Content.ReadAsStringAsync();
        Assert.True(reply.StatusCode == expect, $"{(int)reply.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task<JsonNode> Load(Browser by, byte[] zip, HttpStatusCode expect = HttpStatusCode.OK,
        bool check = false)
    {
        var reply = await by.Http.PostAsync("/api/branding/brandfiles" + (check ? "?check=true" : ""),
            new ByteArrayContent(zip));
        var text = await reply.Content.ReadAsStringAsync();
        Assert.True(reply.StatusCode == expect, $"{(int)reply.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static byte[] Zip(params (string Name, byte[] Bytes)[] files)
    {
        var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, bytes) in files)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(bytes);
            }
        return buffer.ToArray();
    }

    private static async Task<byte[]?> Picture(HttpClient http, string part)
    {
        var reply = await http.GetAsync("/branding/" + part);
        return reply.StatusCode == HttpStatusCode.NotFound ? null : await reply.Content.ReadAsByteArrayAsync();
    }

    private static string Stored(TestApp app, string name) => Path.Combine(app.DataPath, "branding", name);

    [Fact]
    public async Task With_nothing_set_there_is_nothing_to_show()
    {
        await using var app = await TestApp.Start();
        using var anyone = Anyone(app);
        Assert.Equal(Nothing, await Look(anyone));
        foreach (var part in new[] { "logo", "background", "icon" })
            Assert.Null(await Picture(anyone, part));
    }

    [Fact]
    public async Task A_saved_look_is_read_back_and_logged()
    {
        await using var app = await TestApp.Start();
        var saved = await Put(app.Admin, """{"name":" Grassland Racing ","colours":{"accent":"#2f9460"},"reset":[]}""",
            files: [("logo", Jpeg), ("background", Webp), ("icon", Svg)]);
        using var anyone = Anyone(app);
        var look = JsonNode.Parse(await Look(anyone))!;
        Assert.Equal(saved.ToJsonString(), look.ToJsonString());
        Assert.Equal("Grassland Racing", (string)look["name"]!);
        Assert.Equal("""{"accent":"#2f9460"}""", look["colours"]!.ToJsonString());
        Assert.StartsWith("/branding/logo?v=", (string)look["logo"]!);
        Assert.Equal(Jpeg, await Picture(anyone, "logo"));
        Assert.Equal(Webp, await Picture(anyone, "background"));
        Assert.Equal(Svg, await Picture(anyone, "icon"));
        Assert.True(File.Exists(Stored(app, "logo.jpg")));
        var activity = await app.Admin.Get("/api/activity");
        Assert.Equal("admin changed the branding.", (string)activity![0]!["text"]!);
    }

    [Fact]
    public async Task A_picture_is_kept_replaced_or_reset()
    {
        await using var app = await TestApp.Start();
        var first = await Put(app.Admin, """{"name":"A","colours":{}}""", files: [("logo", Png), ("icon", Png)]);
        var second = await Put(app.Admin, """{"colours":{}}""");
        Assert.Null(second["name"]);
        Assert.Equal((string)first["logo"]!, (string)second["logo"]!);

        var third = await Put(app.Admin, """{"colours":{},"reset":["icon"]}""", files: [("logo", Svg)]);
        Assert.NotEqual((string)first["logo"]!, (string)third["logo"]!);
        Assert.Null(third["icon"]);
        Assert.False(File.Exists(Stored(app, "logo.png")));
        Assert.True(File.Exists(Stored(app, "logo.svg")));
        Assert.False(Directory.Exists(Path.Combine(app.DataPath, "branding.new")));
    }

    [Fact]
    public async Task Only_the_admin_changes_saves_and_loads()
    {
        await using var app = await TestApp.Start();
        using var driver = await app.AddDriver("sam");
        using var nobody = new Browser(app.Address);
        var added = await app.Admin.Post("/api/users", new { username = "kim" });
        using var kim = new Browser(app.Address);
        await kim.Post("/api/auth/login", new { username = "kim", password = (string)added!["temporaryPassword"]! });
        await kim.Get("/api/branding");

        foreach (var (by, status) in new[]
        {
            (driver, HttpStatusCode.Forbidden), (nobody, HttpStatusCode.Unauthorized), (kim, HttpStatusCode.Forbidden),
        })
        {
            await Put(by, """{"name":"Mine","colours":{}}""", status);
            await Load(by, Zip(("logo.png", Png)), status);
            await Load(by, Zip(("logo.png", Png)), status, check: true);
            await by.Get("/api/branding/brandfiles", status);
        }
        using var anyone = Anyone(app);
        Assert.Equal(Nothing, await Look(anyone));
    }

    [Theory]
    [InlineData("logo", "text")]
    [InlineData("logo", "empty")]
    [InlineData("logo", "large")]
    [InlineData("background", "svg")]
    [InlineData("background", "large")]
    [InlineData("icon", "jpeg")]
    [InlineData("icon", "large")]
    public async Task A_wrong_or_large_picture_changes_nothing(string part, string what)
    {
        await using var app = await TestApp.Start();
        await Put(app.Admin, """{"name":"Old","colours":{}}""", files: [("logo", Png)]);
        using var anyone = Anyone(app);
        var before = await Look(anyone);

        var bytes = what switch
        {
            "text" => Text("hello"),
            "svg" => Svg,
            "jpeg" => Jpeg,
            "large" => new byte[(part == "background" ? 5 : 1) * 1024 * 1024 + 1],
            _ => [],
        };
        if (what == "large") Png.CopyTo(bytes, 0);
        var reply = await Put(app.Admin, """{"name":"New","colours":{}}""", HttpStatusCode.BadRequest, (part, bytes));
        Assert.Equal(part, (string)reply["code"]!);
        if (what == "large") Assert.Contains("MB at most", (string)reply["message"]!);
        var zipped = await Load(app.Admin, Zip(("branding.json", Text("{}")), (part + ".png", bytes)), HttpStatusCode.BadRequest);
        Assert.Equal(part, (string)zipped["code"]!);
        Assert.Equal(before, await Look(anyone));
    }

    [Theory]
    [InlineData("name", """{"name":"","colours":{}}""")]
    [InlineData("name", """{"name":"12345678901234567890123456789012345678901","colours":{}}""")]
    [InlineData("name", """{"name":5,"colours":{}}""")]
    [InlineData("colours", """{"colours":{"accent":"green"}}""")]
    [InlineData("colours", """{"colours":{"accent":"#fff"}}""")]
    [InlineData("colours", """{"colours":{"accent":"#2f9460\n"}}""")]
    [InlineData("colours", """{"colours":{"sky":"#2f9460"}}""")]
    [InlineData("colours", """{"colours":[]}""")]
    public async Task A_bad_name_or_colour_changes_nothing(string code, string json)
    {
        await using var app = await TestApp.Start();
        var reply = await Put(app.Admin, json, HttpStatusCode.BadRequest, ("logo", Png));
        Assert.Equal(code, (string)reply["code"]!);
        var zipped = await Load(app.Admin, Zip(("branding.json", Text(json))), HttpStatusCode.BadRequest);
        Assert.Equal(code, (string)zipped["code"]!);
        using var anyone = Anyone(app);
        Assert.Equal(Nothing, await Look(anyone));
    }

    public static TheoryData<string> BadSvgs => new()
    {
        $"<svg {Ns}><script>alert(1)</script></svg>",
        $"<svg {Ns}><SCRIPT/></svg>",
        $"<svg {Ns} onload='alert(1)'/>",
        $"<svg {Ns}><rect OnClick='a()'/></svg>",
        $"<svg {Ns}><foreignObject/></svg>",
        $"<svg {Ns}><handler/></svg>",
        $"<svg {Ns}><h:img xmlns:h='http://www.w3.org/1999/xhtml'/></svg>",
        $"<svg {Ns}><image x:href='https://example.com/a.png'/></svg>",
        $"<svg {Ns}><image href='other.png'/></svg>",
        $"<svg {Ns}><a x:href='javascript:alert(1)'/></svg>",
        $"<svg {Ns}><image href='data:image/svg+xml;base64,AAAA'/></svg>",
        $"<svg {Ns} xml:base='https://example.com/'/>",
        $"<svg {Ns}><set attributeName='xlink:href' to='#a'/></svg>",
        $"<svg {Ns}><animate attributeName='onclick' values='a()'/></svg>",
        $"<?xml-stylesheet href='a.css'?><svg {Ns}/>",
        $"<svg {Ns}><style>@import 'a.css';</style></svg>",
        $"<svg {Ns}><style>@im<!---->port 'a.css';</style></svg>",
        $"<svg {Ns}><style>a {{ fill: url(https://example.com/a) }}</style></svg>",
        $"<svg {Ns}><style><![CDATA[a {{ fill: u\\72l(a) }}]]></style></svg>",
        $"<svg {Ns}><rect fill='url(a.svg#b)'/></svg>",
        $"<svg {Ns}><rect fill='u\\72l(a.svg#b)'/></svg>",
        $"<svg {Ns}><rect style='background: image-set(\"a.png\" 1x)'/></svg>",
        $"<svg {Ns}><rect style='width: expression(alert(1))'/></svg>",
        $"<!DOCTYPE svg [<!ENTITY a \"b\">]><svg {Ns}>&a;</svg>",
        $"<!DOCTYPE svg [<!ATTLIST svg onload CDATA \"a()\">]><svg {Ns}/>",
        $"<?xml version='1.0' encoding='UTF-7'?><svg {Ns}/>",
        "<svg/>",
        "<html xmlns='http://www.w3.org/1999/xhtml'/>",
        $"<svg {Ns}><rect></svg>",
    };

    [Theory]
    [MemberData(nameof(BadSvgs))]
    public async Task A_dangerous_or_broken_svg_is_refused(string svg)
    {
        await using var app = await TestApp.Start();
        var reply = await Put(app.Admin, """{"colours":{}}""", HttpStatusCode.BadRequest, ("logo", Text(svg)));
        Assert.Equal("logo", (string)reply["code"]!);
        Assert.Contains("SVG", (string)reply["message"]!);
        if (svg.Contains("<script")) Assert.Contains("has a script in it", (string)reply["message"]!);
        if (svg.Contains("example.com")) Assert.Contains("links to something outside", (string)reply["message"]!);
        using var anyone = Anyone(app);
        Assert.Equal(Nothing, await Look(anyone));
    }

    [Fact]
    public async Task An_svg_that_is_not_utf8_is_refused()
    {
        await using var app = await TestApp.Start();
        byte[] bytes = [.. Text($"<svg {Ns}><title>"), 0xE9, .. Text("</title></svg>")];
        await Put(app.Admin, """{"colours":{}}""", HttpStatusCode.BadRequest, ("icon", bytes));
    }

    public static TheoryData<string> GoodSvgs => new()
    {
        $"""
        ﻿<?xml version="1.0" encoding="utf-8"?>
        <!-- Generator: Adobe Illustrator -->
        <!DOCTYPE svg PUBLIC "-//W3C//DTD SVG 1.1//EN" "http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd">
        <svg version="1.1" {Ns} xml:space="preserve"><style type="text/css">.st0{'{'}fill:url(#a);{'}'}</style><path class="st0" d="M0 0"/></svg>
        """,
        $"""
        <?xml version="1.0" encoding="UTF-8" standalone="no"?>
        <svg {Ns} xmlns:inkscape="http://www.inkscape.org/namespaces/inkscape"
             xmlns:sodipodi="http://sodipodi.sourceforge.net/DTD/sodipodi-0.0.dtd"
             xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns:dc="http://purl.org/dc/elements/1.1/"
             inkscape:export-filename="C:\Users\me\logo.png" sodipodi:docname="logo.svg">
          <sodipodi:namedview pagecolor="#ffffff"/>
          <metadata><rdf:RDF><rdf:Description rdf:about=""><dc:format>image/svg+xml</dc:format></rdf:Description></rdf:RDF></metadata>
          <linearGradient id="a"/><linearGradient id="b" x:href="#a"/>
          <rect style="fill:url( '#a' )" inkscape:label="one"/>
          <image href="data:image/png;base64,iVBORw0KGgo="/>
          <animate attributeName="opacity" values="0;1"/>
        </svg>
        """,
    };

    [Theory]
    [MemberData(nameof(GoodSvgs))]
    public async Task A_normal_svg_is_used(string svg)
    {
        await using var app = await TestApp.Start();
        await Put(app.Admin, """{"colours":{}}""", files: [("logo", Text(svg))]);
        using var anyone = Anyone(app);
        var reply = await anyone.GetAsync("/branding/logo");
        Assert.Equal("image/svg+xml", reply.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Text(svg), await reply.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Pictures_are_sent_with_safe_headers_and_an_etag()
    {
        await using var app = await TestApp.Start();
        var saved = await Put(app.Admin, """{"colours":{}}""", files: [("logo", Png)]);
        using var anyone = Anyone(app);
        var reply = await anyone.GetAsync((string)saved["logo"]!);
        Assert.Equal("image/png", reply.Content.Headers.ContentType!.MediaType);
        Assert.Equal("no-cache", reply.Headers.CacheControl!.ToString());
        Assert.Equal("nosniff", Assert.Single(reply.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("default-src 'none'; style-src 'unsafe-inline'; img-src data:; sandbox",
            Assert.Single(reply.Headers.GetValues("Content-Security-Policy")));
        var tag = reply.Headers.ETag!;
        Assert.EndsWith(tag.Tag.Trim('"'), (string)saved["logo"]!);

        using var again = new HttpRequestMessage(HttpMethod.Get, "/branding/logo");
        again.Headers.IfNoneMatch.Add(new EntityTagHeaderValue(tag.Tag));
        Assert.Equal(HttpStatusCode.NotModified, (await anyone.SendAsync(again)).StatusCode);
    }

    [Fact]
    public async Task Brandfiles_give_another_server_the_same_look()
    {
        await using var first = await TestApp.Start();
        await Put(first.Admin, """{"name":"Grassland Racing","colours":{"accent":"#2f9460","highlight":"#c8b380"}}""",
            files: [("logo", Svg), ("background", Jpeg), ("icon", Png)]);
        var download = await first.Admin.Http.GetAsync("/api/branding/brandfiles");
        Assert.Equal("grassland-racing-brandfiles.zip", download.Content.Headers.ContentDisposition!.FileName);
        var zip = await download.Content.ReadAsByteArrayAsync();

        await using var second = await TestApp.Start();
        using var anyone = Anyone(second);
        var checkedOnly = await Load(second.Admin, zip, check: true);
        Assert.Equal("Grassland Racing", (string)checkedOnly["name"]!);
        Assert.Equal("data:image/svg+xml;base64," + Convert.ToBase64String(Svg), (string)checkedOnly["logo"]!);
        Assert.Equal(Nothing, await Look(anyone));
        Assert.False(Directory.Exists(Path.Combine(second.DataPath, "branding")));

        var loaded = await Load(second.Admin, zip);
        Assert.Equal("Grassland Racing", (string)loaded["name"]!);
        Assert.Equal("""{"accent":"#2f9460","highlight":"#c8b380"}""", loaded["colours"]!.ToJsonString());
        Assert.Equal(Svg, await Picture(anyone, "logo"));
        Assert.Equal(Jpeg, await Picture(anyone, "background"));
        Assert.Equal(Png, await Picture(anyone, "icon"));
        var activity = await second.Admin.Get("/api/activity");
        Assert.Equal("admin loaded brandfiles.", (string)activity![0]!["text"]!);
    }

    [Fact]
    public async Task Brandfiles_replace_the_whole_look_and_may_be_in_a_folder()
    {
        await using var app = await TestApp.Start();
        await Put(app.Admin, """{"name":"Old","colours":{"text":"#000000"}}""", files: [("background", Png)]);
        var loaded = await Load(app.Admin, Zip(("my look/Logo.PNG", Jpeg), ("my look/notes.txt", Png),
            ("__MACOSX/my look/._logo.png", Text("junk"))));
        Assert.Null(loaded["name"]);
        Assert.Null(loaded["background"]);
        Assert.Equal("{}", loaded["colours"]!.ToJsonString());
        Assert.True(File.Exists(Stored(app, "logo.jpg")));
        using var anyone = Anyone(app);
        Assert.Equal("vroomserv-brandfiles.zip", (await app.Admin.Http.GetAsync("/api/branding/brandfiles"))
            .Content.Headers.ContentDisposition!.FileName);
    }

    public static TheoryData<string> BadZips => new() { "broken", "useless", "twice", "types", "json", "text", "many", "large" };

    [Theory]
    [MemberData(nameof(BadZips))]
    public async Task Bad_brandfiles_change_nothing(string what)
    {
        await using var app = await TestApp.Start();
        await Put(app.Admin, """{"name":"Old","colours":{}}""", files: [("logo", Png)]);
        using var anyone = Anyone(app);
        var before = await Look(anyone);

        var zip = what switch
        {
            "broken" => Text("this is no zip"),
            "useless" => Zip(("readme.txt", Png)),
            "twice" => Zip(("logo.png", Png), ("a/logo.svg", Svg)),
            "types" => Zip(("branding.json", Text("{}")), ("a/branding.json", Text("{}"))),
            "json" => Zip(("branding.json", Text("{ name: ")), ("logo.png", Png)),
            "text" => Zip(("branding.json", new byte[64 * 1024 + 1])),
            "many" => Zip(Enumerable.Range(0, 201).Select(i => ($"{i}.txt", Png)).Append(("logo.png", Png)).ToArray()),
            _ => new byte[10 * 1024 * 1024 + 1],
        };
        foreach (var check in new[] { true, false })
        {
            var reply = await Load(app.Admin, zip, HttpStatusCode.BadRequest, check);
            Assert.Equal("brandfiles", (string)reply["code"]!);
        }
        Assert.Equal(before, await Look(anyone));
    }

    [Fact]
    public async Task An_entry_that_unpacks_past_its_limit_is_refused()
    {
        await using var app = await TestApp.Start();
        var bytes = new byte[50 * 1024 * 1024];
        Png.CopyTo(bytes, 0);
        var reply = await Load(app.Admin, Zip(("logo.png", bytes)), HttpStatusCode.BadRequest);
        Assert.Equal("logo", (string)reply["code"]!);
    }

    [Fact]
    public async Task Files_changed_by_hand_are_used_as_far_as_they_are_right()
    {
        await using var app = await TestApp.Start();
        Directory.CreateDirectory(Path.Combine(app.DataPath, "branding"));
        using var anyone = Anyone(app);
        File.WriteAllBytes(Stored(app, "logo.png"), Png);
        File.WriteAllBytes(Stored(app, "icon.jpg"), Jpeg);
        File.WriteAllText(Stored(app, "branding.json"), "{ broken");
        var look = JsonNode.Parse(await Look(anyone))!;
        Assert.Null(look["name"]);
        Assert.Null(look["icon"]);
        Assert.NotNull(look["logo"]);
        Assert.Equal("{}", look["colours"]!.ToJsonString());

        File.WriteAllText(Stored(app, "branding.json"), """
            // by hand
            { "name": "Club", "colours": { "accent": "red", "text": "#ABCDEF", "sky": "#000000", }, }
            """, new UTF8Encoding(true));
        look = JsonNode.Parse(await Look(anyone))!;
        Assert.Equal("Club", (string)look["name"]!);
        Assert.Equal("""{"text":"#ABCDEF"}""", look["colours"]!.ToJsonString());
    }

    [Fact]
    public async Task An_old_logo_is_used_and_copied_on_the_first_save()
    {
        await using var app = await TestApp.Start();
        var legacy = Path.Combine(app.DataPath, "logo.png");
        File.WriteAllBytes(legacy, Png);
        using var anyone = Anyone(app);
        Assert.Equal(Png, await Picture(anyone, "logo"));

        await Put(app.Admin, """{"name":"Club","colours":{}}""");
        Assert.Equal(Png, File.ReadAllBytes(Stored(app, "logo.png")));
        Assert.Equal(Png, await Picture(anyone, "logo"));

        await Put(app.Admin, """{"colours":{},"reset":["logo"]}""");
        Assert.Null(await Picture(anyone, "logo"));
        Assert.True(File.Exists(legacy));
    }

    [Fact]
    public async Task An_old_logo_reset_on_the_first_save_is_not_copied()
    {
        await using var app = await TestApp.Start();
        File.WriteAllBytes(Path.Combine(app.DataPath, "logo.png"), Png);
        await Put(app.Admin, """{"colours":{},"reset":["logo"]}""");
        using var anyone = Anyone(app);
        Assert.Equal(Nothing, await Look(anyone));
    }

    [Theory]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'/>", 0)]
    [InlineData(null, 1024 * 1024 + 1)]
    public async Task An_old_logo_must_be_a_small_png(string? text, int size)
    {
        await using var app = await TestApp.Start();
        var bytes = text is null ? new byte[size] : Text(text);
        if (text is null) Png.CopyTo(bytes, 0);
        File.WriteAllBytes(Path.Combine(app.DataPath, "logo.png"), bytes);
        using var anyone = Anyone(app);
        Assert.Equal(Nothing, await Look(anyone));
    }

    [Fact]
    public async Task The_look_survives_a_save_that_stopped_halfway()
    {
        await using var app = await TestApp.Start();
        await Put(app.Admin, """{"name":"Club","colours":{}}""", files: [("logo", Png)]);
        var folder = Path.Combine(app.DataPath, "branding");
        Directory.Move(folder, folder + ".old");
        Directory.CreateDirectory(folder + ".new");

        using var anyone = Anyone(app);
        Assert.Equal("Club", (string)JsonNode.Parse(await Look(anyone))!["name"]!);
        Assert.Equal(Png, await Picture(anyone, "logo"));
        await Put(app.Admin, """{"name":"Club 2","colours":{}}""");
        Assert.False(Directory.Exists(folder + ".new"));
        Assert.False(Directory.Exists(folder + ".old"));
        Assert.Equal(Png, await Picture(anyone, "logo"));
    }

    [Fact]
    public async Task A_folder_the_app_may_not_empty_does_not_block_later_saves()
    {
        if (OperatingSystem.IsWindows()) return; // folder rights as after docker cp
        await using var app = await TestApp.Start();
        await Put(app.Admin, """{"name":"Club","colours":{}}""", files: [("logo", Png)]);
        File.SetUnixFileMode(Path.Combine(app.DataPath, "branding"), UnixFileMode.UserRead | UnixFileMode.UserExecute);

        await Put(app.Admin, """{"name":"Club 2","colours":{}}""");
        await Put(app.Admin, """{"name":"Club 3","colours":{}}""");
        using var anyone = Anyone(app);
        Assert.Equal("Club 3", (string)JsonNode.Parse(await Look(anyone))!["name"]!);
        Assert.Equal(Png, await Picture(anyone, "logo"));

        foreach (var left in Directory.GetDirectories(app.DataPath, "branding.old*"))
            File.SetUnixFileMode(left, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}

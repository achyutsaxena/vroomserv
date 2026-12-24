// The server as Vroom Helper sees it: it answers /healthz and pairing, and starts a child, as acServer would be.
using System.Diagnostics;
using System.Net;
using System.Text.Json;

if (args is ["child"])
{
    Thread.Sleep(Timeout.Infinite);
}

var data = Environment.GetEnvironmentVariable("Vroomserv__DataPath")!;
var child = Process.Start(Environment.ProcessPath!, "child");
File.WriteAllText(Path.Combine(data, "pids.txt"), $"{Environment.ProcessId} {child.Id}");
File.WriteAllLines(Path.Combine(data, "settings-seen.txt"),
    new[] { "AdminName", "SetupPassword", "PairingCode", "ImportPath" }
        .Select(n => $"{n}={Environment.GetEnvironmentVariable("Vroomserv__" + n)}"));
File.WriteAllText(Path.Combine(data, "vroomserv.db"), "");

var listener = new HttpListener();
listener.Prefixes.Add(Environment.GetEnvironmentVariable("ASPNETCORE_URLS") + "/");
listener.Start();
while (true)
{
    var context = listener.GetContext();
    if (context.Request.Url!.AbsolutePath == "/api/helper/pair")
    {
        var code = JsonDocument.Parse(context.Request.InputStream).RootElement.GetProperty("code").GetString();
        var right = code == Environment.GetEnvironmentVariable("Vroomserv__PairingCode");
        context.Response.StatusCode = right ? 200 : 401;
        context.Response.ContentType = "application/json";
        context.Response.OutputStream.Write(right ? """{"token":"test-token"}"""u8 : "{}"u8);
    }
    else if (context.Request.Url.AbsolutePath != "/healthz") context.Response.StatusCode = 404;
    context.Response.Close();
}

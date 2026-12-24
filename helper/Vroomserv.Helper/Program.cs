using System.Security.Cryptography;
using System.Text;
using Vroomserv.Helper.Core;

namespace Vroomserv.Helper;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // "--data <folder>" keeps a test run apart from the real settings.
        var data = args is ["--data", var folder] ? Path.GetFullPath(folder) : Settings.DefaultFolder;
        var name = @"Local\VroomHelper" + (data == Settings.DefaultFolder
            ? "" : "-" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(data.ToUpperInvariant())))[..8]);

        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-show");
        using var mutex = new Mutex(true, name, out var first);
        if (!first)
        {
            show.Set(); // the running copy opens its window
            return;
        }

        ApplicationConfiguration.Initialize();
        var service = new HelperService(data);
        using var server = new LocalServer(data, Path.Combine(AppContext.BaseDirectory, "server", "Vroomserv.Server.exe"));
        var window = new MainWindow(service, server);
        _ = window.Handle; // so the signal below can reach it

        var waiting = ThreadPool.RegisterWaitForSingleObject(show,
            (_, _) => window.BeginInvoke(window.ShowFromTray), null, Timeout.Infinite, executeOnlyOnce: false);
        service.Start();
        window.StartRememberedServer();
        Application.Run(window);

        waiting.Unregister(null);
        Task.Run(() => service.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(3));
    }
}

using Microsoft.EntityFrameworkCore;
using Vroomserv.Server.Data;

namespace Vroomserv.Server.Events;

/// <summary>Copies existing server folders into events, once each. The import folder is only read.</summary>
public class Importer(IDbContextFactory<AppDb> dbs, AppOptions options, ILogger<Importer> log)
{
    public async Task RunAsync()
    {
        if (string.IsNullOrWhiteSpace(options.ImportPath) || !Directory.Exists(options.ImportPath)) return;
        await using var db = await dbs.CreateDbContextAsync();
        var done = (await db.ImportedFolders.Select(f => f.Name).ToListAsync()).ToHashSet(StringComparer.Ordinal);

        string[] folders;
        try { folders = Directory.GetDirectories(options.ImportPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning(e, "The import folder cannot be read");
            return;
        }

        foreach (var folder in folders.Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(folder);
            if (done.Contains(name) || !File.Exists(Path.Combine(folder, "cfg", "server_cfg.ini"))) continue;
            try
            {
                await ImportAsync(db, folder, name);
                log.LogInformation("Imported {Name}", name);
            }
            catch (Exception e)
            {
                log.LogWarning(e, "Could not import {Name}", name);
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task ImportAsync(AppDb db, string folder, string name)
    {
        var temp = Path.Combine(options.TempPath, "import-" + Guid.NewGuid().ToString("N"));
        foreach (var part in new[] { "cfg", "content", "system" })
            FileTree.Copy(Path.Combine(folder, part), Path.Combine(temp, part), log);

        var serverText = File.ReadAllText(Path.Combine(temp, "cfg", "server_cfg.ini"));
        var entryPath = Path.Combine(temp, "cfg", "entry_list.ini");
        var entryText = File.Exists(entryPath) ? File.ReadAllText(entryPath) : "";
        var (input, slots) = EventIni.Read(name, IniFile.Parse(serverText), IniFile.Parse(entryText), temp);

        var row = new EventRow
        {
            Name = name, State = EventState.Ready, Imported = true, Slots = slots,
            InputJson = EventService.Json(input), BaseServerIni = serverText, BaseEntryIni = entryText,
        };

        await using var transaction = await db.Database.BeginTransactionAsync();
        db.Events.Add(row);
        db.ImportedFolders.Add(new ImportedFolder { Name = name });
        await db.SaveChangesAsync();
        var target = options.EventPath(row.Id);
        if (Directory.Exists(target)) Directory.Delete(target, true);
        Directory.Move(temp, target);
        await transaction.CommitAsync();
    }
}

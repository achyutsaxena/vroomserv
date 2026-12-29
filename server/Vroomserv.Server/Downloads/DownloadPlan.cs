using Vroomserv.Server.Catalogue;
using Vroomserv.Server.Events;
using Vroomserv.Shared;

namespace Vroomserv.Server.Downloads;

public record PlanItem(ContentKind Kind, string Id, string Version, string Name, long SizeBytes);
public record PlanPart(int UserId, string Username, bool Online, List<PlanItem> Items, long SizeBytes);

/// <summary>Where one person gets an event's content from.</summary>
public record DownloadPlan(List<PlanPart> Parts, List<PlanItem> Have, List<PlanItem> Missing, List<PlanItem> Original)
{
    public static DownloadPlan For(EventInput input, int? ownerId, int userId, CatalogueData data,
        IReadOnlyDictionary<int, string> usernames, Func<int, bool> online)
    {
        var plan = new DownloadPlan([], [], [], []);
        var mine = data.Libraries.GetValueOrDefault(userId);
        // What is left to get, and for each the owners with the version each of them has.
        var left = new List<(PlanItem Item, Dictionary<int, string> Owners)>();
        foreach (var (kind, id, version) in input.Items())
        {
            var entries = data.All(kind, id, ownerId).Where(e => version is null || e.Version == version).ToList();
            if (entries.Count == 0)
            {
                plan.Missing.Add(new(kind, id, version ?? "", data.Find(kind, id)?.Name ?? id, 0));
                continue;
            }
            var entry = entries[0];
            var item = new PlanItem(kind, entry.Id, entry.Version, entry.Name, entry.SizeBytes);
            if (entry.Original) plan.Original.Add(item);
            else if (mine?.Version(kind, id) is { } own && (version is null || own == version)) plan.Have.Add(item);
            else left.Add((item, entries.SelectMany(e => e.Owners.Select(u => (u, e.Version)))
                .ToDictionary(o => o.u, o => o.Version)));
        }

        while (left.Count > 0)
        {
            var user = left.SelectMany(l => l.Owners.Keys).Distinct()
                .OrderByDescending(online).ThenByDescending(u => left.Count(l => l.Owners.ContainsKey(u)))
                .ThenBy(u => u).First();
            var items = left.Where(l => l.Owners.ContainsKey(user))
                .Select(l => l.Item with { Version = l.Owners[user] }).ToList();
            left.RemoveAll(l => l.Owners.ContainsKey(user));
            plan.Parts.Add(new(user, usernames.GetValueOrDefault(user, ""), online(user), items,
                items.Sum(i => i.SizeBytes)));
        }
        return plan;
    }
}

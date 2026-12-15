using Microsoft.EntityFrameworkCore;
using WhoFights.Api.Models.Api;
using WhoFights.Data;
using WhoFights.Data.Models.Domain;

namespace WhoFights.Api.Services;

// Each fighter's standing for badges on event cards, queried directly by indexed FighterId.
public class RankingBadges(ApplicationDbContext db)
{
    private static readonly string[] Lists = ["ufc", "boxrec"];

    public async Task<Dictionary<long, RankingBadgeDto>> ForFightersAsync(HashSet<long> fighterIds, CancellationToken ct)
    {
        if (fighterIds.Count == 0) return [];

        var entries = await db.RankingEntries
            .AsNoTracking()
            .Where(e => e.FighterId != null
                && fighterIds.Contains(e.FighterId.Value)
                && Lists.Contains(e.RankingList.List)
                && e.Position != RankingPosition.TopRated)
            .OrderBy(e => e.Id)
            .Select(e => new EntryRow(e.FighterId!.Value, e.RankingList.List, e.RankingList.Division, e.Position, e.Rank, e.Belt))
            .ToListAsync(ct);

        if (entries.Count == 0) return [];

        var bestByFighter = new Dictionary<long, EntryRow>();
        foreach (var e in entries)
        {
            if (!bestByFighter.TryGetValue(e.FighterId, out var cur) || IsBetter(e, cur))
                bestByFighter[e.FighterId] = e;
        }

        Dictionary<long, List<string>>? beltsByFighter = null;
        foreach (var e in entries)
        {
            if (e.Position != RankingPosition.Champion || string.IsNullOrEmpty(e.Belt)) continue;
            var best = bestByFighter[e.FighterId];
            if (best.Position == RankingPosition.Champion && e.List == best.List && e.Division == best.Division)
            {
                beltsByFighter ??= [];
                (beltsByFighter.TryGetValue(e.FighterId, out var list) ? list : beltsByFighter[e.FighterId] = []).Add(e.Belt);
            }
        }

        return bestByFighter.ToDictionary(
            kv => kv.Key,
            kv => new RankingBadgeDto(
                kv.Value.List,
                kv.Value.Division,
                kv.Value.Position == RankingPosition.Ranked ? kv.Value.Rank : null,
                kv.Value.Position == RankingPosition.Champion && beltsByFighter?.TryGetValue(kv.Key, out var b) == true ? b : []));
    }

    private static bool IsBetter(EntryRow a, EntryRow b)
    {
        int cmp = (a.List == "ufc" ? 0 : 1).CompareTo(b.List == "ufc" ? 0 : 1);
        if (cmp != 0) return cmp < 0;
        cmp = (a.Position == RankingPosition.Champion ? 0 : 1).CompareTo(b.Position == RankingPosition.Champion ? 0 : 1);
        return cmp != 0 ? cmp < 0 : Nullable.Compare(a.Rank, b.Rank) < 0;
    }

    private readonly record struct EntryRow(long FighterId, string List, string Division, RankingPosition Position, int? Rank, string? Belt);
}

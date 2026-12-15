using Microsoft.EntityFrameworkCore;
using WhoFights.Data;
using WhoFights.Data.Models.Domain;
using WhoFights.Sync.Firestore;

namespace WhoFights.Sync.Services;

public record RankingSyncResult(int Saved, int Rejected, int Removed, int Entries, int Linked);

// Mirrors the scraper's rankings into Postgres. Each list it publishes
// replaces ours wholesale; a list that fails the sanity checks keeps its
// previous version; and each name is linked to one of our fighters when the
// match is unambiguous (see FighterNameMatcher).
public class RankingSyncService(ApplicationDbContext db, ILogger<RankingSyncService> logger)
{
    private static readonly TimeSpan RetireAfter = TimeSpan.FromDays(14);

    public async Task<RankingSyncResult> SyncAsync(IReadOnlyList<RankingListDto> lists, CancellationToken ct = default)
    {
        if (lists.Count == 0)
        {
            logger.LogWarning("Ranking sync: Firestore returned no rankings, keeping the existing ones");
            return new RankingSyncResult(0, 0, 0, 0, 0);
        }

        // Only project the columns FighterNameMatcher needs.
        var fighters = await db.Fighters
            .AsNoTracking()
            .Select(f => new Fighter { Id = f.Id, Name = f.Name, TapologyLink = f.TapologyLink })
            .ToListAsync(ct);
        var matcher = new FighterNameMatcher(fighters);

        var existing = await db.RankingLists.ToDictionaryAsync(l => l.Id, ct);
        var now = DateTimeOffset.UtcNow;
        var replacedListIds = new List<string>();
        int saved = 0, rejected = 0, entries = 0, linked = 0;

        foreach (var dto in lists)
        {
            if (Problem(dto) is { } problem)
            {
                logger.LogWarning("Ranking sync: keeping the previous {List}, the new one is invalid: {Problem}", dto.Id, problem);
                rejected++;
                continue;
            }

            if (!existing.TryGetValue(dto.Id, out var list))
            {
                list = new RankingList { Id = dto.Id, Sport = dto.Sport, List = dto.List, Division = dto.Division, SourcePage = dto.SourcePage };
                db.RankingLists.Add(list);
            }
            else
            {
                replacedListIds.Add(list.Id);
            }

            list.Sport = dto.Sport;
            list.List = dto.List;
            list.Division = dto.Division;
            list.AsOf = DateOnly.TryParseExact(dto.AsOf, "yyyy-MM-dd", out var asOf) ? asOf : null;
            list.SourcePage = dto.SourcePage;
            list.SourceRevision = dto.SourceRevision;
            list.SyncedAt = now;

            void AddEntry(RankingPosition position, RankedFighterDto fighter)
            {
                var match = matcher.Match(fighter.Name);
                list.Entries.Add(new RankingEntry
                {
                    RankingListId = list.Id,
                    Position = position,
                    Rank = position == RankingPosition.Ranked ? fighter.Rank : null,
                    Belt = position == RankingPosition.Champion ? fighter.Belt : null,
                    Name = fighter.Name,
                    WikiLink = fighter.WikiLink,
                    Record = FightRecords.Normalize(fighter.Record),
                    FighterId = match?.Id,
                });
                entries++;
                if (match is not null) linked++;
            }

            foreach (var c in dto.Champions) AddEntry(RankingPosition.Champion, c);
            foreach (var r in dto.Ranked) AddEntry(RankingPosition.Ranked, r);
            if (dto.TopRated is { } top) AddEntry(RankingPosition.TopRated, top);

            saved++;
        }

        var retired = existing.Values.Where(l => now - l.SyncedAt > RetireAfter).ToList();
        db.RankingLists.RemoveRange(retired);

        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (replacedListIds.Count > 0)
            {
                await db.RankingEntries.Where(e => replacedListIds.Contains(e.RankingListId)).ExecuteDeleteAsync(ct);
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        });

        return new RankingSyncResult(saved, rejected, retired.Count, entries, linked);
    }

    // Ties are legitimate (3, 3, 5) - the UFC's own rankings have them.
    private static string? Problem(RankingListDto dto)
    {
        if (dto.Ranked.Count == 0 && dto.Champions.Count == 0) return "no fighters";

        var seen = new HashSet<string>(dto.Ranked.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < dto.Ranked.Count; i++)
        {
            var fighter = dto.Ranked[i];
            var rank = fighter.Rank;
            var previous = i == 0 ? null : dto.Ranked[i - 1].Rank;
            if (rank != i + 1 && (previous is null || rank != previous))
                return $"rank {rank?.ToString() ?? "missing"} at position {i + 1}";

            if (!seen.Add(fighter.Name))
                return $"{fighter.Name} is ranked twice";
        }

        return null;
    }
}

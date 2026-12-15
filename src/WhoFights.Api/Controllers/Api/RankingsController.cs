using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using WhoFights.Api.Models.Api;
using WhoFights.Data;
using WhoFights.Data.Models.Domain;

namespace WhoFights.Api.Controllers.Api;

[ApiController]
[Route("api/rankings")]
public class RankingsController(ApplicationDbContext db) : ControllerBase
{
    /// <summary>Current rankings per division, mirrored daily from Wikipedia (CC BY-SA).</summary>
    [HttpGet]
    [OutputCache(PolicyName = "PublicRead")]
    [ResponseCache(Duration = 60, Location = ResponseCacheLocation.Any)]
    public async Task<ActionResult<IReadOnlyList<RankingDto>>> GetRankings(
        [FromQuery] string? sport,
        [FromQuery] string? list,
        CancellationToken ct)
    {
        var query = db.RankingLists.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(sport)) query = query.Where(l => l.Sport == sport);
        if (!string.IsNullOrWhiteSpace(list)) query = query.Where(l => l.List == list);

        var rows = await query
            .OrderBy(l => l.Sport).ThenBy(l => l.List).ThenBy(l => l.Division)
            .Select(l => new
            {
                l.Id, l.Sport, l.List, l.Division, l.AsOf, l.SyncedAt, l.SourcePage,
                Entries = l.Entries.OrderBy(e => e.Id)
                    .Select(e => new EntryRow(e.Id, e.Position, e.Name, e.Rank, e.Belt, e.Record, e.WikiLink, e.Fighter != null ? e.Fighter.Record : null, e.Fighter != null ? e.Fighter.TapologyLink : null))
                    .ToList(),
            })
            .ToListAsync(ct);

        var result = new List<RankingDto>(rows.Count);
        foreach (var row in rows)
        {
            var champions = new List<RankingEntryDto>();
            var ranked = new List<(int? Rank, int Id, RankingEntryDto Dto)>();
            RankingEntryDto? topRated = null;

            foreach (var e in row.Entries)
            {
                var dto = new RankingEntryDto(e.Name, e.Rank, e.Belt, FightRecords.Preferred(e.FighterRecord, e.EntryRecord), e.WikiLink, e.FighterLink);
                if (e.Position == RankingPosition.Champion) champions.Add(dto);
                else if (e.Position == RankingPosition.Ranked) ranked.Add((e.Rank, e.Id, dto));
                else if (e.Position == RankingPosition.TopRated && topRated is null) topRated = dto;
            }

            ranked.Sort((a, b) => Nullable.Compare(a.Rank, b.Rank) is int c && c != 0 ? c : a.Id.CompareTo(b.Id));
            result.Add(new RankingDto(
                row.Id, row.Sport, row.List, row.Division, row.AsOf, row.SyncedAt,
                string.IsNullOrEmpty(row.SourcePage) ? null : $"https://en.wikipedia.org/wiki/{Uri.EscapeDataString(row.SourcePage)}",
                champions, ranked.Select(x => x.Dto).ToList(), topRated));
        }

        return Ok(result);
    }

    private sealed record EntryRow(int Id, RankingPosition Position, string Name, int? Rank, string? Belt, string? EntryRecord, string? WikiLink, string? FighterRecord, string? FighterLink);
}

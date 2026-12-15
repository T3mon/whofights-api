using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using WhoFights.Api.Models.Api;
using WhoFights.Api.Services;
using WhoFights.Data;

namespace WhoFights.Api.Controllers.Api;

[ApiController]
[Route("api/events")]
public class EventsController(ApplicationDbContext db, RankingBadges rankingBadges) : ControllerBase
{
    /// <summary>
    /// Lists upcoming events for the calendar view, soonest first. Each row carries only the headline bout - call
    /// GET /api/events/{slug} for the full card.
    /// </summary>
    [HttpGet]
    [OutputCache(PolicyName = "PublicRead")]
    [ResponseCache(Duration = 60, Location = ResponseCacheLocation.Any)]
    public async Task<ActionResult<IReadOnlyList<EventListItemDto>>> GetEvents(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] string? promotions,
        [FromQuery] int take = 200,
        CancellationToken ct = default)
    {
        var rangeStart = from ?? DateTimeOffset.UtcNow;
        var rangeEnd = to ?? rangeStart.AddYears(1);

        var query = db.Events.AsNoTracking().Where(e => e.StartsAt >= rangeStart && e.StartsAt <= rangeEnd);
        if (!string.IsNullOrWhiteSpace(promotions))
        {
            var codes = promotions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(c => c.ToUpperInvariant()).ToArray();
            query = query.Where(e => codes.Contains(e.Promotion.Code));
        }

        var rows = await query
            .OrderBy(e => e.StartsAt)
            .Take(Math.Clamp(take, 1, 500))
            .Select(e => new
            {
                e.Id, e.TapologySlug, e.Title,
                Promotion = new PromotionDto(e.Promotion.Id, e.Promotion.Code, e.Promotion.Name),
                e.StartsAt, e.Venue, e.Location, e.TapologyLink, e.SubSeries,
                MainEvent = e.Bouts.OrderBy(b => b.OrderIndex)
                    .Select(b => new BoutRow(b.FighterAId, b.FighterA.Name, b.FighterA.TapologyLink, b.FighterBId, b.FighterB.Name, b.FighterB.TapologyLink, b.WeightClass))
                    .FirstOrDefault(),
                BoutCount = e.Bouts.Count,
            })
            .ToListAsync(ct);

        var ids = new HashSet<long>(rows.Count * 2);
        foreach (var r in rows)
            if (r.MainEvent is { } m) { ids.Add(m.FighterAId); ids.Add(m.FighterBId); }

        var badges = await rankingBadges.ForFightersAsync(ids, ct);
        return Ok(rows.Select(r => new EventListItemDto(
            r.Id, r.TapologySlug, r.Title, r.Promotion, r.StartsAt, r.Venue, r.Location, r.TapologyLink, r.SubSeries,
            r.MainEvent?.ToDto(badges), r.BoutCount)).ToList());
    }

    /// <summary>Gets the full fight card for one event.</summary>
    [HttpGet("{slug}")]
    [OutputCache(PolicyName = "PublicRead")]
    [ResponseCache(Duration = 60, Location = ResponseCacheLocation.Any)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<EventDetailDto>> GetEvent(string slug, CancellationToken ct)
    {
        var row = await db.Events.AsNoTracking()
            .Where(e => e.TapologySlug == slug)
            .Select(e => new
            {
                e.Id, e.TapologySlug, e.Title,
                Promotion = new PromotionDto(e.Promotion.Id, e.Promotion.Code, e.Promotion.Name),
                e.StartsAt, e.Venue, e.Location, e.TapologyLink, e.SubSeries,
                Bouts = e.Bouts.OrderBy(b => b.OrderIndex)
                    .Select(b => new BoutRow(b.FighterAId, b.FighterA.Name, b.FighterA.TapologyLink, b.FighterBId, b.FighterB.Name, b.FighterB.TapologyLink, b.WeightClass))
                    .ToList(),
            })
            .FirstOrDefaultAsync(ct);

        if (row is null) return NotFound();

        var ids = new HashSet<long>(row.Bouts.Count * 2);
        foreach (var b in row.Bouts) { ids.Add(b.FighterAId); ids.Add(b.FighterBId); }

        var badges = await rankingBadges.ForFightersAsync(ids, ct);
        return Ok(new EventDetailDto(
            row.Id, row.TapologySlug, row.Title, row.Promotion, row.StartsAt, row.Venue, row.Location, row.TapologyLink, row.SubSeries,
            row.Bouts.Select(b => b.ToDto(badges)).ToList()));
    }

    private sealed record BoutRow(long FighterAId, string FighterA, string FighterALink, long FighterBId, string FighterB, string FighterBLink, string? WeightClass)
    {
        public BoutDto ToDto(Dictionary<long, RankingBadgeDto> badges) =>
            new(FighterA, FighterALink, FighterB, FighterBLink, WeightClass, badges.GetValueOrDefault(FighterAId), badges.GetValueOrDefault(FighterBId));
    }
}

using System.Globalization;
using Microsoft.EntityFrameworkCore;
using WhoFights.Data;
using WhoFights.Data.Models.Domain;
using WhoFights.Sync.Firestore;

namespace WhoFights.Sync.Services;

// Transforms the raw Firestore feed into the normalized Postgres schema.
// Upserts by stable keys (Tapology's own slug/fighter ids) so re-running
// the sync refreshes existing rows instead of duplicating them.
public class EventSyncService(ApplicationDbContext db, ILogger<EventSyncService> logger)
{
    private static readonly TimeZoneInfo EasternTimeZone = ResolveEasternTimeZone();

    public async Task<EventSyncResult> SyncAsync(IReadOnlyList<TapologyEventDto> events, CancellationToken ct = default)
    {
        int created = 0, updated = 0, skipped = 0;

        // Parse dates once up front and sort oldest card first, so a fighter on
        // several cards ends up with the record from their newest one.
        var parsedEvents = new List<(TapologyEventDto Dto, DateTimeOffset StartsAt)>(events.Count);
        var incomingSlugs = new HashSet<string>(events.Count, StringComparer.Ordinal);
        var incomingFighterIds = new HashSet<long>();

        foreach (var dto in events)
        {
            if (!TryParseTapologyDate(dto.Date, out var startsAt))
            {
                logger.LogWarning("Skipping event {Slug}: unparseable date '{Date}'", dto.Slug, dto.Date);
                skipped++;
                continue;
            }

            parsedEvents.Add((dto, startsAt));
            incomingSlugs.Add(dto.Slug);
            foreach (var fight in dto.Fights)
            {
                if (ParseFighterId(fight.FighterA.Link) is { } idA) incomingFighterIds.Add(idA);
                if (ParseFighterId(fight.FighterB.Link) is { } idB) incomingFighterIds.Add(idB);
            }
        }

        if (parsedEvents.Count == 0)
            return new EventSyncResult(0, 0, skipped);

        parsedEvents.Sort((a, b) => a.StartsAt.CompareTo(b.StartsAt));

        var slugList = incomingSlugs.ToList();
        var fighterIdList = incomingFighterIds.ToList();

        var promotions = await db.Promotions.ToDictionaryAsync(p => p.Code, ct);
        var fighters = fighterIdList.Count > 0
            ? await db.Fighters.Where(f => fighterIdList.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct)
            : [];
        var existingEvents = await db.Events
            .Where(e => slugList.Contains(e.TapologySlug))
            .ToDictionaryAsync(e => e.TapologySlug, ct);

        var updatedEventIds = new List<int>();

        foreach (var (dto, startsAt) in parsedEvents)
        {
            if (!promotions.TryGetValue(dto.Organization, out var promotion))
            {
                promotion = new Promotion { Code = dto.Organization, Name = dto.FullOrganization };
                db.Promotions.Add(promotion);
                promotions[dto.Organization] = promotion;
            }

            if (!existingEvents.TryGetValue(dto.Slug, out var eventEntity))
            {
                eventEntity = new Event { TapologySlug = dto.Slug, Title = dto.Title, TapologyLink = dto.Link };
                db.Events.Add(eventEntity);
                existingEvents[dto.Slug] = eventEntity;
                created++;
            }
            else
            {
                updatedEventIds.Add(eventEntity.Id);
                updated++;
            }

            eventEntity.Title = dto.Title;
            eventEntity.SubSeries = EventSeriesClassifier.ExtractSubSeries(dto.Organization, dto.Title);
            eventEntity.TapologyLink = dto.Link;
            eventEntity.Venue = dto.Venue;
            eventEntity.Location = dto.Location;
            eventEntity.StartsAt = startsAt;
            eventEntity.Promotion = promotion;

            var order = 0;
            foreach (var fight in dto.Fights)
            {
                var fighterA = GetOrCreateFighter(fighters, db, fight.FighterA);
                var fighterB = GetOrCreateFighter(fighters, db, fight.FighterB);
                if (fighterA is null || fighterB is null) continue;

                eventEntity.Bouts.Add(new Bout
                {
                    OrderIndex = order++,
                    FighterA = fighterA,
                    FighterB = fighterB,
                    WeightClass = fight.WeightClass,
                });
            }
        }

        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (updatedEventIds.Count > 0)
            {
                await db.Bouts.Where(b => updatedEventIds.Contains(b.EventId)).ExecuteDeleteAsync(ct);
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        });

        return new EventSyncResult(created, updated, skipped);
    }

    private static Fighter? GetOrCreateFighter(Dictionary<long, Fighter> cache, ApplicationDbContext db, TapologyFighterDto dto)
    {
        var id = ParseFighterId(dto.Link);
        if (id is null) return null;

        if (cache.TryGetValue(id.Value, out var fighter))
        {
            fighter.Name = dto.Name;
            // A card that lists no record shouldn't wipe the one we have.
            fighter.Record = dto.Record ?? fighter.Record;
            return fighter;
        }

        fighter = new Fighter { Id = id.Value, Name = dto.Name, Record = dto.Record, TapologyLink = dto.Link };
        cache[id.Value] = fighter;
        db.Fighters.Add(fighter);
        return fighter;
    }

    // ".../fighters/239144-arlind-berisha" -> 239144
    private static long? ParseFighterId(string link)
    {
        var span = link.AsSpan().TrimEnd('/');
        var slug = span[(span.LastIndexOf('/') + 1)..];
        var dash = slug.IndexOf('-');
        var idPart = dash >= 0 ? slug[..dash] : slug;
        return long.TryParse(idPart, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    // "Saturday 09.08.2026 at 07:00 PM ET" -> UTC DateTimeOffset.
    private static bool TryParseTapologyDate(string raw, out DateTimeOffset result)
    {
        var span = raw.AsSpan().Trim();
        if (span.EndsWith(" ET", StringComparison.OrdinalIgnoreCase))
            span = span[..^3].TrimEnd();

        var space = span.IndexOf(' ');
        if (space < 0)
        {
            result = default;
            return false;
        }

        var withoutWeekday = span[(space + 1)..];
        if (!DateTime.TryParseExact(withoutWeekday, "MM.dd.yyyy 'at' hh:mm tt", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            result = default;
            return false;
        }

        var offset = EasternTimeZone.GetUtcOffset(parsed);
        result = new DateTimeOffset(parsed, offset).ToUniversalTime();
        return true;
    }

    private static TimeZoneInfo ResolveEasternTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/New_York"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using WhoFights.Data;
using WhoFights.Sync.Firestore;

namespace WhoFights.Sync.Services;

// Fetches the scraper's events and rankings from Firestore in parallel, then
// writes both into every target database concurrently. One run keeps staging
// and production fed with identical data while minimizing billed cron runtime.
public class EventSyncRunner(FirestoreClient firestoreClient, IServiceProvider services, ILogger<EventSyncRunner> logger)
{
    /// <returns>True when everything synced into every target, false if anything failed.</returns>
    public async Task<bool> RunAsync(IReadOnlyList<SyncTarget> targets, CancellationToken ct = default)
    {
        var eventsTask = firestoreClient.FetchAllEventsAsync(ct);
        var rankingsTask = FetchRankingsSafeAsync(ct);
        await Task.WhenAll(eventsTask, rankingsTask);

        var events = eventsTask.Result;
        var (rankings, rankingsOk) = rankingsTask.Result;

        var targetResults = await Task.WhenAll(targets.Select(t => SyncTargetAsync(t, events, rankings, ct)));
        return rankingsOk && targetResults.All(ok => ok);
    }

    private async Task<(List<RankingListDto>? Rankings, bool Succeeded)> FetchRankingsSafeAsync(CancellationToken ct)
    {
        try
        {
            return (await firestoreClient.FetchAllRankingsAsync(ct), true);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Fetching rankings from Firestore failed; syncing events only");
            return (null, false);
        }
    }

    private async Task<bool> SyncTargetAsync(
        SyncTarget target,
        IReadOnlyList<TapologyEventDto> events,
        List<RankingListDto>? rankings,
        CancellationToken ct)
    {
        var succeeded = true;

        try
        {
            await using var db = CreateDbContext(target);
            var result = await ActivatorUtilities.CreateInstance<EventSyncService>(services, db).SyncAsync(events, ct);
            logger.LogInformation(
                "Event sync into {Target} ({Host}) complete: {Fetched} fetched, {Created} created, {Updated} updated, {Skipped} skipped",
                target.Name, target.Host, events.Count, result.Created, result.Updated, result.Skipped);
        }
        catch (Exception ex)
        {
            succeeded = false;
            logger.LogError(ex, "Event sync into {Target} ({Host}) failed", target.Name, target.Host);
            if (ex is RetryLimitExceededException) return false;
        }

        if (rankings is null) return succeeded;

        try
        {
            await using var db = CreateDbContext(target);
            var result = await ActivatorUtilities.CreateInstance<RankingSyncService>(services, db).SyncAsync(rankings, ct);
            logger.LogInformation(
                "Ranking sync into {Target} ({Host}) complete: {Saved} lists saved, {Rejected} kept from before (invalid), {Removed} retired, {Linked} of {Entries} names linked to our fighters",
                target.Name, target.Host, result.Saved, result.Rejected, result.Removed, result.Linked, result.Entries);
            if (result.Rejected > 0) succeeded = false;
        }
        catch (Exception ex)
        {
            succeeded = false;
            logger.LogError(ex, "Ranking sync into {Target} ({Host}) failed", target.Name, target.Host);
        }

        return succeeded;
    }

    private ApplicationDbContext CreateDbContext(SyncTarget target) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(target.ConnectionString, npgsql =>
                npgsql.EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: TimeSpan.FromSeconds(10), errorCodesToAdd: null))
            .UseLoggerFactory(services.GetRequiredService<ILoggerFactory>())
            .Options);
}

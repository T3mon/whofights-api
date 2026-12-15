using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WhoFights.Api.Models.Api;
using WhoFights.Data;
using WhoFights.Data.Models.Domain;
using WhoFights.Web;

namespace WhoFights.Api.Controllers.Api;

/// <summary>Everything scoped to the signed-in user. Requires a bearer token from WhoFights.Auth.</summary>
[ApiController]
[Route("api/me")]
[Authorize]
public class MeController(ApplicationDbContext db) : ControllerBase
{
    private const string SubSeriesSeparator = "::";

    /// <summary>The promotions (and sub-series) this user tracks.</summary>
    [HttpGet("follows")]
    public async Task<ActionResult<PromotionFollowsDto>> GetFollows(CancellationToken ct)
    {
        var userId = User.GetUserId();
        var keys = await db.UserFollows
            .AsNoTracking()
            .Where(f => f.UserId == userId && f.PromotionId != null)
            .Select(f => new { f.Promotion!.Code, f.SubSeries })
            .ToListAsync(ct);

        return Ok(new PromotionFollowsDto(keys.Select(k => ToKey(k.Code, k.SubSeries)).ToList()));
    }

    /// <summary>
    /// Replaces this user's tracked promotions with the given set. Keys for promotions that don't exist are
    /// dropped silently rather than failing the whole save. Fighter follows are untouched.
    /// </summary>
    [HttpPut("follows")]
    public async Task<ActionResult<PromotionFollowsDto>> PutFollows(PromotionFollowsDto request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var promotionIdsByCode = await db.Promotions
            .AsNoTracking()
            .Select(p => new { p.Code, p.Id })
            .ToDictionaryAsync(p => p.Code, p => p.Id, ct);

        var wanted = request.PromotionKeys
            .Select(ParseKey)
            .Where(k => promotionIdsByCode.ContainsKey(k.Code))
            .Distinct()
            .ToList();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.UserFollows
            .Where(f => f.UserId == userId && f.PromotionId != null)
            .ExecuteDeleteAsync(ct);

        if (wanted.Count > 0)
        {
            db.AddRange(wanted.Select(k => new UserFollow
            {
                UserId = userId,
                PromotionId = promotionIdsByCode[k.Code],
                SubSeries = k.SubSeries,
            }));
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);

        return Ok(new PromotionFollowsDto(wanted.Select(k => ToKey(k.Code, k.SubSeries)).ToList()));
    }

    private static string ToKey(string code, string? subSeries) =>
        subSeries is null ? code : code + SubSeriesSeparator + subSeries;

    private static (string Code, string? SubSeries) ParseKey(string key)
    {
        var at = key.IndexOf(SubSeriesSeparator, StringComparison.Ordinal);
        return at < 0 ? (key, null) : (key[..at], key[(at + SubSeriesSeparator.Length)..]);
    }
}

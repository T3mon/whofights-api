using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using WhoFights.Api.Models.Api;
using WhoFights.Data;

namespace WhoFights.Api.Controllers.Api;

[ApiController]
[Route("api/promotions")]
public class PromotionsController(ApplicationDbContext db) : ControllerBase
{
    /// <summary>
    /// Lists every promotion that currently has at least one synced event. Use the <c>code</c> field to filter
    /// <c>/api/events?promotions=...</c>.
    /// </summary>
    [HttpGet]
    [OutputCache(PolicyName = "PublicRead")]
    [ResponseCache(Duration = 60, Location = ResponseCacheLocation.Any)]
    public async Task<ActionResult<IReadOnlyList<PromotionDto>>> GetPromotions(CancellationToken ct)
    {
        var promotions = await db.Promotions
            .AsNoTracking()
            .OrderBy(p => p.Name)
            .Select(p => new PromotionDto(p.Id, p.Code, p.Name))
            .ToListAsync(ct);

        return Ok(promotions);
    }
}

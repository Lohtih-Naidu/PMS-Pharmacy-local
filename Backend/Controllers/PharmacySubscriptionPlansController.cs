using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using AuthDemo.Data;
using AuthDemo.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace AuthDemo.Controllers;

[ApiController]
[Route("api/pharmacy-subscriptions/plans")]
[Authorize(Roles = "PharmacySuperAdmin")]
public sealed class PharmacySubscriptionPlansController(AppDbContext db) : ControllerBase
{
    private static readonly Expression<Func<PharmacySubscriptionPlan, PharmacySubscriptionPlanResponse>>
        ProjectPlan = plan => new PharmacySubscriptionPlanResponse(
            plan.Id, plan.Code, plan.Name, plan.AmountPaise, "INR",
            plan.BillingIntervalMonths, plan.BranchLimit, plan.IsPublished,
            plan.PharmacistLimit, plan.Tagline, plan.Badge, plan.Popular, plan.FeaturesJson);

    [HttpGet]
    public async Task<ActionResult<List<PharmacySubscriptionPlanResponse>>> List(
        CancellationToken cancellationToken)
    {
        return await db.PharmacySubscriptionPlans.AsNoTracking()
            .OrderBy(plan => plan.Id)
            .Select(ProjectPlan)
            .ToListAsync(cancellationToken);
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<PharmacySubscriptionPlanResponse>> GetById(
        int id, CancellationToken cancellationToken)
    {
        var plan = await db.PharmacySubscriptionPlans.AsNoTracking()
            .Where(plan => plan.Id == id)
            .Select(ProjectPlan)
            .SingleOrDefaultAsync(cancellationToken);

        if (plan is null)
            return NotFound();

        return plan;
    }

    [HttpPost]
    public async Task<ActionResult<PharmacySubscriptionPlanResponse>> Create(
        CreatePharmacySubscriptionPlanRequest request, CancellationToken cancellationToken)
    {
        var plan = new PharmacySubscriptionPlan { Code = request.Code.ToLowerInvariant() };
        ApplyDetails(plan, request);
        db.PharmacySubscriptionPlans.Add(plan);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is
            MySqlException { Number: 1062 })
        {
            return Conflict(new { message = "A subscription plan with this code already exists." });
        }

        return CreatedAtAction(nameof(GetById), new { id = plan.Id }, new PharmacySubscriptionPlanResponse(
            plan.Id, plan.Code, plan.Name, plan.AmountPaise, "INR",
            plan.BillingIntervalMonths, plan.BranchLimit, plan.IsPublished,
            plan.PharmacistLimit, plan.Tagline, plan.Badge, plan.Popular, plan.FeaturesJson));
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(
        int id, UpdatePharmacySubscriptionPlanRequest request, CancellationToken cancellationToken)
    {
        var plan = await db.PharmacySubscriptionPlans.FindAsync(new object[] { id }, cancellationToken);
        if (plan is null)
            return NotFound();

        ApplyDetails(plan, request);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return NotFound();
        }

        return NoContent();
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
    {
        var deleted = await db.PharmacySubscriptionPlans
            .Where(plan => plan.Id == id)
            .ExecuteDeleteAsync(cancellationToken);

        if (deleted == 0)
            return NotFound();

        return NoContent();
    }

    private static void ApplyDetails(
        PharmacySubscriptionPlan plan, UpdatePharmacySubscriptionPlanRequest request)
    {
        plan.Name = request.Name.Trim();
        plan.AmountPaise = request.AmountPaise;
        plan.BillingIntervalMonths = request.BillingIntervalMonths;
        plan.BranchLimit = request.BranchLimit;
        plan.IsPublished = request.IsPublished;
        plan.PharmacistLimit = request.PharmacistLimit;
        if (request.Tagline != null) plan.Tagline = request.Tagline.Trim();
        if (request.Badge != null) plan.Badge = request.Badge.Trim();
        if (request.Popular.HasValue) plan.Popular = request.Popular.Value;
        if (request.Features != null)
            plan.FeaturesJson = System.Text.Json.JsonSerializer.Serialize(request.Features.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()));
    }
}

public sealed record PharmacySubscriptionPlanResponse(
    int Id, string Code, string Name, int? AmountPaise, string Currency,
    int BillingIntervalMonths, int? BranchLimit, bool IsPublished,
    int? PharmacistLimit, string? Tagline, string? Badge, bool Popular, string? FeaturesJson);

public class UpdatePharmacySubscriptionPlanRequest
{
    [Required, StringLength(100)]
    public string Name { get; init; } = string.Empty;

    [Range(1, int.MaxValue)]
    public int? AmountPaise { get; init; }

    [Range(1, int.MaxValue)]
    public int BillingIntervalMonths { get; init; }

    [Range(1, int.MaxValue)]
    public int? BranchLimit { get; init; }

    public bool IsPublished { get; init; }
    [Range(0, int.MaxValue)]
    public int? PharmacistLimit { get; init; }
    [StringLength(500)]
    public string? Tagline { get; init; }
    [StringLength(80)]
    public string? Badge { get; init; }
    public bool? Popular { get; init; }
    [MaxLength(50)]
    public string[]? Features { get; init; }
}

public sealed class CreatePharmacySubscriptionPlanRequest : UpdatePharmacySubscriptionPlanRequest
{
    [Required, StringLength(32), RegularExpression("^[A-Za-z0-9]+(-[A-Za-z0-9]+)*$")]
    public string Code { get; init; } = string.Empty;
}

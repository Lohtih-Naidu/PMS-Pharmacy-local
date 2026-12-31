using System.Text.Json;
using AuthDemo.Controllers;
using AuthDemo.Data;
using AuthDemo.DTOs;
using AuthDemo.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Backend.Tests;

public class PharmacyMasterUpdateTests
{
    private static readonly JsonSerializerOptions CamelJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static JsonElement ToJson(object? value) => JsonDocument.Parse(JsonSerializer.Serialize(value, CamelJson)).RootElement;

    private static AppDbContext CreateDb(string name)
    {
        var opts = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        return new AppDbContext(opts);
    }

    [Fact]
    public async Task UpdatePharmacy_UpdatesTenant_SyncsMainBranchAndSettings_AndReturns200()
    {
        await using var db = CreateDb(nameof(UpdatePharmacy_UpdatesTenant_SyncsMainBranchAndSettings_AndReturns200));
        db.Pharmacies.Add(new PharmacyTenant { Id = 2, Name = "Old Name", IsActive = true, IsDeleted = false });
        db.Branches.Add(new Branch { Id = 2, PharmacyId = 2, Name = "Main", IsMainBranch = true, IsActive = true });
        db.PharmacyBranchSettings.Add(new PharmacyBranchSetting { Id = 1, PharmacyId = 2, BranchId = 2, PharmacyName = "Old Name" });
        await db.SaveChangesAsync();

        var ctrl = new PharmacyMasterController(db);
        var res = Assert.IsType<OkObjectResult>(await ctrl.Update(2, new UpdatePharmacyDto(
            "PIRNAV PHARMACY", "6302427033", "example@gmail.com",
            "Main Road", "Gudipallipadu", "Andhra Pradesh", "Nellore", "India", "524314", true)));

        var json = ToJson(res.Value);
        Assert.True(json.GetProperty("success").GetBoolean());
        Assert.Equal("PIRNAV PHARMACY", json.GetProperty("pharmacy").GetProperty("name").GetString());

        var tenant = await db.Pharmacies.FindAsync(2);
        Assert.Equal("PIRNAV PHARMACY", tenant!.Name);
        Assert.Equal("6302427033", tenant.Phone);

        var branch = await db.Branches.FindAsync(2);
        Assert.Equal("6302427033", branch!.Phone);
        Assert.Equal("Gudipallipadu", branch.City);

        var setting = await db.PharmacyBranchSettings.FindAsync(1);
        Assert.Equal("PIRNAV PHARMACY", setting!.PharmacyName);
    }

    [Fact]
    public async Task UpdatePharmacy_DuplicateName_MissingName_And_NotFound_AreRejected()
    {
        await using var db = CreateDb(nameof(UpdatePharmacy_DuplicateName_MissingName_And_NotFound_AreRejected));
        db.Pharmacies.AddRange(
            new PharmacyTenant { Id = 1, Name = "Alpha Pharmacy", IsActive = true, IsDeleted = false },
            new PharmacyTenant { Id = 2, Name = "Beta Pharmacy", IsActive = true, IsDeleted = false });
        await db.SaveChangesAsync();

        var ctrl = new PharmacyMasterController(db);

        // Duplicate name -> 409 Conflict
        Assert.IsType<ConflictObjectResult>(await ctrl.Update(2, new UpdatePharmacyDto(
            "Alpha Pharmacy", null, null, null, null, null, null, null, null, true)));

        // Missing/short name -> 400 BadRequest
        Assert.IsType<BadRequestObjectResult>(await ctrl.Update(2, new UpdatePharmacyDto(
            " ", null, null, null, null, null, null, null, null, true)));

        // Nonexistent ID -> 404 NotFound
        Assert.IsType<NotFoundObjectResult>(await ctrl.Update(999, new UpdatePharmacyDto(
            "Gamma Pharmacy", null, null, null, null, null, null, null, null, true)));
    }
}

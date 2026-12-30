using System.Security.Claims;
using System.Text.Json;
using AuthDemo.Controllers;
using AuthDemo.Data;
using AuthDemo.DTOs;
using AuthDemo.Helpers;
using AuthDemo.Models;
using AuthDemo.Services;
using AuthDemo.Services.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Backend.Tests;

public class PharmacistPermanentDeleteTests
{
    private sealed class NoopEmailService : IEmailService
    {
        public Task SendPharmacySubscriptionPaymentLinkAsync(string recipientEmail, string recipientName, string paymentUrl) => Task.CompletedTask;
        public Task SendPharmacySubscriptionInvitationAsync(string recipientEmail, string recipientName, string inviteUrl) => Task.CompletedTask;
        public Task SendPasswordResetOtpAsync(string recipientEmail, string recipientName, string otp) => Task.CompletedTask;
        public Task SendPharmacyAdminWelcomeEmailAsync(string recipientEmail, string recipientName, string temporaryPassword, string loginUrl) => Task.CompletedTask;
        public Task SendPharmacistWelcomeEmailAsync(string recipientEmail, string recipientName, string temporaryPassword, string loginUrl) => Task.CompletedTask;
        public Task SendDemoVideoEmailAsync(string recipientEmail, string recipientName, string pharmacyName, string videoUrl) => Task.CompletedTask;
        public Task SendHtmlEmailAsync(string recipientEmail, string recipientName, string subject, string htmlBody) => Task.CompletedTask;
    }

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

    private static PharmacistAdminController CreateController(AppDbContext db, int adminUserId = 10, int pharmacyId = 1, int branchId = 101)
    {
        var config = new ConfigurationBuilder().Build();
        var checker = new PharmacyPermissionChecker(db);
        var entitlements = new SubscriptionEntitlementService(db);
        var ctrl = new PharmacistAdminController(db, new NoopEmailService(), config, checker, entitlements);
        ctrl.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, adminUserId.ToString()),
                    new Claim(ClaimTypes.Name, $"Admin-{adminUserId}"),
                    new Claim(ClaimTypes.Role, "PharmacyAdmin"),
                    new Claim("PharmacyId", pharmacyId.ToString()),
                    new Claim("BranchId", branchId.ToString()),
                    new Claim("IsPharmacyAssigned", "true")
                }, "TestAuth"))
            }
        };
        return ctrl;
    }

    private static async Task SeedAsync(AppDbContext db)
    {
        db.Pharmacies.AddRange(
            new PharmacyTenant { Id = 1, Name = "Alpha Pharmacy", IsActive = true },
            new PharmacyTenant { Id = 2, Name = "Beta Pharmacy", IsActive = true });

        db.Branches.AddRange(
            new Branch { Id = 101, PharmacyId = 1, Name = "Alpha Main", IsMainBranch = true, IsActive = true },
            new Branch { Id = 201, PharmacyId = 2, Name = "Beta Main", IsMainBranch = true, IsActive = true });

        db.PharmacyBranchIdentities.AddRange(
            new PharmacyBranchIdentity { PharmacyId = 1, BranchId = 1, ExistingBranchId = 101 },
            new PharmacyBranchIdentity { PharmacyId = 2, BranchId = 1, ExistingBranchId = 201 });

        db.Users.AddRange(
            new User { Id = 10, Name = "Admin Alpha", Email = "admin@alpha.test", Role = "PharmacyAdmin", AccountStatus = "Active", IsActive = true, PharmacyId = 1, BranchId = 101 },
            new User { Id = 20, Name = "Admin Beta", Email = "admin@beta.test", Role = "PharmacyAdmin", AccountStatus = "Active", IsActive = true, PharmacyId = 2, BranchId = 201 },
            new User { Id = 101, Name = "Active Pharm", Email = "active@alpha.test", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Secret@123"), Role = "Pharmacist", AccountStatus = "Active", IsActive = true, PharmacyId = 1, BranchId = 101 },
            new User { Id = 102, Name = "Inactive Pharm", Email = "inactive@alpha.test", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Secret@123"), Role = "Pharmacist", AccountStatus = "Inactive", IsActive = false, PharmacyId = 1, BranchId = 101 });

        db.PharmacyPharmacistIdentities.AddRange(
            new PharmacyPharmacistIdentity { PharmacyId = 1, PharmacistId = 1, ExistingUserId = 101 },
            new PharmacyPharmacistIdentity { PharmacyId = 1, PharmacistId = 2, ExistingUserId = 102 });

        db.UserPermissions.AddRange(
            new UserPermission { UserId = 10, Module = "Users", CanView = true, CanCreate = true, CanEdit = true, CanDelete = true },
            new UserPermission { UserId = 20, Module = "Users", CanView = true, CanCreate = true, CanEdit = true, CanDelete = true },
            new UserPermission { UserId = 101, Module = "Dispensing", CanView = true },
            new UserPermission { UserId = 102, Module = "Dispensing", CanView = true });

        db.PharmacistNotificationPreferences.Add(new PharmacistNotificationPreference { UserId = 101, LowStock = true });
        db.PharmacyNotifications.Add(new PharmacyNotification { Id = 1, PharmacyId = 1, BranchId = 101, UserId = 101, RecipientType = "User", Title = "Test", Message = "Msg" });

        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Delete_PermanentlyRemovesActiveAndInactivePharmacists_AndRelatedRecords()
    {
        await using var db = CreateDb(nameof(Delete_PermanentlyRemovesActiveAndInactivePharmacists_AndRelatedRecords));
        await SeedAsync(db);

        var alphaCtrl = CreateController(db, adminUserId: 10, pharmacyId: 1, branchId: 101);
        var betaCtrl = CreateController(db, adminUserId: 20, pharmacyId: 2, branchId: 201);

        // Cross-pharmacy admin cannot delete Alpha's pharmacist (publicId = 1)
        Assert.IsType<NotFoundObjectResult>(await betaCtrl.Delete(1));
        Assert.NotNull(await db.Users.FindAsync(101));

        // Invalid ID -> 400 BadRequest
        Assert.IsType<BadRequestObjectResult>(await alphaCtrl.Delete(0));

        // Delete active pharmacist (publicId = 1, internal = 101)
        var delActive = ToJson(Assert.IsType<OkObjectResult>(await alphaCtrl.Delete(1)).Value);
        Assert.True(delActive.GetProperty("success").GetBoolean());
        Assert.True(delActive.GetProperty("deleted").GetBoolean());
        Assert.Equal("Pharmacist deleted successfully.", delActive.GetProperty("message").GetString());

        // User, identity, permissions, prefs, notifications are permanently gone
        Assert.Null(await db.Users.FindAsync(101));
        Assert.False(await db.Users.AnyAsync(u => u.Email == "active@alpha.test"));
        Assert.False(await db.PharmacyPharmacistIdentities.AnyAsync(i => i.ExistingUserId == 101));
        Assert.False(await db.UserPermissions.AnyAsync(p => p.UserId == 101));
        Assert.False(await db.PharmacistNotificationPreferences.AnyAsync(p => p.UserId == 101));
        Assert.False(await db.PharmacyNotifications.AnyAsync(n => n.UserId == 101));

        // Already-deleted pharmacist returns 404 NotFound
        Assert.IsType<NotFoundObjectResult>(await alphaCtrl.Delete(1));

        // Delete inactive pharmacist (publicId = 2, internal = 102) -> also permanently deleted
        var delInactive = ToJson(Assert.IsType<OkObjectResult>(await alphaCtrl.Delete(2)).Value);
        Assert.True(delInactive.GetProperty("deleted").GetBoolean());
        Assert.Null(await db.Users.FindAsync(102));

        // List endpoint returns 0 pharmacists after deletion
        var listAll = ToJson(Assert.IsType<OkObjectResult>(await alphaCtrl.List()).Value);
        Assert.Equal(0, listAll.GetProperty("pharmacists").GetArrayLength());

        // Anonymized audit logs retained
        Assert.Equal(2, await db.AuditLogs.CountAsync(a => a.Action == "Delete Pharmacist"));
        Assert.DoesNotContain(db.AuditLogs, a => (a.SystemAction ?? "").Contains("active@alpha.test"));
    }

    [Fact]
    public async Task Delete_WithoutDeletePermission_Returns403Forbidden()
    {
        await using var db = CreateDb(nameof(Delete_WithoutDeletePermission_Returns403Forbidden));
        await SeedAsync(db);

        var perm = await db.UserPermissions.FirstAsync(p => p.UserId == 10 && p.Module == "Users");
        perm.CanDelete = false;
        await db.SaveChangesAsync();

        var ctrl = CreateController(db);
        var res = Assert.IsType<ObjectResult>(await ctrl.Delete(1));
        Assert.Equal(403, res.StatusCode);
        Assert.NotNull(await db.Users.FindAsync(101));
    }
}

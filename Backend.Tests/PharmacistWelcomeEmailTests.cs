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

public class PharmacistWelcomeEmailTests
{
    private sealed class FakeWelcomeEmailService : IEmailService
    {
        public int FailuresRemaining { get; set; }
        public Exception? ExceptionToThrow { get; set; }
        public List<(string Email, string Name, string Password, string LoginUrl, string? Pharmacy, string? Branch)> Sent { get; } = [];

        public Task SendPharmacySubscriptionPaymentLinkAsync(string recipientEmail, string recipientName, string paymentUrl) => Task.CompletedTask;
        public Task SendPharmacySubscriptionInvitationAsync(string recipientEmail, string recipientName, string inviteUrl) => Task.CompletedTask;
        public Task SendPasswordResetOtpAsync(string recipientEmail, string recipientName, string otp) => Task.CompletedTask;
        public Task SendPharmacyAdminWelcomeEmailAsync(string recipientEmail, string recipientName, string temporaryPassword, string loginUrl) => Task.CompletedTask;
        public Task SendDemoVideoEmailAsync(string recipientEmail, string recipientName, string pharmacyName, string videoUrl) => Task.CompletedTask;
        public Task SendHtmlEmailAsync(string recipientEmail, string recipientName, string subject, string htmlBody) => Task.CompletedTask;

        public Task SendPharmacistWelcomeEmailAsync(string recipientEmail, string recipientName, string temporaryPassword, string loginUrl)
            => SendPharmacistWelcomeEmailWithContextAsync(recipientEmail, recipientName, temporaryPassword, loginUrl, null, null);

        public Task<string?> SendPharmacistWelcomeEmailWithContextAsync(
            string recipientEmail, string recipientName, string temporaryPassword, string loginUrl,
            string? pharmacyName, string? branchName)
        {
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                throw ExceptionToThrow ?? new TimeoutException("SMTP connection timed out.");
            }
            Sent.Add((recipientEmail, recipientName, temporaryPassword, loginUrl, pharmacyName, branchName));
            return Task.FromResult<string?>($"<msg-{Sent.Count}@test.local>");
        }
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

    private static PharmacistAdminController CreateController(AppDbContext db, FakeWelcomeEmailService email)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PharmacyFrontend:LoginUrl"] = "http://localhost:5000/login"
            })
            .Build();
        var checker = new PharmacyPermissionChecker(db);
        var entitlements = new SubscriptionEntitlementService(db);
        var ctrl = new PharmacistAdminController(db, email, config, checker, entitlements);
        ctrl.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, "10"),
                    new Claim(ClaimTypes.Role, "PharmacyAdmin"),
                    new Claim("PharmacyId", "1"),
                    new Claim("BranchId", "101"),
                    new Claim("IsPharmacyAssigned", "true")
                }, "TestAuth"))
            }
        };
        return ctrl;
    }

    private static async Task SeedAsync(AppDbContext db)
    {
        db.Pharmacies.Add(new PharmacyTenant { Id = 1, Name = "Alpha Pharmacy", IsActive = true });
        db.Branches.Add(new Branch { Id = 101, PharmacyId = 1, Name = "Alpha Main Branch", IsMainBranch = true, IsActive = true });
        db.PharmacyBranchIdentities.Add(new PharmacyBranchIdentity { PharmacyId = 1, BranchId = 1, ExistingBranchId = 101 });
        db.Users.Add(new User
        {
            Id = 10, Name = "Admin", Email = "admin@alpha.test",
            Role = "PharmacyAdmin", AccountStatus = "Active", IsActive = true,
            PharmacyId = 1, BranchId = 101
        });
        db.UserPermissions.Add(new UserPermission { UserId = 10, Module = "Users", CanView = true, CanCreate = true, CanEdit = true });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task CreatePharmacist_SendsWelcomeEmailWithContext_LogsDelivery_AndResendInvalidatesOldPassword()
    {
        await using var db = CreateDb(nameof(CreatePharmacist_SendsWelcomeEmailWithContext_LogsDelivery_AndResendInvalidatesOldPassword));
        await SeedAsync(db);

        var emailSvc = new FakeWelcomeEmailService();
        var ctrl = CreateController(db, emailSvc);

        // 1. Create pharmacist -> Created=true, EmailSent=true, pharmacy+branch included, password not exposed
        var createRes = Assert.IsType<CreatedAtActionResult>(await ctrl.Create(
            new CreatePharmacistDto("Kiran", "kiran@alpha.test", "9999999999", 1, null)));
        var createJson = ToJson(createRes.Value);
        Assert.True(createJson.GetProperty("created").GetBoolean());
        Assert.True(createJson.GetProperty("emailSent").GetBoolean());
        Assert.Equal(JsonValueKind.Null, createJson.GetProperty("deliveryErrorCode").ValueKind);
        Assert.DoesNotContain("Pharm@", createJson.ToString());

        Assert.Single(emailSvc.Sent);
        var firstEmail = emailSvc.Sent[0];
        Assert.Equal("Alpha Pharmacy", firstEmail.Pharmacy);
        Assert.Equal("Alpha Main Branch", firstEmail.Branch);

        var savedUser = await db.Users.FirstAsync(u => u.Email == "kiran@alpha.test");
        Assert.True(savedUser.MustChangePassword);
        Assert.True(BCrypt.Net.BCrypt.Verify(firstEmail.Password, savedUser.PasswordHash));

        var firstLog = await db.WelcomeEmailLogs.FirstAsync(x => x.PharmacistId == savedUser.Id);
        Assert.Equal("Sent", firstLog.Status);
        Assert.Equal("<msg-1@test.local>", firstLog.ProviderMessageId);

        // 2. Duplicate email rejected with 409 Conflict
        Assert.IsType<ConflictObjectResult>(await ctrl.Create(
            new CreatePharmacistDto("Kiran Dup", "kiran@alpha.test", "9999999999", 1, null)));

        // 3. Immediate resend within 60s -> 429 TooManyRequests
        var publicId = createJson.GetProperty("pharmacist").GetProperty("pharmacistId").GetInt32();
        var rateLimited = Assert.IsType<ObjectResult>(await ctrl.ResendWelcomeEmail(publicId));
        Assert.Equal(429, rateLimited.StatusCode);

        // 4. Backdate log past 60s -> resend generates new password, invalidates old password
        firstLog.CreatedAt = DateTime.UtcNow.AddMinutes(-5);
        await db.SaveChangesAsync();

        var resendRes = Assert.IsType<OkObjectResult>(await ctrl.ResendWelcomeEmail(publicId));
        var resendJson = ToJson(resendRes.Value);
        Assert.True(resendJson.GetProperty("emailSent").GetBoolean());
        Assert.Equal(2, emailSvc.Sent.Count);

        var secondPassword = emailSvc.Sent[1].Password;
        Assert.NotEqual(firstEmail.Password, secondPassword);

        await db.Entry(savedUser).ReloadAsync();
        Assert.False(BCrypt.Net.BCrypt.Verify(firstEmail.Password, savedUser.PasswordHash));
        Assert.True(BCrypt.Net.BCrypt.Verify(secondPassword, savedUser.PasswordHash));
    }

    [Fact]
    public async Task CreatePharmacist_WhenSmtpFails_ReturnsCreatedTrueEmailSentFalse_AndLogsRetries()
    {
        await using var db = CreateDb(nameof(CreatePharmacist_WhenSmtpFails_ReturnsCreatedTrueEmailSentFalse_AndLogsRetries));
        await SeedAsync(db);

        var emailSvc = new FakeWelcomeEmailService { FailuresRemaining = 5, ExceptionToThrow = new TimeoutException("SMTP timed out.") };
        var ctrl = CreateController(db, emailSvc);

        var createRes = Assert.IsType<CreatedAtActionResult>(await ctrl.Create(
            new CreatePharmacistDto("Sita", "sita@alpha.test", "8888888888", 1, null)));
        var createJson = ToJson(createRes.Value);
        Assert.True(createJson.GetProperty("created").GetBoolean());
        Assert.False(createJson.GetProperty("emailSent").GetBoolean());
        Assert.Equal("SMTP_TIMEOUT", createJson.GetProperty("deliveryErrorCode").GetString());

        var log = await db.WelcomeEmailLogs.FirstAsync(x => x.RecipientEmail == "sita@alpha.test");
        Assert.Equal("Failed", log.Status);
        Assert.Equal(2, log.RetryCount); // 3 attempts total -> 2 retries
        Assert.Contains("SMTP timed out", log.ErrorMessage);
    }
}

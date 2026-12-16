using AuthDemo.Data;
using AuthDemo.Helpers;
using AuthDemo.DTOs;
using AuthDemo.Services.Interfaces;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace AuthDemo.Controllers;

[ApiController]
[Route("api/pharmacy-auth")]
public class PharmacyAuthController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IEmailService _emailService;

    public PharmacyAuthController(
        AppDbContext db,
        IEmailService emailService)
    {
        _db = db;
        _emailService = emailService;
    }

    // =====================================================
    // GET CURRENT USER ID
    // =====================================================

    private bool TryGetCurrentUserId(
        out int userId)
    {
        var value =
            User.FindFirst(
                ClaimTypes.NameIdentifier)?.Value;

        return int.TryParse(
            value,
            out userId);
    }

    // =====================================================
    // FORGOT PASSWORD
    // POST /api/pharmacy-auth/forgot-password
    // =====================================================

    [AllowAnonymous]
    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword(
        [FromBody] ForgotPasswordDto dto)
    {
        const string responseMessage =
            "If the email belongs to an active pharmacist, an OTP has been sent.";

        if (string.IsNullOrWhiteSpace(
                dto.Email))
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "Email is required."
            });
        }

        var email =
            dto.Email
                .Trim()
                .ToLowerInvariant();

        var user =
            await _db.Users
                .FirstOrDefaultAsync(x =>
                    x.IsActive &&
                    x.Role ==
                    "Pharmacist" &&
                    x.Email != null &&
                    x.Email.ToLower() ==
                    email);

        // Do not expose whether the email exists.
        if (user == null)
        {
            return Ok(new
            {
                Success = true,
                Message =
                    responseMessage
            });
        }

        var now =
            DateTime.UtcNow;

        if (user.PasswordResetOtpLastSentAt.HasValue &&
            now -
            user.PasswordResetOtpLastSentAt.Value <
            TimeSpan.FromMinutes(1))
        {
            return StatusCode(
                StatusCodes.Status429TooManyRequests,
                new
                {
                    Success = false,
                    Message =
                        "Please wait one minute before requesting another OTP."
                });
        }

        var otp =
            RandomNumberGenerator
                .GetInt32(
                    100000,
                    1000000)
                .ToString();

        user.PasswordResetOtpHash =
            BCrypt.Net.BCrypt.HashPassword(
                otp);

        user.PasswordResetOtpExpiresAt =
            now.AddMinutes(10);

        user.PasswordResetOtpLastSentAt =
            now;

        user.PasswordResetOtpAttempts =
            0;

        user.PasswordResetTokenHash =
            null;

        user.PasswordResetTokenExpiresAt =
            null;

        await _db.SaveChangesAsync();

        await _emailService
            .SendPasswordResetOtpAsync(
                user.Email!,
                user.Name ??
                "Pharmacist",
                otp);

        return Ok(new
        {
            Success = true,
            Message =
                responseMessage
        });
    }

    // =====================================================
    // VERIFY RESET OTP
    // POST /api/pharmacy-auth/verify-reset-otp
    // =====================================================

    [AllowAnonymous]
    [HttpPost("verify-reset-otp")]
    public async Task<IActionResult> VerifyResetOtp(
        [FromBody] VerifyPasswordResetOtpDto dto)
    {
        if (string.IsNullOrWhiteSpace(
                dto.Email) ||
            string.IsNullOrWhiteSpace(
                dto.Otp))
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "Email and OTP are required."
            });
        }

        var email =
            dto.Email
                .Trim()
                .ToLowerInvariant();

        var user =
            await _db.Users
                .FirstOrDefaultAsync(x =>
                    x.IsActive &&
                    x.Role ==
                    "Pharmacist" &&
                    x.Email != null &&
                    x.Email.ToLower() ==
                    email);

        var now =
            DateTime.UtcNow;

        if (user == null ||
            string.IsNullOrWhiteSpace(
                user.PasswordResetOtpHash) ||
            !user.PasswordResetOtpExpiresAt.HasValue ||
            user.PasswordResetOtpExpiresAt.Value <=
            now ||
            user.PasswordResetOtpAttempts >=
            5)
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "Invalid or expired OTP."
            });
        }

        user.PasswordResetOtpAttempts++;

        if (!BCrypt.Net.BCrypt.Verify(
                dto.Otp.Trim(),
                user.PasswordResetOtpHash))
        {
            await _db.SaveChangesAsync();

            return BadRequest(new
            {
                Success = false,
                Message =
                    "Invalid or expired OTP."
            });
        }

        var resetToken =
            Convert.ToHexString(
                RandomNumberGenerator
                    .GetBytes(32));

        user.PasswordResetTokenHash =
            HashToken(
                resetToken);

        user.PasswordResetTokenExpiresAt =
            now.AddMinutes(15);

        user.PasswordResetOtpHash =
            null;

        user.PasswordResetOtpExpiresAt =
            null;

        user.PasswordResetOtpAttempts =
            0;

        await _db.SaveChangesAsync();

        return Ok(new
        {
            Success = true,

            Message =
                "OTP verified.",

            ResetToken =
                resetToken,

            ExpiresInMinutes =
                15
        });
    }

    // =====================================================
    // RESET FORGOTTEN PASSWORD
    // POST /api/pharmacy-auth/reset-password
    // =====================================================

    [AllowAnonymous]
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetForgottenPassword(
        [FromBody] ResetForgottenPasswordDto dto)
    {
        if (string.IsNullOrWhiteSpace(
                dto.ResetToken))
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "Reset token is required."
            });
        }

        if (string.IsNullOrWhiteSpace(
                dto.NewPassword) ||
            dto.NewPassword.Length < 8)
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "New password must contain at least 8 characters."
            });
        }

        var tokenHash =
            HashToken(
                dto.ResetToken.Trim());

        var now =
            DateTime.UtcNow;

        var user =
            await _db.Users
                .FirstOrDefaultAsync(x =>
                    x.IsActive &&
                    x.Role ==
                    "Pharmacist" &&
                    x.PasswordResetTokenHash ==
                    tokenHash &&
                    x.PasswordResetTokenExpiresAt >
                    now);

        if (user == null)
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "Invalid or expired reset token."
            });
        }

        user.PasswordHash =
            BCrypt.Net.BCrypt.HashPassword(
                dto.NewPassword);

        user.MustChangePassword =
            false;

        user.PasswordResetTokenHash =
            null;

        user.PasswordResetTokenExpiresAt =
            null;

        user.PasswordResetOtpHash =
            null;

        user.PasswordResetOtpExpiresAt =
            null;

        user.PasswordResetOtpLastSentAt =
            null;

        user.PasswordResetOtpAttempts =
            0;

        await _db.SaveChangesAsync();

        return Ok(new
        {
            Success = true,
            Message =
                "Password reset successfully. You can now log in."
        });
    }

    // =====================================================
    // HASH RESET TOKEN
    // =====================================================

    private static string HashToken(
        string token)
    {
        return Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(
                    token)));
    }

    // Sign-in is intentionally exposed only through POST /api/auth/login.
    // This controller keeps Pharmacist password-reset/change-password/logout endpoints only.

    // =====================================================
    // ASSIGNMENT STATUS
    // GET /api/pharmacy-auth/assignment-status
    // =====================================================

    [Authorize(Roles = "Pharmacist")]
    [HttpGet("assignment-status")]
    public async Task<IActionResult> AssignmentStatus()
    {
        if (!TryGetCurrentUserId(
                out var userId))
        {
            return Unauthorized(new
            {
                Success = false,
                Message =
                    "Invalid authentication token."
            });
        }

        var user =
            await _db.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(x =>
                    x.Id == userId &&
                    x.IsActive &&
                    x.Role ==
                    "Pharmacist");

        if (user == null)
        {
            return Unauthorized(new
            {
                Success = false,
                Message =
                    "Pharmacist was not found."
            });
        }

        var assigned =
            user.AccountStatus ==
            "Active" &&
            user.PharmacyId.HasValue &&
            user.BranchId.HasValue;

        int? publicBranchId = null;
        string? pharmacyName = null;
        string? branchName = null;

        if (user.PharmacyId.HasValue)
        {
            pharmacyName = await _db.Pharmacies.AsNoTracking()
                .Where(p => p.Id == user.PharmacyId.Value)
                .Select(p => p.Name)
                .FirstOrDefaultAsync();
        }

        if (user.PharmacyId.HasValue && user.BranchId.HasValue)
        {
            publicBranchId = await PharmacyPublicBranchMapper.GetPublicBranchIdAsync(
                _db, user.PharmacyId.Value, user.BranchId.Value);

            branchName = await _db.Branches.AsNoTracking()
                .Where(b => b.Id == user.BranchId.Value)
                .Select(b => b.Name)
                .FirstOrDefaultAsync();
        }

        return Ok(new
        {
            Success = true,

            user.AccountStatus,

            user.PharmacyId,

            PharmacyName = pharmacyName,

            BranchId = publicBranchId,

            BranchName = branchName,

            IsPharmacyAssigned =
                assigned,

            CanAccessPharmacyOperations =
                assigned,

            RequiresNewLogin =
                assigned &&
                !string.Equals(
                    User.FindFirst(
                        "IsPharmacyAssigned")?.Value,
                    "true",
                    StringComparison.OrdinalIgnoreCase)
        });
    }

    // =====================================================
    // CHANGE PASSWORD
    // POST /api/pharmacy-auth/change-password
    // =====================================================

    [Authorize(Roles = "Pharmacist")]
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(
        [FromBody] ChangePasswordDto dto)
    {
        if (!TryGetCurrentUserId(
                out var userId))
        {
            return Unauthorized(new
            {
                Success = false,
                Message =
                    "Invalid authentication token."
            });
        }

        if (string.IsNullOrWhiteSpace(
                dto.CurrentPassword))
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "Current password is required."
            });
        }

        if (string.IsNullOrWhiteSpace(
                dto.NewPassword) ||
            dto.NewPassword.Length < 8)
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "New password must contain at least 8 characters."
            });
        }

        if (string.Equals(
                dto.CurrentPassword,
                dto.NewPassword,
                StringComparison.Ordinal))
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "New password must be different from the current password."
            });
        }

        var user =
            await _db.Users
                .FirstOrDefaultAsync(x =>
                    x.Id == userId &&
                    x.IsActive &&
                    x.Role ==
                    "Pharmacist");

        if (user == null)
        {
            return Unauthorized(new
            {
                Success = false,
                Message =
                    "Pharmacist was not found."
            });
        }

        if (string.IsNullOrWhiteSpace(
                user.PasswordHash) ||
            !BCrypt.Net.BCrypt.Verify(
                dto.CurrentPassword,
                user.PasswordHash))
        {
            return BadRequest(new
            {
                Success = false,
                Message =
                    "Current password is incorrect."
            });
        }

        user.PasswordHash =
            BCrypt.Net.BCrypt.HashPassword(
                dto.NewPassword);

        user.MustChangePassword =
            false;

        await _db.SaveChangesAsync();

        return Ok(new
        {
            Success = true,
            Message =
                "Password changed successfully."
        });
    }

    // =====================================================
    // PHARMACIST LOGOUT
    // POST /api/pharmacy-auth/logout
    // =====================================================

    [Authorize(Roles = "Pharmacist")]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        if (!TryGetCurrentUserId(
                out var userId))
        {
            return Unauthorized(new
            {
                Success = false,
                Message =
                    "Invalid authentication token."
            });
        }

        var loginActivity =
            await _db.AuditLogs
                .Where(x =>
                    x.UserId ==
                    userId &&
                    x.Role ==
                    "Pharmacist" &&
                    x.IsLoginActivity &&
                    x.IsOnline)
                .OrderByDescending(x =>
                    x.LoginTime)
                .FirstOrDefaultAsync();

        if (loginActivity != null)
        {
            loginActivity.IsOnline =
                false;

            loginActivity.LogoutTime =
                DateTime.UtcNow;

            loginActivity.Timestamp =
                DateTime.UtcNow;

            await _db.SaveChangesAsync();
        }

        return Ok(new
        {
            Success = true,
            Message =
                "Pharmacist logged out successfully."
        });
    }

    public sealed record UpdatePharmacistProfileRequest(
        string? Name,
        string? Phone,
        string? MobileNumber);

    public sealed record UpdatePharmacistNotificationPreferencesRequest(
        bool NewPrescriptions = true,
        bool PendingPrescriptions = true,
        bool MedicineStock = true,
        bool LowStock = true,
        bool ExpiryAlerts = true,
        bool PaymentNotifications = true,
        bool ReturnNotifications = true,
        bool SystemNotifications = true);

    // =====================================================
    // GET PHARMACIST PROFILE
    // GET /api/pharmacy-auth/profile
    // =====================================================

    [Authorize(Roles = "Pharmacist")]
    [HttpGet("profile")]
    public async Task<IActionResult> GetProfile(CancellationToken ct)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Unauthorized(new { Success = false, Message = "Invalid authentication token." });

        var user = await _db.Users.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == userId && x.IsActive && x.Role == "Pharmacist", ct);

        if (user == null)
            return Unauthorized(new { Success = false, Message = "Pharmacist was not found." });

        var pharmacyInfo = user.PharmacyId.HasValue
            ? await _db.Pharmacies.AsNoTracking()
                .Where(p => p.Id == user.PharmacyId.Value)
                .Select(p => new { p.Name, p.Email, p.Phone })
                .FirstOrDefaultAsync(ct)
            : null;

        var branchInfo = user.BranchId.HasValue
            ? await _db.Branches.AsNoTracking()
                .Where(b => b.Id == user.BranchId.Value)
                .Select(b => new { b.Name, b.Email, b.Phone })
                .FirstOrDefaultAsync(ct)
            : null;

        int? publicBranchId = user.PharmacyId.HasValue && user.BranchId.HasValue
            ? await PharmacyPublicBranchMapper.GetPublicBranchIdAsync(_db, user.PharmacyId.Value, user.BranchId.Value)
            : null;

        return Ok(new
        {
            Success = true,
            Profile = new
            {
                user.Id,
                user.Name,
                user.Email,
                Phone = user.MobileNumber ?? string.Empty,
                MobileNumber = user.MobileNumber ?? string.Empty,
                user.Role,
                user.AccountStatus,
                user.PharmacyId,
                PharmacyName = pharmacyInfo?.Name,
                BranchId = publicBranchId,
                BranchName = branchInfo?.Name,
                SupportEmail = branchInfo?.Email ?? pharmacyInfo?.Email,
                SupportPhone = branchInfo?.Phone ?? pharmacyInfo?.Phone
            }
        });
    }

    // =====================================================
    // UPDATE PHARMACIST PROFILE
    // PUT /api/pharmacy-auth/profile
    // =====================================================

    [Authorize(Roles = "Pharmacist")]
    [HttpPut("profile")]
    public async Task<IActionResult> UpdateProfile(
        [FromBody] UpdatePharmacistProfileRequest dto,
        CancellationToken ct)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Unauthorized(new { Success = false, Message = "Invalid authentication token." });

        var cleanName = (dto.Name ?? string.Empty).Trim();
        if (cleanName.Length < 2 || cleanName.Length > 150)
            return BadRequest(new { Success = false, Message = "Pharmacist Name must be between 2 and 150 characters." });

        var rawPhone = (dto.Phone ?? dto.MobileNumber ?? string.Empty).Trim();
        var cleanPhone = new string(rawPhone.Where(char.IsDigit).ToArray());
        if (cleanPhone.Length > 0 && (cleanPhone.Length < 10 || cleanPhone.Length > 15))
            return BadRequest(new { Success = false, Message = "Phone number must contain 10 to 15 digits, or be left blank." });

        var user = await _db.Users
            .FirstOrDefaultAsync(x => x.Id == userId && x.IsActive && x.Role == "Pharmacist", ct);

        if (user == null)
            return Unauthorized(new { Success = false, Message = "Pharmacist was not found." });

        user.Name = cleanName;
        user.MobileNumber = cleanPhone.Length > 0 ? cleanPhone : null;

        _db.AuditLogs.Add(new Models.AuditLog
        {
            UserId = user.Id,
            UserName = cleanName,
            Role = "Pharmacist",
            BranchId = user.BranchId,
            Action = "Update Pharmacist Profile",
            SystemAction = $"Pharmacist updated profile display name/phone",
            IsLoginActivity = false,
            LoginTime = DateTime.UtcNow
        });

        await _db.SaveChangesAsync(ct);

        string? pharmacyName = user.PharmacyId.HasValue
            ? await _db.Pharmacies.AsNoTracking()
                .Where(p => p.Id == user.PharmacyId.Value)
                .Select(p => p.Name)
                .FirstOrDefaultAsync(ct)
            : null;

        string? branchName = user.BranchId.HasValue
            ? await _db.Branches.AsNoTracking()
                .Where(b => b.Id == user.BranchId.Value)
                .Select(b => b.Name)
                .FirstOrDefaultAsync(ct)
            : null;

        int? publicBranchId = user.PharmacyId.HasValue && user.BranchId.HasValue
            ? await PharmacyPublicBranchMapper.GetPublicBranchIdAsync(_db, user.PharmacyId.Value, user.BranchId.Value)
            : null;

        return Ok(new
        {
            Success = true,
            Message = "Profile updated successfully.",
            Profile = new
            {
                user.Id,
                user.Name,
                user.Email,
                Phone = user.MobileNumber ?? string.Empty,
                MobileNumber = user.MobileNumber ?? string.Empty,
                user.Role,
                user.AccountStatus,
                user.PharmacyId,
                PharmacyName = pharmacyName,
                BranchId = publicBranchId,
                BranchName = branchName
            }
        });
    }

    // =====================================================
    // GET NOTIFICATION PREFERENCES
    // GET /api/pharmacy-auth/notification-preferences
    // =====================================================

    [Authorize(Roles = "Pharmacist")]
    [HttpGet("notification-preferences")]
    public async Task<IActionResult> GetNotificationPreferences(CancellationToken ct)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Unauthorized(new { Success = false, Message = "Invalid authentication token." });

        var pref = await _db.PharmacistNotificationPreferences.AsNoTracking()
            .SingleOrDefaultAsync(x => x.UserId == userId, ct);

        return Ok(new
        {
            Success = true,
            Preferences = new
            {
                newPrescriptions = pref?.NewPrescriptions ?? true,
                pendingPrescriptions = pref?.PendingPrescriptions ?? true,
                medicineStock = pref?.MedicineStock ?? true,
                lowStock = pref?.LowStock ?? true,
                expiryAlerts = pref?.ExpiryAlerts ?? true,
                paymentNotifications = pref?.PaymentNotifications ?? true,
                returnNotifications = pref?.ReturnNotifications ?? true,
                systemNotifications = pref?.SystemNotifications ?? true,
                updatedAt = pref?.UpdatedAt
            }
        });
    }

    // =====================================================
    // UPDATE NOTIFICATION PREFERENCES
    // PUT /api/pharmacy-auth/notification-preferences
    // =====================================================

    [Authorize(Roles = "Pharmacist")]
    [HttpPut("notification-preferences")]
    public async Task<IActionResult> UpdateNotificationPreferences(
        [FromBody] UpdatePharmacistNotificationPreferencesRequest dto,
        CancellationToken ct)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Unauthorized(new { Success = false, Message = "Invalid authentication token." });

        var user = await _db.Users.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == userId && x.IsActive && x.Role == "Pharmacist", ct);

        if (user == null)
            return Unauthorized(new { Success = false, Message = "Pharmacist was not found." });

        var now = DateTime.UtcNow;
        var pref = await _db.PharmacistNotificationPreferences
            .SingleOrDefaultAsync(x => x.UserId == userId, ct);

        if (pref == null)
        {
            pref = new Models.PharmacistNotificationPreference
            {
                UserId = userId,
                NewPrescriptions = dto.NewPrescriptions,
                PendingPrescriptions = dto.PendingPrescriptions,
                MedicineStock = dto.MedicineStock,
                LowStock = dto.LowStock,
                ExpiryAlerts = dto.ExpiryAlerts,
                PaymentNotifications = dto.PaymentNotifications,
                ReturnNotifications = dto.ReturnNotifications,
                SystemNotifications = dto.SystemNotifications,
                UpdatedAt = now
            };
            _db.PharmacistNotificationPreferences.Add(pref);
        }
        else
        {
            pref.NewPrescriptions = dto.NewPrescriptions;
            pref.PendingPrescriptions = dto.PendingPrescriptions;
            pref.MedicineStock = dto.MedicineStock;
            pref.LowStock = dto.LowStock;
            pref.ExpiryAlerts = dto.ExpiryAlerts;
            pref.PaymentNotifications = dto.PaymentNotifications;
            pref.ReturnNotifications = dto.ReturnNotifications;
            pref.SystemNotifications = dto.SystemNotifications;
            pref.UpdatedAt = now;
        }

        await _db.SaveChangesAsync(ct);

        return Ok(new
        {
            Success = true,
            Message = "Notification preferences saved successfully.",
            Preferences = new
            {
                newPrescriptions = pref.NewPrescriptions,
                pendingPrescriptions = pref.PendingPrescriptions,
                medicineStock = pref.MedicineStock,
                lowStock = pref.LowStock,
                expiryAlerts = pref.ExpiryAlerts,
                paymentNotifications = pref.PaymentNotifications,
                returnNotifications = pref.ReturnNotifications,
                systemNotifications = pref.SystemNotifications,
                updatedAt = DateTime.SpecifyKind(pref.UpdatedAt, DateTimeKind.Utc)
            }
        });
    }

    public sealed record UpdatePharmacistWorkspacePreferencesRequest(
        string? ColorMode,
        string? ThemeId,
        string? CustomColor,
        string? Language,
        string? DefaultLandingPage,
        string? TableDensity,
        int? ItemsPerPage,
        bool? ShowGreetingCard,
        bool? ShowQuickActions,
        bool? AutoRefreshDashboard,
        bool? HighlightUrgentAlerts);

    // =====================================================
    // GET WORKSPACE PREFERENCES
    // GET /api/pharmacy-auth/workspace-preferences
    // =====================================================

    [Authorize(Roles = "Pharmacist")]
    [HttpGet("workspace-preferences")]
    public async Task<IActionResult> GetWorkspacePreferences(CancellationToken ct)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Unauthorized(new { Success = false, Message = "Invalid authentication token." });

        var pref = await _db.PharmacistWorkspacePreferences.AsNoTracking()
            .SingleOrDefaultAsync(x => x.UserId == userId, ct);

        return Ok(new
        {
            Success = true,
            Preferences = DescribeWorkspacePreferences(pref)
        });
    }

    // =====================================================
    // UPDATE WORKSPACE PREFERENCES
    // PUT /api/pharmacy-auth/workspace-preferences
    // =====================================================

    [Authorize(Roles = "Pharmacist")]
    [HttpPut("workspace-preferences")]
    public async Task<IActionResult> UpdateWorkspacePreferences(
        [FromBody] UpdatePharmacistWorkspacePreferencesRequest dto,
        CancellationToken ct)
    {
        if (!TryGetCurrentUserId(out var userId))
            return Unauthorized(new { Success = false, Message = "Invalid authentication token." });

        var user = await _db.Users.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == userId && x.IsActive && x.Role == "Pharmacist", ct);

        if (user == null)
            return Unauthorized(new { Success = false, Message = "Pharmacist was not found." });

        var now = DateTime.UtcNow;
        var pref = await _db.PharmacistWorkspacePreferences
            .SingleOrDefaultAsync(x => x.UserId == userId, ct);

        if (pref == null)
        {
            pref = new Models.PharmacistWorkspacePreference
            {
                UserId = userId,
                UpdatedAt = now
            };
            _db.PharmacistWorkspacePreferences.Add(pref);
        }

        if (!string.IsNullOrWhiteSpace(dto.ColorMode))
        {
            var mode = dto.ColorMode.Trim().ToLowerInvariant();
            if (mode is not ("light" or "dark" or "system"))
                return BadRequest(new { Success = false, Message = "ColorMode must be light, dark, or system." });
            pref.ColorMode = mode;
        }

        if (!string.IsNullOrWhiteSpace(dto.ThemeId))
        {
            var themeId = dto.ThemeId.Trim().ToLowerInvariant();
            if (themeId.Length > 32)
                return BadRequest(new { Success = false, Message = "Invalid theme identifier." });
            pref.ThemeId = themeId;
        }

        if (dto.CustomColor is not null)
        {
            var trimmedColor = dto.CustomColor.Trim();
            pref.CustomColor = trimmedColor.Length > 0 && trimmedColor.Length <= 16 ? trimmedColor : null;
        }

        if (!string.IsNullOrWhiteSpace(dto.Language))
        {
            var lang = dto.Language.Trim().ToLowerInvariant();
            if (lang is not ("en" or "te"))
                return BadRequest(new { Success = false, Message = "Language must be 'en' or 'te'." });
            pref.Language = lang;
        }

        if (!string.IsNullOrWhiteSpace(dto.DefaultLandingPage))
        {
            var landing = dto.DefaultLandingPage.Trim();
            var allowedLanding = new[]
            {
                "/pharmacist/dashboard",
                "/pharmacist/dispensing",
                "/pharmacist/medicines",
                "/pharmacist/bills",
                "/pharmacist/returns",
                "/pharmacist/reports",
                "/pharmacist/notifications"
            };
            if (!allowedLanding.Contains(landing, StringComparer.OrdinalIgnoreCase))
                return BadRequest(new { Success = false, Message = "Unsupported default landing page." });
            pref.DefaultLandingPage = landing;
        }

        if (!string.IsNullOrWhiteSpace(dto.TableDensity))
        {
            var density = dto.TableDensity.Trim().ToLowerInvariant();
            if (density is not ("comfortable" or "compact"))
                return BadRequest(new { Success = false, Message = "TableDensity must be comfortable or compact." });
            pref.TableDensity = density;
        }

        if (dto.ItemsPerPage.HasValue)
        {
            if (dto.ItemsPerPage.Value is not (10 or 20 or 25 or 50))
                return BadRequest(new { Success = false, Message = "ItemsPerPage must be 10, 20, 25, or 50." });
            pref.ItemsPerPage = dto.ItemsPerPage.Value;
        }

        if (dto.ShowGreetingCard.HasValue) pref.ShowGreetingCard = dto.ShowGreetingCard.Value;
        if (dto.ShowQuickActions.HasValue) pref.ShowQuickActions = dto.ShowQuickActions.Value;
        if (dto.AutoRefreshDashboard.HasValue) pref.AutoRefreshDashboard = dto.AutoRefreshDashboard.Value;
        if (dto.HighlightUrgentAlerts.HasValue) pref.HighlightUrgentAlerts = dto.HighlightUrgentAlerts.Value;

        pref.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);

        return Ok(new
        {
            Success = true,
            Message = "Workspace preferences saved successfully.",
            Preferences = DescribeWorkspacePreferences(pref)
        });
    }

    private static object DescribeWorkspacePreferences(Models.PharmacistWorkspacePreference? pref) => new
    {
        colorMode = pref?.ColorMode ?? "light",
        themeId = pref?.ThemeId ?? "teal",
        customColor = pref?.CustomColor,
        language = pref?.Language ?? "en",
        defaultLandingPage = pref?.DefaultLandingPage ?? "/pharmacist/dashboard",
        tableDensity = pref?.TableDensity ?? "comfortable",
        itemsPerPage = pref?.ItemsPerPage ?? 10,
        showGreetingCard = pref?.ShowGreetingCard ?? true,
        showQuickActions = pref?.ShowQuickActions ?? true,
        autoRefreshDashboard = pref?.AutoRefreshDashboard ?? true,
        highlightUrgentAlerts = pref?.HighlightUrgentAlerts ?? true,
        updatedAt = pref is not null ? DateTime.SpecifyKind(pref.UpdatedAt, DateTimeKind.Utc) : (DateTime?)null
    };
}
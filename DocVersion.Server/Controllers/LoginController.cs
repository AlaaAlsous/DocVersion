using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Net.Mail;
using DocVersion.Server.Data;
using DocVersion.Server.Models;
using DocVersion.Server.Security;
using DocVersion.Server.Services;

namespace DocVersion.Server.Controllers;

[ApiController]
[Route("api/[controller]")]
[EnableRateLimiting(AuthSetup.LoginPolicy)]
public class LoginController : ControllerBase
{
    private const int MaxEmailLength = 254;
    private const int MinPasswordLength = 8;
    private const string WrongCodeMessage = "The invite code is not correct.";

    private readonly AppDbContext _db;
    private readonly IPasswordHasher<UserAccount> _passwordHasher;
    private readonly JwtService _jwtService;
    private readonly PasswordResetMailer _resetMailer;
    private readonly SettingsService _settings;
    private readonly InviteService _invites;
    private readonly FileStorage _storage;

    public LoginController(
        AppDbContext db,
        IPasswordHasher<UserAccount> passwordHasher,
        JwtService jwtService,
        PasswordResetMailer resetMailer,
        SettingsService settings,
        InviteService invites,
        FileStorage storage
    )
    {
        _db = db;
        _passwordHasher = passwordHasher;
        _jwtService = jwtService;
        _resetMailer = resetMailer;
        _settings = settings;
        _invites = invites;
        _storage = storage;
    }

    [HttpPost]
    public async Task<IActionResult> Login([FromBody] AuthRequest request)
    {
        var email = NormalizeEmail(request.Email);
        if (email is null || string.IsNullOrWhiteSpace(request.Password))
            return BadRequest(new { message = "Email and password are required." });

        var user = await _db.UserAccounts.FirstOrDefaultAsync(x => x.Email == email);
        if (user is null)
            return Unauthorized();

        var verifyResult = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (verifyResult == PasswordVerificationResult.Failed)
            return Unauthorized();

        return Ok(CreateAuthResponse(user));
    }

    [HttpGet("registration")]
    [EnableRateLimiting(AuthSetup.SessionPolicy)]
    public async Task<IActionResult> GetRegistration()
    {
        var mode = (await _settings.GetAsync()).Registration;
        return Ok(new { CodeRequired = mode == RegistrationMode.Code, Closed = mode == RegistrationMode.Closed });
    }

    [HttpPost("register")]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request)
    {
        var mode = (await _settings.GetAsync()).Registration;
        if (mode is not (RegistrationMode.Open or RegistrationMode.Code))
            return BadRequest(new { message = "New accounts are closed right now." });

        var needsInvite = mode == RegistrationMode.Code;
        if (needsInvite && !await _invites.IsUsableAsync(request.Code))
            return BadRequest(new { message = WrongCodeMessage });

        var email = NormalizeEmail(request.Email);
        if (email is null || email.Length > MaxEmailLength)
            return BadRequest(new { message = "Email must be a valid email address." });

        if (!IsValidNewPassword(request.Password))
            return BadRequest(new { message = $"Password must be at least {MinPasswordLength} characters." });

        var exists = await _db.UserAccounts.AnyAsync(x => x.Email == email);
        if (exists)
            return Conflict(new { message = "User already exists." });

        var user = new UserAccount
        {
            Email = email,
            PasswordHash = ""
        };

        user.PasswordHash = _passwordHasher.HashPassword(user, request.Password);

        try
        {
            if (!needsInvite)
            {
                _db.UserAccounts.Add(user);
                await _db.SaveChangesAsync();
            }
            else if (!await _invites.TryAddUserAsync(user, request.Code))
            {
                return BadRequest(new { message = WrongCodeMessage });
            }
        }
        catch (DbUpdateException)
        {
            // Another request may have registered the same email after the check above.
            if (!await _db.UserAccounts.AnyAsync(x => x.Email == email))
                throw;

            return Conflict(new { message = "User already exists." });
        }

        // An interrupted removal can leave files behind, and a new account must never see them.
        await _storage.DeleteAllAsync(email);

        return Ok(CreateAuthResponse(user));
    }

    [HttpPost("password")]
    [Authorize]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request)
    {
        var user = await FindUserByEmailAsync(User.FindFirstValue(ClaimTypes.Email));
        if (user is null)
            return Unauthorized();

        var verifyResult = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword);
        if (verifyResult == PasswordVerificationResult.Failed)
            return BadRequest(new { message = "The current password is wrong." });

        if (!IsValidNewPassword(request.NewPassword))
            return BadRequest(new { message = $"Password must be at least {MinPasswordLength} characters." });

        await SetPasswordAsync(user, request.NewPassword);
        return Ok(CreateAuthResponse(user));
    }

    [HttpPost("forgot")]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request)
    {
        if (!_resetMailer.IsAvailable)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Password reset by email is not set up." });

        var user = await FindUserByEmailAsync(request.Email);
        if (user is not null)
            _resetMailer.Send(user.Email, _jwtService.CreateResetToken(user.Email, user.RefreshTokenVersion));

        return Ok(new { message = "If the account exists, a link is on its way. Check your spam folder too." });
    }

    [HttpPost("reset")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request)
    {
        var user = await FindUserByTokenAsync(request.Token, "reset");
        if (user is null)
            return BadRequest(new { message = "The link is no longer valid. Ask for a new one." });

        if (!IsValidNewPassword(request.NewPassword))
            return BadRequest(new { message = $"Password must be at least {MinPasswordLength} characters." });

        await SetPasswordAsync(user, request.NewPassword);
        return NoContent();
    }

    [HttpPost("refresh")]
    [EnableRateLimiting(AuthSetup.SessionPolicy)]
    public async Task<IActionResult> Refresh()
    {
        var user = await FindUserByRefreshCookieAsync();
        if (user is null)
            return Unauthorized();

        return Ok(CreateAuthResponse(user));
    }

    [HttpPost("logout")]
    [EnableRateLimiting(AuthSetup.SessionPolicy)]
    public async Task<IActionResult> Logout()
    {
        var user = await FindUserByEmailAsync(User.FindFirstValue(ClaimTypes.Email))
            ?? await FindUserByRefreshCookieAsync();

        if (user is not null)
        {
            user.RefreshTokenVersion += 1;
            await _db.SaveChangesAsync();
        }

        ClearRefreshCookie();
        return Ok();
    }

    private async Task<UserAccount?> FindUserByEmailAsync(string? value)
    {
        var email = NormalizeEmail(value);
        return email is null ? null : await _db.UserAccounts.FirstOrDefaultAsync(x => x.Email == email);
    }

    // A new version logs out all devices and makes earlier reset links invalid.
    private async Task SetPasswordAsync(UserAccount user, string password)
    {
        user.PasswordHash = _passwordHasher.HashPassword(user, password);
        user.RefreshTokenVersion += 1;
        await _db.SaveChangesAsync();
    }

    private Task<UserAccount?> FindUserByRefreshCookieAsync() =>
        FindUserByTokenAsync(Request.Cookies["refreshToken"], "refresh");

    private async Task<UserAccount?> FindUserByTokenAsync(string? token, string tokenType)
    {
        if (string.IsNullOrWhiteSpace(token))
            return null;

        var principal = _jwtService.ValidateToken(token, tokenType);
        if (principal is null)
            return null;

        var user = await FindUserByEmailAsync(principal.FindFirstValue(ClaimTypes.Email));
        var versionClaim = principal.FindFirstValue("rtv");

        return int.TryParse(versionClaim, out var tokenVersion) && tokenVersion == user?.RefreshTokenVersion
            && principal.IsTokenFor(user.CreatedAt)
            ? user
            : null;
    }

    private object CreateAuthResponse(UserAccount user)
    {
        var tokens = _jwtService.CreateAuthTokens(user.Email, user.RefreshTokenVersion);
        SetRefreshCookie(tokens.RefreshToken);
        return new { Token = tokens.Token };
    }

    private void SetRefreshCookie(string refreshToken)
    {
        Response.Cookies.Append("refreshToken", refreshToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Expires = DateTimeOffset.UtcNow.AddDays(_jwtService.GetRefreshTokenDays()),
            Path = "/"
        });
    }

    private void ClearRefreshCookie()
    {
        Response.Cookies.Delete("refreshToken", new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = "/"
        });
    }

    private static bool IsValidNewPassword(string password) =>
        !string.IsNullOrWhiteSpace(password) && password.Length >= MinPasswordLength;

    private static string? NormalizeEmail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var candidate = value.Trim();
        try
        {
            var parsed = new MailAddress(candidate);
            if (!string.Equals(parsed.Address, candidate, StringComparison.OrdinalIgnoreCase))
                return null;

            // The email is also the name of the user's folder, so "a@b.com/docs" would open a folder of a@b.com.
            if (parsed.Host.Contains('/'))
                return null;

            return parsed.Address.ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    public record AuthRequest(string Email, string Password);
    public record RegisterRequest(string Email, string Password, string? Code = null);
    public record ChangePasswordRequest(string CurrentPassword, string NewPassword);
    public record ForgotPasswordRequest(string Email);
    public record ResetPasswordRequest(string Token, string NewPassword);
}

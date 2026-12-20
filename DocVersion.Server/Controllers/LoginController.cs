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

namespace DocVersion.Server.Controllers;

[ApiController]
[Route("api/[controller]")]
[EnableRateLimiting(AuthSetup.LoginPolicy)]
public class LoginController : ControllerBase
{
    private const int MaxEmailLength = 254;
    private const int MinPasswordLength = 8;

    private readonly AppDbContext _db;
    private readonly IPasswordHasher<UserAccount> _passwordHasher;
    private readonly JwtService _jwtService;

    public LoginController(
        AppDbContext db,
        IPasswordHasher<UserAccount> passwordHasher,
        JwtService jwtService
    )
    {
        _db = db;
        _passwordHasher = passwordHasher;
        _jwtService = jwtService;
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

    [HttpPost("register")]
    public async Task<IActionResult> Register([FromBody] AuthRequest request)
    {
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

        _db.UserAccounts.Add(user);

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Another request may have registered the same email after the check above.
            if (!await _db.UserAccounts.AnyAsync(x => x.Email == email))
                throw;

            return Conflict(new { message = "User already exists." });
        }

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

        user.PasswordHash = _passwordHasher.HashPassword(user, request.NewPassword);
        user.RefreshTokenVersion += 1;
        await _db.SaveChangesAsync();

        return Ok(CreateAuthResponse(user));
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

    private async Task<UserAccount?> FindUserByRefreshCookieAsync()
    {
        var refreshToken = Request.Cookies["refreshToken"];
        if (string.IsNullOrWhiteSpace(refreshToken))
            return null;

        var principal = _jwtService.ValidateRefreshToken(refreshToken);
        if (principal?.FindFirstValue("token_type") != "refresh")
            return null;

        var user = await FindUserByEmailAsync(principal.FindFirstValue(ClaimTypes.Email));
        var versionClaim = principal.FindFirstValue("rtv");

        return int.TryParse(versionClaim, out var tokenVersion) && tokenVersion == user?.RefreshTokenVersion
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

            return parsed.Address.ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    public record AuthRequest(string Email, string Password);
    public record ChangePasswordRequest(string CurrentPassword, string NewPassword);
}

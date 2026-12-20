using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using DocVersion.Server.Security;

namespace DocVersion.Server.Services;

public class SmtpOptions
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public bool EnableSsl { get; set; } = true;
    public string UserName { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
}

public class PasswordResetMailer
{
    private static readonly TimeSpan MailInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(30);

    private readonly SmtpOptions _smtp;
    private readonly string _publicUrl;
    private readonly bool _showLinkInLog;
    private readonly IMemoryCache _cache;
    private readonly ILogger<PasswordResetMailer> _logger;

    public PasswordResetMailer(
        IOptions<SmtpOptions> smtp, IConfiguration config, IWebHostEnvironment environment, IMemoryCache cache, ILogger<PasswordResetMailer> logger)
    {
        _smtp = smtp.Value;
        _publicUrl = (config["PublicUrl"] ?? string.Empty).TrimEnd('/');
        _showLinkInLog = environment.IsDevelopment() && !HasSmtp;
        _cache = cache;
        _logger = logger;
    }

    public bool IsAvailable => _publicUrl.Length > 0 && (HasSmtp || _showLinkInLog);

    private bool HasSmtp => _smtp.Host.Length > 0 && _smtp.UserName.Length > 0 && _smtp.Password.Length > 0;

    /// <summary>Sends in the background, so the response time does not reveal whether the account exists.</summary>
    public void Send(string email, string token)
    {
        var cacheKey = $"password-reset:{email}";
        if (_cache.TryGetValue(cacheKey, out _))
            return;

        _cache.Set(cacheKey, true, MailInterval);
        _ = SendAsync(email, token, cacheKey);
    }

    private async Task SendAsync(string email, string token, string cacheKey)
    {
        // The part after # is never sent to a server, so the token does not end up in any log.
        var link = $"{_publicUrl}/#reset={token}";

        if (_showLinkInLog)
        {
            _logger.LogInformation("SMTP is not set up. Password reset link for {Email}: {Link}", email, link);
            return;
        }

        try
        {
            using var client = new SmtpClient(_smtp.Host, _smtp.Port)
            {
                EnableSsl = _smtp.EnableSsl,
                Credentials = new NetworkCredential(_smtp.UserName, _smtp.Password)
            };

            var from = _smtp.From.Length > 0 ? _smtp.From : _smtp.UserName;
            using var message = new MailMessage(new MailAddress(from, "DocVersion"), new MailAddress(email))
            {
                Subject = "Reset your DocVersion password",
                Body = $"""
                    Someone asked to reset the password for your DocVersion account.

                    Choose a new password here:
                    {link}

                    The link works once and for {JwtService.ResetTokenMinutes} minutes. If you did not ask for this, ignore this email.
                    """
            };

            using var timeout = new CancellationTokenSource(SendTimeout);
            await client.SendMailAsync(message, timeout.Token);
        }
        catch (Exception ex)
        {
            _cache.Remove(cacheKey);
            _logger.LogError(ex, "Could not send password reset email");
        }
    }
}

using Azure;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.HttpOverrides;
using System.Text.Json.Serialization;
using Microsoft.Extensions.FileProviders;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using DocVersion.Server.Admin;
using DocVersion.Server.Services;
using DocVersion.Server.Security;
using DocVersion.Server.Hubs;
using DocVersion.Server.Models;
using DocVersion.Server.Data;


var builder = WebApplication.CreateBuilder(args);
var keyVaultUrl = builder.Configuration["KeyVaultUrl"];
var databaseUrl = builder.Configuration["DATABASE_URL"];
var usesPostgres = !string.IsNullOrEmpty(databaseUrl);

if (!usesPostgres && !string.IsNullOrEmpty(keyVaultUrl))
{
    var credential = builder.Environment.IsDevelopment()
        ? new DefaultAzureCredential(new DefaultAzureCredentialOptions
        {
            ExcludeManagedIdentityCredential = true
        })
        : new DefaultAzureCredential();

    var secretClient = new SecretClient(new Uri(keyVaultUrl), credential);

    var sqlSecret = await secretClient.GetSecretAsync("SqlConnectionString");
    builder.Configuration["SqlConnectionString"] = sqlSecret.Value.Value;

    var jwtSecret = await secretClient.GetSecretAsync("Jwt-Key");
    builder.Configuration["Jwt:Key"] = jwtSecret.Value.Value;

    try
    {
        var smtpSecret = await secretClient.GetSecretAsync("Smtp-Password");
        builder.Configuration["Smtp:Password"] = smtpSecret.Value.Value;
    }
    catch (RequestFailedException ex) when (ex.Status == StatusCodes.Status404NotFound)
    {
        // Email is optional. Without this secret only password reset is unavailable.
    }
}
else if (!usesPostgres && !builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException("KeyVaultUrl or DATABASE_URL missing.");
}

var jwtKey = builder.Configuration["Jwt:Key"]
    ?? throw new InvalidOperationException("Jwt:Key missing.");

if (usesPostgres)
{
    builder.Services.AddDbContext<AppDbContext, PostgresAppDbContext>(options =>
        options.UseNpgsql(PostgresConnection.FromUrl(databaseUrl!), npgsqlOptions =>
        {
            npgsqlOptions.EnableRetryOnFailure();
        }));
}
else
{
    var connectionString = builder.Configuration["SqlConnectionString"]
        ?? throw new InvalidOperationException("SqlConnectionString missing.");

    builder.Services.AddDbContext<AppDbContext>(options =>
        options.UseSqlServer(connectionString, sqlOptions =>
        {
            sqlOptions.EnableRetryOnFailure(5, TimeSpan.FromSeconds(10), null);
        }));
}

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()
            .WithOrigins(
                "https://docversion-app-hqeee2bdajfwe4ed.germanywestcentral-01.azurewebsites.net",
                "https://localhost:5173",
                "http://localhost:5173"
            );
    });
});

builder.Services.AddControllers();
builder.Services.AddSignalR();
builder.Services.AddScoped<IPasswordHasher<UserAccount>, PasswordHasher<UserAccount>>();
builder.Services.AddScoped<JwtService>();
builder.Services.AddSingleton<AccountSessions>();
builder.Services.AddScoped<FileService>();
builder.Services.AddScoped<SettingsService>();
builder.Services.AddScoped<InviteService>();
builder.Services.AddScoped<AdminService>();
builder.Services.AddHostedService<AdminApi>();
var storagePath = builder.Configuration["Storage:Path"];
if (!string.IsNullOrEmpty(storagePath))
    builder.Services.AddSingleton<FileStorage>(new DiskFileStorage(storagePath));
else
    builder.Services.AddSingleton<FileStorage, BlobStorageService>();
builder.Services.AddHostedService<BinCleanupService>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<PasswordResetMailer>();
builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection("Smtp"));
builder.Services.AddSingleton<IUserIdProvider, NameUserIdProvider>();
builder.Services.AddAuthRateLimiter();

var runsInAppService = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBSITE_INSTANCE_ID"));
var clientIpHeader = builder.Configuration["ClientIpHeader"];
var readsClientIpFromProxy = runsInAppService || !string.IsNullOrEmpty(clientIpHeader);
if (readsClientIpFromProxy)
{
    // App Service puts the real client address last, and only the last entry is read, so spoofed ones are ignored.
    // Behind another proxy, ClientIpHeader must be a header that the proxy always sets itself.
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
        if (!string.IsNullOrEmpty(clientIpHeader))
            options.ForwardedForHeaderName = clientIpHeader;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    });
}

var jwtIssuer = builder.Configuration["Jwt:Issuer"]
    ?? throw new InvalidOperationException("Jwt:Issuer missing.");

var jwtAudience = builder.Configuration["Jwt:Audience"]
    ?? throw new InvalidOperationException("Jwt:Audience missing.");

builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection("Jwt"));

builder.Services.AddJwtAuthentication(jwtKey, jwtIssuer, jwtAudience);
builder.Services.AddAuthorization();

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 1_000_000_000;
});

builder.Services.Configure<IISServerOptions>(options =>
{
    options.MaxRequestBodySize = 1_000_000_000;
});

var app = builder.Build();

if (readsClientIpFromProxy)
    app.UseForwardedHeaders();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
}

app.UseSecurityHeaders();

var fileProvider = new PhysicalFileProvider(Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"));
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fileProvider });
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = fileProvider,
    // Browsers and proxies check for a newer version, so a deploy is visible at once.
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
});

app.UseCors();
app.UseAuthentication();
app.UseAccountCheck();
app.UseRateLimiter();
app.UseAuthorization();

app.MapControllers();
app.MapHub<EventsHub>("/api/events/signalr");
app.Run();

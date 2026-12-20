using Azure;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.HttpOverrides;
using System.Text.Json.Serialization;
using Microsoft.Extensions.FileProviders;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using DocVersion.Server.Services;
using DocVersion.Server.Security;
using DocVersion.Server.Hubs;
using DocVersion.Server.Models;
using DocVersion.Server.Data;


var builder = WebApplication.CreateBuilder(args);
var keyVaultUrl = builder.Configuration["KeyVaultUrl"];

if (!string.IsNullOrEmpty(keyVaultUrl))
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
else if (!builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException("KeyVaultUrl missing.");
}

var connectionString = builder.Configuration["SqlConnectionString"]
    ?? throw new InvalidOperationException("SqlConnectionString missing.");

var jwtKey = builder.Configuration["Jwt:Key"]
    ?? throw new InvalidOperationException("Jwt:Key missing.");

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(connectionString, sqlOptions =>
    {
        sqlOptions.EnableRetryOnFailure(5, TimeSpan.FromSeconds(10), null);
    }));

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
builder.Services.AddScoped<FileService>();
builder.Services.AddSingleton<BlobStorageService>();
builder.Services.AddHostedService<BinCleanupService>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<PasswordResetMailer>();
builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection("Smtp"));
builder.Services.AddSingleton<IUserIdProvider, NameUserIdProvider>();
builder.Services.AddAuthRateLimiter();

var runsInAppService = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBSITE_INSTANCE_ID"));
if (runsInAppService)
{
    // App Service puts the real client address last, and only the last entry is read, so spoofed ones are ignored.
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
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

if (runsInAppService)
    app.UseForwardedHeaders();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
}

app.UseSecurityHeaders();

var fileProvider = new PhysicalFileProvider(Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"));
app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fileProvider });
app.UseStaticFiles(new StaticFileOptions { FileProvider = fileProvider });

app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapControllers();
app.MapHub<EventsHub>("/api/events/signalr");
app.Run();

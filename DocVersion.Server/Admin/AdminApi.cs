using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DocVersion.Server.Admin;

// A server of its own inside the app, on a port that the internet cannot reach. App Admin uses it.
public sealed class AdminApi(
    IServiceScopeFactory scopeFactory, IConfiguration configuration, ILoggerFactory loggerFactory) : IHostedService
{
    public const int DefaultPort = 8090;
    public const int MinKeyLength = 32;

    private const int MaxBodyBytes = 16 * 1024;

    private WebApplication? _server;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var key = configuration["ADMIN_API_KEY"]?.Trim();
        if (string.IsNullOrEmpty(key))
            return;
        if (key.Length < MinKeyLength)
            throw new InvalidOperationException($"ADMIN_API_KEY must be at least {MinKeyLength} characters.");

        _server = Build(key, configuration.GetValue("ADMIN_API_PORT", DefaultPort));
        await _server.StartAsync(cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_server is null)
            return;

        await _server.StopAsync(cancellationToken);
        await _server.DisposeAsync();
    }

    private WebApplication Build(string key, int port)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = MaxBodyBytes;
            options.ListenAnyIP(port);
        });
        builder.Services.AddRoutingCore();
        builder.Services.AddSingleton(loggerFactory);
        builder.Services.Configure<ConsoleLifetimeOptions>(options => options.SuppressStatusMessages = true);
        builder.Services.AddScoped(_ => scopeFactory.CreateScope());
        builder.Services.AddScoped(services =>
            services.GetRequiredService<IServiceScope>().ServiceProvider.GetRequiredService<AdminService>());

        var server = builder.Build();
        var expectedHash = Hash($"Bearer {key}");

        server.Use(async (context, next) =>
        {
            if (!CryptographicOperations.FixedTimeEquals(Hash(context.Request.Headers.Authorization.ToString()), expectedHash))
            {
                await Error("wrong_key", StatusCodes.Status401Unauthorized).ExecuteAsync(context);
                return;
            }

            await next(context);
        });
        server.UseRouting();
        MapEndpoints(server.MapGroup("/admin/v1"));
        return server;
    }

    private static void MapEndpoints(RouteGroupBuilder api)
    {
        api.MapGet("/status", async (AdminService admin) => Results.Ok(await admin.GetStatusAsync()));

        api.MapPatch("/settings", async (HttpRequest request, AdminService admin) =>
        {
            if (await ReadAsync(request) is not { } changes)
                return Error(AdminService.InvalidError);

            var (settings, error) = await admin.ChangeSettingsAsync(changes);
            return error is null ? Results.Ok(settings) : Error(error);
        });

        api.MapGet("/invites", async (AdminService admin) => Results.Ok(await admin.GetInvitesAsync()));

        api.MapPost("/invites", async (HttpRequest request, AdminService admin) =>
            await ReadAsync(request) is { } body && await admin.CreateInviteAsync(body) is { } created
                ? Results.Ok(created)
                : Error(AdminService.InvalidError));

        api.MapDelete("/invites/{id:guid}", async (Guid id, AdminService admin) =>
        {
            await admin.DeleteInviteAsync(id);
            return Results.NoContent();
        });

        api.MapGet("/accounts", async (AdminService admin) => Results.Ok(await admin.GetAccountsAsync()));

        api.MapDelete("/accounts/{id}", async (string id, AdminService admin) =>
        {
            if (long.TryParse(id, out var accountId))
                await admin.DeleteAccountAsync(accountId);
            return Results.NoContent();
        });
    }

    private static async Task<JsonElement?> ReadAsync(HttpRequest request)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(request.Body, cancellationToken: request.HttpContext.RequestAborted);
            return document.RootElement.Clone();
        }
        catch (Exception ex) when (ex is JsonException or BadHttpRequestException)
        {
            return null;
        }
    }

    private static IResult Error(string error, int statusCode = StatusCodes.Status400BadRequest) =>
        Results.Json(new { error }, statusCode: statusCode);

    private static byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));
}

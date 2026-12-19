using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

internal sealed class LoginHandler(string serverUrl, string email, string password)
    : DelegatingHandler(new HttpClientHandler())
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _loginLock = new(1, 1);
    private string? _token;
    private DateTime _renewAt;
    private DateTime _lastAttempt;

    public async Task<string> GetTokenAsync(CancellationToken ct = default)
    {
        await _loginLock.WaitAsync(ct);
        try
        {
            if (_token != null && DateTime.UtcNow < _renewAt)
                return _token;

            _lastAttempt = DateTime.UtcNow;
            try
            {
                _token = await LoginAsync(ct);
                _renewAt = _lastAttempt + GetLifetime(_token) * 0.8;
            }
            catch when (_token != null)
            {
                _renewAt = _lastAttempt + RetryDelay;
            }

            return _token;
        }
        finally
        {
            _loginLock.Release();
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await GetTokenAsync(ct));
        var response = await base.SendAsync(request, ct);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
            _renewAt = _lastAttempt + RetryDelay;

        return response;
    }

    private async Task<string> LoginAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{serverUrl}/api/login")
        {
            Content = JsonContent.Create(new { Email = email, Password = password })
        };
        using var response = await base.SendAsync(request, ct);

        if (!response.IsSuccessStatusCode)
            throw new Exception("Login failed: " + response.StatusCode);

        var result = await response.Content.ReadFromJsonAsync<LoginResponse>(ct);
        return string.IsNullOrEmpty(result?.Token)
            ? throw new Exception("Login failed: No token received")
            : result.Token;
    }

    private static TimeSpan GetLifetime(string token)
    {
        var payload = token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');

        using var json = JsonDocument.Parse(Convert.FromBase64String(payload));
        return TimeSpan.FromSeconds(
            json.RootElement.GetProperty("exp").GetInt64() - json.RootElement.GetProperty("nbf").GetInt64());
    }

    private sealed record LoginResponse(string? Token);
}

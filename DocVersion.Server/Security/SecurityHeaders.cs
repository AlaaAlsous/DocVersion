namespace DocVersion.Server.Security;

public static class SecurityHeaders
{
    public static IApplicationBuilder UseSecurityHeaders(this WebApplication app)
    {
        // dotnet watch reloads the page through a web socket on another local port.
        var connectSources = app.Environment.IsDevelopment() ? "'self' ws://localhost:* wss://localhost:*" : "'self'";

        var contentSecurityPolicy = string.Join("; ",
            "default-src 'self'",
            "script-src 'self'",
            "style-src 'self' 'unsafe-inline'",
            "img-src 'self' blob: data: https://readme-typing-svg.demolab.com",
            "font-src 'self' data:",
            "media-src 'self' blob:",
            "object-src 'self' blob:",
            "frame-src 'self' blob:",
            "worker-src 'self' blob:",
            $"connect-src {connectSources}",
            "base-uri 'self'",
            "form-action 'self'",
            "frame-ancestors 'none'");

        return app.Use(async (context, next) =>
        {
            var headers = context.Response.Headers;
            headers.ContentSecurityPolicy = contentSecurityPolicy;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            await next(context);
        });
    }
}

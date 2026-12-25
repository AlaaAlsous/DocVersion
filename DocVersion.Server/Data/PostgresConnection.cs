using Npgsql;

namespace DocVersion.Server.Data;

public static class PostgresConnection
{
    public static string FromUrl(string databaseUrl)
    {
        var uri = new Uri(databaseUrl);
        var userInfo = uri.UserInfo.Split(':', 2);

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
            GssEncryptionMode = GssEncryptionMode.Disable
        };

        var sslMode = System.Web.HttpUtility.ParseQueryString(uri.Query)["sslmode"];
        if (!string.IsNullOrWhiteSpace(sslMode))
            builder.SslMode = Enum.Parse<SslMode>(sslMode.Replace("-", ""), ignoreCase: true);

        return builder.ConnectionString;
    }
}

using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace DocVersion.Server.Models;

public class AppSettings
{
    public const int SingleId = 1;

    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; } = SingleId;

    // One of the values in RegistrationMode.
    [MaxLength(10)]
    public required string Registration { get; set; }

    public long StorageBytesPerUser { get; set; }
    public long StorageBytesTotal { get; set; }
}

public static class RegistrationMode
{
    public const string Open = "open";
    public const string Code = "code";
    public const string Closed = "closed";

    public static bool IsValid(string? value) => value is Open or Code or Closed;
}

using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace DocVersion.Server.Models;

[Index(nameof(CodeHash), IsUnique = true)]
public class Invite
{
    public const int MaxNoteLength = 60;

    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public Guid Id { get; set; }

    [MaxLength(32)]
    public required byte[] CodeHash { get; set; }

    [MaxLength(MaxNoteLength)]
    public required string Note { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
}

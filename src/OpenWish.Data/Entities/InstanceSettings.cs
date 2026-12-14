using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace OpenWish.Data.Entities;

/// <summary>Server-wide settings an administrator manages in the operator console. One row, created on first change.</summary>
public class InstanceSettings
{
    public const int SingletonId = 1;

    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; } = SingletonId;

    /// <summary>"Open", "InviteOnly", or "Closed".</summary>
    [MaxLength(32)]
    public string RegistrationMode { get; set; } = "Open";

    public DateTimeOffset UpdatedOn { get; set; } = DateTimeOffset.UtcNow;

    [MaxLength(450)]
    public string? UpdatedByUserId { get; set; }
}
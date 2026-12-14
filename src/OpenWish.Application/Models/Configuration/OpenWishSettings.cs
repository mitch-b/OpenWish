namespace OpenWish.Application.Models.Configuration;

public record OpenWishSettings
{
    public EmailConfigSettings? EmailConfig { get; set; } = null!;
    public OpenAISettings? OpenAI { get; set; } = null!;
    public string? AppVersion { get; set; } = null!;
    public string? BaseUri { get; set; } = null!;
    public string? DefaultCurrency { get; set; }
    public bool OwnDatabaseUpgrades { get; set; }
    public bool EnableDevelopmentLogin { get; set; }
    public IntegrationSettings? Integrations { get; set; }
    public AccountEmailSettings AccountEmails { get; set; } = new();

    /// <summary>Email addresses that always administer this server once confirmed, for example on an existing instance.</summary>
    public List<string> Administrators { get; set; } = [];
}
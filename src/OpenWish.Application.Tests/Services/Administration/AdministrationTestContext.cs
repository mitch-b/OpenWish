using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenWish.Application.Models.Configuration;
using OpenWish.Application.Services;
using OpenWish.Application.Services.Administration;
using OpenWish.Data;
using OpenWish.Data.Entities;
using OpenWish.Shared.Services;

namespace OpenWish.Application.Tests.Services.Administration;

internal sealed class AdministrationTestContext : IDbContextFactory<ApplicationDbContext>
{
    private readonly string _name = Guid.NewGuid().ToString();

    public OpenWishSettings Settings { get; } = new()
    {
        EmailConfig = new EmailConfigSettings { SmtpHost = "smtp.example.test", SmtpPort = 587, SmtpFrom = "wishes@example.test", SmtpPass = "secret" },
        BaseUri = "https://wish.example.test/"
    };

    public RecordingEmailSender Emails { get; } = new();
    public ManualTime Time { get; } = new(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));

    public ApplicationDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(_name).Options);

    public AdministrationService Administration() =>
        new(this, Options.Create(Settings), Emails, new AppVersionService("9.9.9-test"), NullLogger<AdministrationService>.Instance, Time);

    public RegistrationPolicyService Registration() =>
        new(this, Options.Create(Settings), NullLogger<RegistrationPolicyService>.Instance);

    public async Task<ApplicationUser> AddUserAsync(string id, string email, bool confirmed = true, string? userName = null)
    {
        await using var context = CreateDbContext();
        var user = new ApplicationUser
        {
            Id = id,
            UserName = userName ?? email,
            NormalizedUserName = (userName ?? email).ToUpperInvariant(),
            Email = email,
            NormalizedEmail = email.ToUpperInvariant(),
            EmailConfirmed = confirmed
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user;
    }

    public async Task GrantRoleAsync(string userId)
    {
        await using var context = CreateDbContext();
        var role = await context.Roles.FirstOrDefaultAsync(candidate => candidate.NormalizedName == "ADMINISTRATOR");
        if (role is null)
        {
            role = new IdentityRole(OpenWishAuthorization.AdministratorRole) { NormalizedName = "ADMINISTRATOR" };
            context.Roles.Add(role);
        }

        context.UserRoles.Add(new IdentityUserRole<string> { UserId = userId, RoleId = role.Id });
        await context.SaveChangesAsync();
    }

    internal sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal sealed class RecordingEmailSender : IAppEmailSender
    {
        public List<string> TestEmails { get; } = [];
        public bool Accept { get; set; } = true;

        public Task<bool> SendOperatorTestEmailAsync(string toEmail, string? serverAddress)
        {
            TestEmails.Add(toEmail);
            return Task.FromResult(Accept);
        }

        public Task SendConfirmationLinkAsync(string toEmail, string confirmationLink) => Task.CompletedTask;
        public Task SendPasswordResetCodeAsync(string toEmail, string resetCode) => Task.CompletedTask;
        public Task SendPasswordResetLinkAsync(string toEmail, string resetLink) => Task.CompletedTask;
        public Task SendFriendInviteEmailAsync(string toEmail, string inviterName, string inviteLink) => Task.CompletedTask;
        public Task SendEventInviteEmailAsync(string toEmail, string inviterName, string eventName, string inviteLink) => Task.CompletedTask;
        public Task SendGuestEventAccessEmailAsync(string toEmail, string eventName, string accessLink, bool matchReady = false,
            string? accountLink = null, string? inviterName = null) => Task.CompletedTask;
        public Task SendGiftExchangeDrawnEmailAsync(string toEmail, string eventName, string? recipientName, string eventLink) => Task.CompletedTask;
        public Task SendGiftExchangeResetEmailAsync(string toEmail, string eventName, string eventLink) => Task.CompletedTask;
        public Task SendEmailAsync(string toEmail, string subject, string message) => Task.CompletedTask;
        public Task SendRegistrationNeedsInvitationAsync(string toEmail, string signInLink) => Task.CompletedTask;
    }
}
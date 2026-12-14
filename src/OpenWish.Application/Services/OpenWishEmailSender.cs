using System.Net.Mail;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using FluentEmail.Core;
using FluentEmail.Core.Interfaces;
using FluentEmail.Core.Models;
using Microsoft.Extensions.Logging;
using OpenWish.Shared.Localization;

namespace OpenWish.Application.Services;

/// <summary>
/// Handles sending emails for account confirmation, password reset, and friend invitations.
/// </summary>
public class OpenWishEmailSender(ILogger<OpenWishEmailSender> logger, IFluentEmailFactory emailFactory) : IAppEmailSender
{
    private readonly ILogger _logger = logger;
    private readonly IFluentEmailFactory _emailFactory = emailFactory;
    private static readonly HtmlEncoder _htmlEncoder = HtmlEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.Cyrillic, UnicodeRanges.GeneralPunctuation);

    public Task SendConfirmationLinkAsync(string toEmail, string confirmationLink) =>
        SendEmailAsync(toEmail, UiText.Get("Email.ConfirmSubject"),
            BuildEmail(
                preheader: UiText.Get("Email.ConfirmPreview"),
                title: UiText.Get("Email.ConfirmSubject"),
                bodyHtml: Paragraph(UiText.Get("Email.ConfirmBody")),
                actionText: UiText.Get("Email.ConfirmAction"),
                actionUrl: confirmationLink,
                footnoteHtml: UiText.Get("Email.ConfirmFootnote")));

    public Task SendPasswordResetCodeAsync(string toEmail, string resetCode) =>
        SendEmailAsync(toEmail, UiText.Get("Email.PasswordResetSubject"),
            BuildEmail(
                preheader: UiText.Get("Email.PasswordResetCodePreview"),
                title: UiText.Get("Email.PasswordResetSubject"),
                bodyHtml: Paragraph(UiText.Get("Email.PasswordResetCodeBody")) + Highlight(UiText.Get("Email.PasswordResetCodeLabel"), Encode(resetCode)),
                footnoteHtml: UiText.Get("Email.PasswordResetFootnote")));

    public Task SendPasswordResetLinkAsync(string toEmail, string resetLink) =>
        SendEmailAsync(toEmail, UiText.Get("Email.PasswordResetSubject"),
            BuildEmail(
                preheader: UiText.Get("Email.PasswordResetPreview"),
                title: UiText.Get("Email.PasswordResetSubject"),
                bodyHtml: Paragraph(UiText.Get("Email.PasswordResetBody")),
                actionText: UiText.Get("Email.PasswordResetAction"),
                actionUrl: resetLink,
                footnoteHtml: UiText.Get("Email.PasswordResetFootnote")));

    /// <summary>
    /// Sends a friend invitation email to a non-registered user.
    /// </summary>
    /// <param name="toEmail">Recipient email address</param>
    /// <param name="inviterName">Name of the user sending the invite</param>
    /// <param name="inviteLink">Registration or invitation link</param>
    /// <returns></returns>
    public async Task SendFriendInviteEmailAsync(string toEmail, string inviterName, string inviteLink)
    {
        _logger.LogInformation("Sending friend invite email.");
        var safeInviterName = Encode(inviterName);
        var subject = UiText.Get("Email.FriendInviteSubject", SanitizeSubject(inviterName));
        var body = BuildEmail(
            preheader: UiText.Get("Email.FriendInvitePreview", inviterName),
            title: UiText.Get("Email.FriendInviteTitle", safeInviterName),
            bodyHtml: Paragraph(UiText.Get("Email.FriendInviteBody", safeInviterName)),
            actionText: UiText.Get("Email.FriendInviteAction"),
            actionUrl: inviteLink,
            footnoteHtml: UiText.Get("Email.FriendInviteFootnote"));
        try
        {
            if (!await TrySendEmailAsync(toEmail, subject, body))
            {
                throw new HttpRequestException("Friend invitation email could not be delivered.");
            }
        }
        catch (SmtpException ex)
        {
            throw new HttpRequestException("Friend invitation email could not be delivered.", ex);
        }
    }

    /// <summary>
    /// Sends an event invitation email.
    /// </summary>
    /// <param name="toEmail">Recipient email address</param>
    /// <param name="inviterName">Name of the user sending the invite</param>
    /// <param name="eventName">Name of the event</param>
    /// <param name="inviteLink">Event invitation link</param>
    /// <returns></returns>
    public Task SendEventInviteEmailAsync(string toEmail, string inviterName, string eventName, string inviteLink)
    {
        _logger.LogInformation("Sending event invite email for event {EventName}", eventName);
        var subject = UiText.Get("Email.EventInviteSubject", SanitizeSubject(inviterName), SanitizeSubject(eventName));
        var body = BuildEmail(
            preheader: UiText.Get("Email.EventInvitePreview", inviterName, eventName),
            eyebrow: UiText.Get("Email.EventInviteLabel"),
            title: Encode(eventName),
            bodyHtml: Paragraph(UiText.Get("Email.EventInviteBody", Encode(inviterName), Encode(eventName))),
            actionText: UiText.Get("Email.EventInviteAction"),
            actionUrl: inviteLink,
            footnoteHtml: UiText.Get("Email.EventInviteFootnote"));
        return SendEmailAsync(toEmail, subject, body);
    }

    /// <summary>
    /// Sends a gift exchange name drawn email notification.
    /// </summary>
    /// <param name="toEmail">Recipient email address</param>
    /// <param name="eventName">Name of the event</param>
    /// <param name="recipientName">Name of the person they're buying for, or null to preserve the gift-box reveal</param>
    /// <param name="eventLink">Link to event details</param>
    /// <returns></returns>
    public Task SendGiftExchangeDrawnEmailAsync(string toEmail, string eventName, string? recipientName, string eventLink)
    {
        _logger.LogInformation("Sending gift exchange drawn email for event {EventName}", eventName);
        if (recipientName is null)
        {
            return SendEmailAsync(toEmail, UiText.Get("Email.DrawRevealSubject", SanitizeSubject(eventName)),
                BuildEmail(
                    preheader: UiText.Get("Email.DrawPreview", eventName),
                    eyebrow: UiText.Get("Email.DrawLabel"),
                    title: UiText.Get("Email.DrawTitle"),
                    bodyHtml: Paragraph(UiText.Get("Email.DrawBody", Encode(eventName))) +
                        Paragraph(UiText.Get("Email.DrawRevealBody")),
                    actionText: UiText.Get("Email.DrawRevealAction"),
                    actionUrl: eventLink,
                    footnoteHtml: UiText.Get("Email.DrawRevealFootnote")));
        }

        var subject = UiText.Get("Email.DrawSubject", SanitizeSubject(eventName));
        var safeRecipientName = Encode(recipientName);
        var body = BuildEmail(
            preheader: UiText.Get("Email.DrawPreview", eventName),
            eyebrow: UiText.Get("Email.DrawLabel"),
            title: UiText.Get("Email.DrawTitle"),
            bodyHtml: Paragraph(UiText.Get("Email.DrawBody", Encode(eventName))) +
                Highlight(UiText.Get("Email.DrawRecipientLabel"), safeRecipientName),
            actionText: UiText.Get("Email.DrawAction"),
            actionUrl: eventLink,
            footnoteHtml: UiText.Get("Email.DrawFootnote", safeRecipientName));
        return SendEmailAsync(toEmail, subject, body);
    }

    public async Task SendGuestEventAccessEmailAsync(string toEmail, string eventName, string accessLink, bool matchReady = false,
        string? accountLink = null, string? inviterName = null)
    {
        var offersChoice = !matchReady && accountLink is not null;
        var subject = matchReady
            ? UiText.Get("Email.GuestDrawSubject", SanitizeSubject(eventName))
            : inviterName is null
                ? UiText.Get("Email.GuestInviteSubject", SanitizeSubject(eventName))
                : UiText.Get("Email.EventInviteSubject", SanitizeSubject(inviterName), SanitizeSubject(eventName));
        var introduction = matchReady
            ? Paragraph(UiText.Get("Email.GuestDrawBody", Encode(eventName)))
            : offersChoice
                ? Paragraph(inviterName is null
                      ? UiText.Get("Email.GuestInviteBody", Encode(eventName))
                      : UiText.Get("Email.GuestNamedInviteBody", Encode(inviterName), Encode(eventName))) +
                  Paragraph(UiText.Get("Email.GuestChoiceBody"))
                : Paragraph(UiText.Get("Email.GuestOnlyBody", Encode(eventName)));
        var privacyNote = UiText.Get("Email.GuestLinksPrivacy");
        var body = offersChoice
            ? BuildEmail(
                preheader: UiText.Get("Email.GuestChoicePreview", eventName),
                eyebrow: UiText.Get("Email.EventInviteLabel"),
                title: Encode(eventName),
                bodyHtml: introduction,
                actionText: UiText.Get("Email.GuestJoinAction"),
                actionUrl: accountLink,
                secondaryLeadHtml: UiText.Get("Email.GuestChoiceLead"),
                secondaryActionText: UiText.Get("Email.GuestContinueAction"),
                secondaryActionUrl: accessLink,
                footnoteHtml: privacyNote)
            : BuildEmail(
                preheader: matchReady ? UiText.Get("Email.GuestDrawPreview", eventName) : UiText.Get("Email.GuestInvitePreview", eventName),
                eyebrow: matchReady ? UiText.Get("Email.DrawLabel") : UiText.Get("Email.GuestInviteLabel"),
                title: Encode(eventName),
                bodyHtml: introduction,
                actionText: matchReady ? UiText.Get("Email.GuestDrawAction") : UiText.Get("Email.GuestInviteAction"),
                actionUrl: accessLink,
                footnoteHtml: UiText.Get("Email.GuestLinkPrivacy"));
        try
        {
            if (!await TrySendEmailAsync(toEmail, subject, body))
            {
                throw new HttpRequestException("Guest access email could not be delivered. Resend access from the event.");
            }
        }
        catch (SmtpException ex)
        {
            throw new HttpRequestException("Guest access email could not be delivered. Resend access from the event.", ex);
        }
    }

    /// <summary>
    /// Sends a gift exchange reset/cancelled email notification.
    /// </summary>
    /// <param name="toEmail">Recipient email address</param>
    /// <param name="eventName">Name of the event</param>
    /// <param name="eventLink">Link to event details</param>
    /// <returns></returns>
    public Task SendGiftExchangeResetEmailAsync(string toEmail, string eventName, string eventLink)
    {
        _logger.LogInformation("Sending gift exchange reset email for event {EventName}", eventName);
        var subject = UiText.Get("Email.ResetDrawSubject", SanitizeSubject(eventName));
        var body = BuildEmail(
            preheader: UiText.Get("Email.ResetDrawPreview", eventName),
            eyebrow: UiText.Get("Email.ResetDrawLabel"),
            title: Encode(eventName),
            bodyHtml: Paragraph(UiText.Get("Email.ResetDrawBody", Encode(eventName))) +
                Paragraph(UiText.Get("Email.ResetDrawExplanation")),
            actionText: UiText.Get("Email.ViewEventAction"),
            actionUrl: eventLink);
        return SendEmailAsync(toEmail, subject, body);
    }

    public async Task SendEmailAsync(string toEmail, string subject, string message)
    {
        await TrySendEmailAsync(toEmail, subject, message);
    }

    public Task SendRegistrationNeedsInvitationAsync(string toEmail, string signInLink) =>
        SendEmailAsync(toEmail, UiText.Get("Email.InvitationNeededSubject"),
            BuildEmail(
                preheader: UiText.Get("Email.InvitationNeededPreview"),
                title: UiText.Get("Email.InvitationNeededSubject"),
                bodyHtml: Paragraph(UiText.Get("Email.InvitationNeededBody")) +
                    Paragraph(UiText.Get("Email.InvitationNeededNext")),
                actionText: UiText.Get("Email.InvitationNeededAction"),
                actionUrl: signInLink,
                footnoteHtml: UiText.Get("Email.ConfirmFootnote")));

    public Task<bool> SendOperatorTestEmailAsync(string toEmail, string? serverAddress)
    {
        var body = Paragraph(UiText.Get("Email.OperatorTestBody"));
        if (!string.IsNullOrWhiteSpace(serverAddress))
        {
            body += Highlight(UiText.Get("Email.OperatorTestServer"), Encode(serverAddress));
        }

        return TrySendEmailAsync(toEmail, UiText.Get("Email.OperatorTestSubject"),
            BuildEmail(
                preheader: UiText.Get("Email.OperatorTestPreview"),
                title: UiText.Get("Email.OperatorTestSubject"),
                bodyHtml: body,
                footnoteHtml: UiText.Get("Email.OperatorTestFootnote")));
    }

    private async Task<bool> TrySendEmailAsync(string toEmail, string subject, string message)
    {
        SendResponse response;
        try
        {
            response = await _emailFactory
                .Create()
                .To(toEmail)
                .Subject(subject)
                .Body(message, true)
                .SendAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Email is a best-effort side effect; an unconfigured or failing sender must not fail the request.
            _logger.LogWarning(ex, "Email delivery failed.");
            return false;
        }

        if (!response.Successful)
        {
            _logger.LogError("Email delivery failed.");
            return false;
        }

        _logger.LogInformation("Email queued successfully.");
        return true;
    }

    private const string FontStack = "Manrope, 'Segoe UI', -apple-system, BlinkMacSystemFont, Roboto, Helvetica, Arial, sans-serif";

    private static string Paragraph(string html) =>
        $"<p style=\"margin:0 0 16px;font-size:16px;line-height:1.6;color:#1c2033;\">{html}</p>";

    private static string Highlight(string label, string valueHtml) =>
        "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"margin:4px 0 20px;\"><tr>" +
        "<td style=\"background-color:#eeecff;border-radius:12px;padding:16px 18px;\">" +
        $"<p style=\"margin:0 0 4px;font-size:13px;font-weight:700;color:#5c6475;\">{Encode(label)}</p>" +
        $"<p style=\"margin:0;font-size:20px;font-weight:700;line-height:1.3;color:#1c2033;\">{valueHtml}</p>" +
        "</td></tr></table>";

    /// <summary>
    /// Builds a responsive, inline-styled email that mirrors the OpenWish page layout.
    /// Text arguments other than <paramref name="preheader"/>, <paramref name="actionText"/>,
    /// and <paramref name="actionUrl"/> must already be HTML-encoded.
    /// </summary>
    internal static string BuildEmail(
        string preheader,
        string title,
        string bodyHtml,
        string? eyebrow = null,
        string? actionText = null,
        string? actionUrl = null,
        string? footnoteHtml = null,
        string? secondaryActionText = null,
        string? secondaryActionUrl = null,
        string? secondaryLeadHtml = null)
    {
        var eyebrowHtml = eyebrow is null
            ? string.Empty
            : $"<p style=\"margin:0 0 6px;font-size:14px;font-weight:700;color:#5b4dcc;\">{Encode(eyebrow)}</p>";
        var actionHtml = actionText is null || actionUrl is null
            ? string.Empty
            : "<table role=\"presentation\" class=\"ow-button\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"margin:8px 0 8px;\"><tr>" +
              "<td align=\"center\" style=\"border-radius:12px;background-color:#5b4dcc;\">" +
              $"<a href=\"{Encode(actionUrl)}\" style=\"display:inline-block;padding:14px 24px;font-family:{FontStack};font-size:16px;font-weight:700;line-height:1.2;color:#ffffff;text-decoration:none;border-radius:12px;\">{Encode(actionText)}</a>" +
              "</td></tr></table>" +
              $"<p style=\"margin:12px 0 0;font-size:13px;line-height:1.5;color:#5c6475;word-break:break-all;\">{Encode(UiText.Get("Email.ButtonFallback"))}<br><a href=\"{Encode(actionUrl)}\" style=\"color:#5749c5;\">{Encode(actionUrl)}</a></p>";
        var secondaryHtml = secondaryActionText is null || secondaryActionUrl is null
            ? string.Empty
            : (secondaryLeadHtml is null
                  ? string.Empty
                  : $"<p style=\"margin:20px 0 8px;font-size:15px;line-height:1.55;color:#5c6475;\">{secondaryLeadHtml}</p>") +
              "<table role=\"presentation\" class=\"ow-button\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"margin:4px 0 8px;\"><tr>" +
              "<td align=\"center\" style=\"border-radius:12px;border:2px solid #5b4dcc;background-color:#ffffff;\">" +
              $"<a href=\"{Encode(secondaryActionUrl)}\" style=\"display:inline-block;padding:12px 22px;font-family:{FontStack};font-size:16px;font-weight:700;line-height:1.2;color:#4b3fb8;text-decoration:none;border-radius:12px;\">{Encode(secondaryActionText)}</a>" +
              "</td></tr></table>";
        var footnote = footnoteHtml is null
            ? string.Empty
            : $"<p style=\"margin:20px 0 0;padding-top:16px;border-top:1px solid #e1e3eb;font-size:14px;line-height:1.55;color:#5c6475;\">{footnoteHtml}</p>";

        return $"<!DOCTYPE html><html lang=\"{UiText.Language}\"><head><meta charset=\"utf-8\">" +
            "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
            "<meta name=\"color-scheme\" content=\"light\"><meta name=\"supported-color-schemes\" content=\"light\">" +
            $"<title>{title}</title>" +
            "<style>@media only screen and (max-width:600px){.ow-shell{padding:16px 8px !important}.ow-card{padding:24px 20px !important}" +
            ".ow-title{font-size:24px !important}.ow-button,.ow-button td,.ow-button a{width:100% !important;display:block !important;box-sizing:border-box}}</style>" +
            "</head>" +
            $"<body style=\"margin:0;padding:0;background-color:#f7f7fb;font-family:{FontStack};color:#1c2033;-webkit-text-size-adjust:100%;\">" +
            $"<div style=\"display:none;max-height:0;overflow:hidden;opacity:0;\">{Encode(preheader)}</div>" +
            "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"background-color:#f7f7fb;\"><tr>" +
            "<td class=\"ow-shell\" align=\"center\" style=\"padding:32px 16px;\">" +
            "<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"max-width:560px;\">" +
            "<tr><td style=\"padding:0 4px 16px;\">" +
            $"<span style=\"display:inline-block;width:12px;height:12px;border-radius:4px;background-color:#5b4dcc;margin-right:8px;vertical-align:middle;\"></span><span style=\"font-size:18px;font-weight:800;color:#1c2033;vertical-align:middle;\">OpenWish</span>" +
            "</td></tr>" +
            "<tr><td class=\"ow-card\" style=\"background-color:#ffffff;border:1px solid #e1e3eb;border-radius:16px;padding:32px;\">" +
            eyebrowHtml +
            $"<h1 class=\"ow-title\" style=\"margin:0 0 16px;font-size:28px;font-weight:700;line-height:1.2;color:#1c2033;\">{title}</h1>" +
            bodyHtml +
            actionHtml +
            secondaryHtml +
            footnote +
            "</td></tr>" +
            $"<tr><td align=\"center\" style=\"padding:16px 8px 0;font-size:12px;line-height:1.5;color:#5c6475;\">{Encode(UiText.Get("Email.Footer"))}</td></tr>" +
            "</table></td></tr></table></body></html>";
    }

    private static string Encode(string value) => _htmlEncoder.Encode(value);

    private static string SanitizeSubject(string value) =>
        value.Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal);
}
using System.Net.Mail;
using System.Text;
using FluentEmail.Core;
using FluentEmail.Core.Interfaces;
using FluentEmail.Core.Models;

namespace OpenWish.Web.Services;

/// <summary>Sends OpenWish email with a deadline that covers the SMTP operation itself.</summary>
public sealed class SmtpEmailSender(
    Func<SmtpClient> createClient,
    CancellationToken applicationStopping,
    TimeSpan deliveryTimeout) : ISender
{
    public SendResponse Send(IFluentEmail email, CancellationToken? token = null) =>
        SendAsync(email, token).GetAwaiter().GetResult();

    public async Task<SendResponse> SendAsync(IFluentEmail email, CancellationToken? token = null)
    {
        var cancellationToken = token.GetValueOrDefault();
        using var delivery = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, applicationStopping);
        delivery.CancelAfter(deliveryTimeout);

        var data = email.Data;
        using var message = new MailMessage
        {
            From = new MailAddress(data.FromAddress.EmailAddress, data.FromAddress.Name),
            Subject = data.Subject,
            Body = data.Body,
            IsBodyHtml = data.IsHtml,
            BodyEncoding = Encoding.UTF8
        };
        foreach (var recipient in data.ToAddresses)
        {
            message.To.Add(new MailAddress(recipient.EmailAddress, recipient.Name));
        }

        using var client = createClient();
        try
        {
            await client.SendMailAsync(message, delivery.Token).ConfigureAwait(false);
            return new SendResponse();
        }
        catch (OperationCanceledException ex) when (delivery.IsCancellationRequested &&
            !cancellationToken.IsCancellationRequested && !applicationStopping.IsCancellationRequested)
        {
            throw new TimeoutException("SMTP delivery did not finish before its deadline.", ex);
        }
    }
}
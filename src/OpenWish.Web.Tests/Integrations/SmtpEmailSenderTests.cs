using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using FluentEmail.Core;
using OpenWish.Web.Services;
using Xunit;

namespace OpenWish.Web.Tests.Integrations;

public sealed class SmtpEmailSenderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationClosesTheActiveSmtpConnection(bool stopApplication)
    {
        using var testTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var applicationStopping = new CancellationTokenSource();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var sender = new SmtpEmailSender(() => new SmtpClient(IPAddress.Loopback.ToString(), port),
            applicationStopping.Token, stopApplication ? TimeSpan.FromMinutes(1) : TimeSpan.FromSeconds(2));
        var email = new Email(null!, sender, "sender@example.test")
            .To("recipient@example.test")
            .Subject("Delivery cancellation test")
            .Body("Test message");

        // Leave the server greeting pending so the SMTP send stays in progress.
        var delivery = email.SendAsync(testTimeout.Token);
        using var connection = await listener.AcceptTcpClientAsync(testTimeout.Token);
        Assert.False(delivery.IsCompleted);
        if (stopApplication)
        {
            applicationStopping.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => delivery.WaitAsync(testTimeout.Token));
            Assert.True(delivery.IsCanceled);
        }
        else
        {
            await Assert.ThrowsAsync<TimeoutException>(() => delivery.WaitAsync(testTimeout.Token));
        }

        try
        {
            Assert.Equal(0, await connection.Client.ReceiveAsync(new byte[1], SocketFlags.None, testTimeout.Token));
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
        {
            // Cancellation may abort the connection with a TCP reset.
        }
        Assert.False(testTimeout.IsCancellationRequested);
    }
}
using Microsoft.Extensions.DependencyInjection;
using OpenWish.Web.Services;
using Xunit;

namespace OpenWish.Web.Tests.Integrations;

public static class AccountEmailDelivery
{
    public static async Task WaitForAccountEmailsAsync(this IServiceProvider services)
    {
        var outbox = services.GetRequiredService<AccountEmailOutbox>();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (outbox.PendingCount > 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "Account emails were not sent in time.");
            await Task.Delay(10);
        }
    }
}
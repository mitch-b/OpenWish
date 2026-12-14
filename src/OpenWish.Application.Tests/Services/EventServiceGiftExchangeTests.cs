using OpenWish.Application.Services;
using OpenWish.Data.Entities;
using OpenWish.Shared.Models;
using Xunit;

namespace OpenWish.Application.Tests.Services;

public class EventServiceGiftExchangeTests
{
    [Theory]
    [InlineData("Pending", false, false)]
    [InlineData("Rejected", false, false)]
    [InlineData("Accepted", false, false)]
    [InlineData("Accepted", true, true)]
    public void IsEligibleGiftExchangeParticipant_RequiresAcceptedState(
        string status,
        bool isAccepted,
        bool expected)
    {
        var participant = new EventUser
        {
            Event = null!,
            Status = status,
            IsAccepted = isAccepted
        };

        var result = GiftExchangeService.IsEligibleGiftExchangeParticipant(participant);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void IsEligibleGiftExchangeParticipant_ExcludesDeletedParticipant()
    {
        var participant = new EventUser
        {
            Event = null!,
            Status = "Accepted",
            IsAccepted = true,
            Deleted = true
        };

        var result = GiftExchangeService.IsEligibleGiftExchangeParticipant(participant);

        Assert.False(result);
    }

    [Fact]
    public void PairingRulesMatch_RecognizesAnEquivalentRetry()
    {
        var existingRule = new CustomPairingRule
        {
            SourceUserId = "source",
            TargetInviteeEmail = "guest@example.com",
            RuleType = "Exclusion",
            RuleDescription = "Cannot be matched together",
            Event = null!
        };
        var requestedRule = new CustomPairingRuleModel
        {
            SourceUserId = "source",
            TargetInviteeEmail = "GUEST@example.com",
            RuleType = "exclusion"
        };

        Assert.True(GiftExchangeService.PairingRulesMatch(existingRule, requestedRule));
    }

    [Fact]
    public void PairingRulesMatch_PreservesRuleDirection()
    {
        var existingRule = new CustomPairingRule
        {
            SourceUserId = "source",
            TargetUserId = "target",
            RuleType = "Exclusion",
            RuleDescription = "Cannot be matched together",
            Event = null!
        };
        var requestedRule = new CustomPairingRuleModel
        {
            SourceUserId = "target",
            TargetUserId = "source",
            RuleType = "Exclusion"
        };

        Assert.False(GiftExchangeService.PairingRulesMatch(existingRule, requestedRule));
    }

    [Theory]
    [InlineData("Accepted", true, "Accepted", true, true)]
    [InlineData("Accepted", false, "Accepted", true, false)]
    [InlineData("Pending", false, "Accepted", true, false)]
    [InlineData("Rejected", false, "Rejected", false, true)]
    [InlineData("Rejected", true, "Rejected", false, false)]
    public void IsInvitationInState_RequiresMatchingStatusAndAcceptance(
        string currentStatus,
        bool currentAcceptance,
        string expectedStatus,
        bool expectedAcceptance,
        bool expected)
    {
        var invitation = new EventUser
        {
            Event = null!,
            Status = currentStatus,
            IsAccepted = currentAcceptance
        };

        Assert.Equal(
            expected,
            EventInvitationService.IsInvitationInState(invitation, expectedStatus, expectedAcceptance));
    }
}
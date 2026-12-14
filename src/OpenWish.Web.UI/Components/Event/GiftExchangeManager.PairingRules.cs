using Microsoft.Extensions.Logging;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;

namespace OpenWish.Web.UI.Components.Event;

public partial class GiftExchangeManager
{
    private async Task LoadPairingRules()
    {
        if (Event?.PublicId == null)
        {
            return;
        }

        _loadingPairingRules = true;
        _pairingRulesLoadError = null;
        try
        {
            var rules = await GiftExchangeService.GetPairingRulesByPublicIdAsync(Event.PublicId, CurrentUserId);
            _pairingRules = rules.ToList();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to load pairing rules for event {EventPublicId}", Event.PublicId);
            _pairingRulesLoadError = UiText.Get("Web.WeCouldntLoadPairingRulesTryAgain");
        }
        finally
        {
            _loadingPairingRules = false;
        }
    }

    private async Task AddRule()
    {
        if (_updatingPairingRules)
        {
            return;
        }

        _pairingRuleError = null;
        _pairingRuleMessage = null;

        if (Event?.PublicId == null || string.IsNullOrEmpty(_newRuleSourceKey) || string.IsNullOrEmpty(_newRuleTargetKey))
        {
            return;
        }

        if (string.Equals(_newRuleSourceKey, _newRuleTargetKey, StringComparison.Ordinal))
        {
            _pairingRuleError = UiText.Get("Web.SelectTwoDifferentParticipantsForAnExclusion");
            return;
        }

        var source = FindParticipant(_newRuleSourceKey);
        var target = FindParticipant(_newRuleTargetKey);

        if (source is null || target is null)
        {
            _pairingRuleError = UiText.Get("Web.SelectedParticipantsAreNoLongerAvailable");
            return;
        }

        var newRule = new CustomPairingRuleModel
        {
            SourceUserId = source.UserId,
            SourceInviteeEmail = source.IsEmailOnly ? source.Email : null,
            TargetUserId = target.UserId,
            TargetInviteeEmail = target.IsEmailOnly ? target.Email : null,
            RuleType = "Exclusion",
            RuleDescription = "Cannot be matched together"
        };

        _updatingPairingRules = true;
        try
        {
            await GiftExchangeService.AddPairingRuleByPublicIdAsync(Event.PublicId, newRule, CurrentUserId);
            _newRuleSourceKey = null;
            _newRuleTargetKey = null;
            _showAddRule = false;
            await RefreshPairingRulesAfterMutationAsync(UiText.Get("Web.ExclusionRuleAdded"));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to add a pairing rule for event {EventPublicId}", Event.PublicId);
            await ReconcilePairingRuleAddAsync(
                newRule,
                UiText.Get("Web.ExclusionRuleAdded"),
                UiText.Get("Web.ExclusionAddFailed"));
        }
        finally
        {
            _updatingPairingRules = false;
        }
    }

    private CustomPairingRuleModel? FindReciprocalRule(CustomPairingRuleModel rule) =>
        _pairingRules.FirstOrDefault(other =>
            other.PublicId != rule.PublicId &&
            ParticipantsMatch(rule, other) &&
            string.Equals(other.RuleType, rule.RuleType, StringComparison.OrdinalIgnoreCase));

    private bool IsBidirectional(CustomPairingRuleModel rule) => FindReciprocalRule(rule) != null;

    private async Task EnsureBidirectionalRuleAsync(CustomPairingRuleModel rule)
    {
        if (Event?.PublicId == null ||
            _updatingPairingRules ||
            string.IsNullOrEmpty(CurrentUserId) ||
            IsBidirectional(rule) ||
            (!HasParticipantData(rule.SourceUserId, rule.SourceInviteeEmail)) ||
            (!HasParticipantData(rule.TargetUserId, rule.TargetInviteeEmail)))
        {
            return;
        }

        var reciprocalRule = new CustomPairingRuleModel
        {
            SourceUserId = rule.TargetUserId,
            SourceInviteeEmail = rule.TargetInviteeEmail,
            TargetUserId = rule.SourceUserId,
            TargetInviteeEmail = rule.SourceInviteeEmail,
            RuleType = rule.RuleType,
            RuleDescription = string.IsNullOrWhiteSpace(rule.RuleDescription)
                ? "Cannot be matched together"
                : rule.RuleDescription
        };

        _pairingRuleError = null;
        _pairingRuleMessage = null;
        _updatingPairingRules = true;
        _updatingRuleId = rule.PublicId;
        _updatingRuleAction = PairingRuleAction.Toggle;
        try
        {
            await GiftExchangeService.AddPairingRuleByPublicIdAsync(Event.PublicId, reciprocalRule, CurrentUserId);
            await RefreshPairingRulesAfterMutationAsync(UiText.Get("Web.ExclusionNowAppliesBothWays"));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to make pairing rule {PairingRulePublicId} bidirectional", rule.PublicId);
            await ReconcilePairingRuleAddAsync(
                reciprocalRule,
                UiText.Get("Web.ExclusionNowAppliesBothWays"),
                UiText.Get("Web.TheExclusionRuleCouldntBeUpdatedTryAgain"));
        }
        finally
        {
            _updatingPairingRules = false;
            _updatingRuleId = null;
            _updatingRuleAction = null;
        }
    }

    private async Task ToggleBidirectionalRuleAsync(CustomPairingRuleModel rule)
    {
        if (Event?.PublicId == null ||
            _updatingPairingRules ||
            string.IsNullOrEmpty(CurrentUserId) ||
            !HasParticipantData(rule.SourceUserId, rule.SourceInviteeEmail) ||
            !HasParticipantData(rule.TargetUserId, rule.TargetInviteeEmail))
        {
            return;
        }

        var reciprocalRule = FindReciprocalRule(rule);
        if (reciprocalRule is null)
        {
            await EnsureBidirectionalRuleAsync(rule);
            return;
        }

        _pairingRuleError = null;
        _pairingRuleMessage = null;
        _updatingPairingRules = true;
        _updatingRuleId = rule.PublicId;
        _updatingRuleAction = PairingRuleAction.Toggle;
        try
        {
            var removed = await GiftExchangeService.RemovePairingRuleByPublicIdAsync(reciprocalRule.PublicId, CurrentUserId);
            if (!removed)
            {
                _pairingRuleError = UiText.Get("Web.TheExclusionRuleIsNoLongerAvailableReloadTheRulesAndTry");
                return;
            }

            await RefreshPairingRulesAfterMutationAsync(UiText.Get("Web.ExclusionNowAppliesOneWay"));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to update pairing rule {PairingRulePublicId}", rule.PublicId);
            _pairingRuleError = UiText.Get("Web.TheExclusionRuleCouldntBeUpdatedTryAgain");
        }
        finally
        {
            _updatingPairingRules = false;
            _updatingRuleId = null;
            _updatingRuleAction = null;
        }
    }

    private async Task RemoveRule(string ruleId)
    {
        if (_updatingPairingRules)
        {
            return;
        }

        _pairingRuleError = null;
        _pairingRuleMessage = null;
        _updatingPairingRules = true;
        _updatingRuleId = ruleId;
        _updatingRuleAction = PairingRuleAction.Remove;
        try
        {
            var removed = await GiftExchangeService.RemovePairingRuleByPublicIdAsync(ruleId, CurrentUserId);
            if (!removed)
            {
                _pairingRuleError = UiText.Get("Web.TheExclusionRuleIsNoLongerAvailableReloadTheRulesAndTry");
                return;
            }

            await RefreshPairingRulesAfterMutationAsync(UiText.Get("Web.ExclusionRuleRemoved"));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to remove pairing rule {PairingRulePublicId}", ruleId);
            _pairingRuleError = UiText.Get("Web.TheExclusionRuleCouldntBeRemovedTryAgain");
        }
        finally
        {
            _updatingPairingRules = false;
            _updatingRuleId = null;
            _updatingRuleAction = null;
        }
    }
}
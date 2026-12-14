using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;

namespace OpenWish.Web.UI.Components.Event;

public partial class GiftExchangeManager
{
    [Parameter] public EventModel? Event { get; set; }
    [Parameter] public string CurrentUserId { get; set; } = string.Empty;
    [Parameter] public EventCallback OnNamesDrawn { get; set; }

    private List<CustomPairingRuleModel> _pairingRules = new();
    private readonly List<ParticipantOption> _participants = new();
    private bool _drawing = false;
    private bool _resetting = false;
    private bool _showAddRule = false;
    private bool _showResetConfirm = false;
    private bool _showDrawConfirm = false;
    private bool _focusDrawConfirm;
    private bool _focusResetConfirm;
    private ElementReference _drawConfirmButton;
    private ElementReference _resetCancelButton;
    private string? _newRuleSourceKey;
    private string? _newRuleTargetKey;
    private string? _drawErrorMessage;
    private string? _resetErrorMessage;
    private string? _pairingRulesLoadError;
    private string? _pairingRuleError;
    private string? _pairingRuleMessage;
    private bool _loadingPairingRules;
    private bool _updatingPairingRules;
    private bool _eventStateChanged;
    private string? _loadedEventPublicId;
    private string? _updatingRuleId;
    private PairingRuleAction? _updatingRuleAction;
    private int _participantCount = 0;
    private int _pendingParticipantCount;
    private int _participantsWithWishlists;
    private bool DisableAddRuleButton =>
        string.IsNullOrEmpty(_newRuleSourceKey) ||
        string.IsNullOrEmpty(_newRuleTargetKey) ||
        string.Equals(_newRuleSourceKey, _newRuleTargetKey, StringComparison.Ordinal);
    private bool IsSecretSantaStyle =>
        string.Equals(Event?.GiftExchangeStyle, "SecretSanta", StringComparison.Ordinal);
    private string AssignmentActionLabel => IsSecretSantaStyle ? UiText.Get("Web.DrawSecretSantaNames") : UiText.Get("Web.MakeAssignments");
    private string ConfirmAssignmentActionLabel => IsSecretSantaStyle ? UiText.Get("Web.ConfirmAndDrawNames") : UiText.Get("Web.ConfirmAssignments");
    private string DrawingBusyLabel => IsSecretSantaStyle ? UiText.Get("Web.DrawingNames") : UiText.Get("Web.MakingAssignments");
    private string ConfirmationPrompt => IsSecretSantaStyle
        ? UiText.Get("Web.ReadyToDrawSecretSantaNamesForPeople", _participantCount)
        : UiText.Get("Web.ReadyToMakePrivateAssignmentsForPeople", _participantCount);
    private string AssignmentExplanation => IsSecretSantaStyle
        ? UiText.Get("Web.OpenWishPrivatelyDrawsASecretSantaNameForEveryAcceptedParticipant")
        : UiText.Get("Web.OpenWishPrivatelyAssignsEveryAcceptedParticipantOnePersonToShopFor");

    protected override async Task OnParametersSetAsync()
    {
        if (Event != null)
        {
            if (!string.Equals(_loadedEventPublicId, Event.PublicId, StringComparison.Ordinal))
            {
                _loadedEventPublicId = Event.PublicId;
                ResetEventMutationState();
            }

            await LoadPairingRules();
            LoadParticipants();
        }
    }

    private void LoadParticipants()
    {
        if (Event == null)
        {
            return;
        }

        _participants.Clear();

        bool hasUser(string userId) => _participants.Any(p => string.Equals(p.UserId, userId, StringComparison.Ordinal));
        bool hasEmail(string email) => _participants.Any(p => !string.IsNullOrEmpty(p.Email) && string.Equals(p.Email, email, StringComparison.OrdinalIgnoreCase));

        if (Event.CreatedBy != null)
        {
            _participants.Add(new ParticipantOption(
                $"user:{Event.CreatedBy.Id}",
                Event.CreatedBy.UserName ?? Event.CreatedBy.Email ?? UiText.Get("Web.EventOwner"),
                Event.CreatedBy.Id,
                Event.CreatedBy.Email));
        }

        if (Event.EventUsers != null)
        {
            foreach (var eventUser in Event.EventUsers.Where(IsAccepted))
            {
                if (eventUser.User != null)
                {
                    if (!hasUser(eventUser.User.Id))
                    {
                        _participants.Add(new ParticipantOption(
                            $"user:{eventUser.User.Id}",
                            eventUser.User.UserName ?? eventUser.User.Email ?? UiText.Get("Web.Participant"),
                            eventUser.User.Id,
                            eventUser.User.Email));
                    }
                }
                else if (!string.IsNullOrWhiteSpace(eventUser.InviteeEmail))
                {
                    var normalizedEmail = eventUser.InviteeEmail.Trim();
                    if (!hasEmail(normalizedEmail))
                    {
                        _participants.Add(new ParticipantOption(
                            $"invite:{eventUser.PublicId}",
                            eventUser.GuestDisplayName ?? UiText.Get("Web.EmailInvite", normalizedEmail),
                            null,
                            normalizedEmail));
                    }
                }
            }
        }

        _participantCount = _participants.Count;
        _pendingParticipantCount = (Event.EventUsers ?? []).Count(eventUser =>
            !eventUser.Deleted &&
            string.Equals(eventUser.Status, "Pending", StringComparison.OrdinalIgnoreCase));
        var acceptedUserIds = _participants
            .Select(participant => participant.UserId)
            .Where(userId => !string.IsNullOrWhiteSpace(userId))
            .ToHashSet(StringComparer.Ordinal);
        _participantsWithWishlists = Event.EventWishlists
            .Where(wishlist => GetWishlistItemCount(wishlist) > 0)
            .Select(wishlist => wishlist.OwnerId)
            .Where(ownerId => !string.IsNullOrWhiteSpace(ownerId) && acceptedUserIds.Contains(ownerId))
            .Distinct(StringComparer.Ordinal)
            .Count();
    }

    private async Task DrawNames()
    {
        if (Event?.PublicId == null || _drawing || _eventStateChanged)
        {
            return;
        }

        _drawing = true;
        _drawErrorMessage = null;

        try
        {
            try
            {
                await GiftExchangeService.DrawNamesByPublicIdAsync(Event.PublicId, CurrentUserId);
                _eventStateChanged = true;
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Failed to draw names for event {EventPublicId}", Event.PublicId);
                await ReconcileGiftExchangeStateAsync(
                    namesShouldBeDrawn: true,
                    ex is InvalidOperationException { Message.Length: > 0 }
                        ? ex.Message
                        : UiText.Get("Web.DrawFailed"),
                    UiText.Get("Web.DrawResponseInterrupted"));
                return;
            }

            try
            {
                await OnNamesDrawn.InvokeAsync();
                CancelDrawConfirmation();
                _eventStateChanged = false;
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Names were drawn but event {EventPublicId} did not refresh", Event.PublicId);
                _drawErrorMessage = UiText.Get("Web.NamesWereDrawnButEventDetailsCouldntRefreshReloadThisEvent");
            }
        }
        finally
        {
            _drawing = false;
        }
    }

    private async Task ResetGiftExchange()
    {
        if (Event?.PublicId == null || _resetting || _eventStateChanged)
        {
            return;
        }

        _resetting = true;
        _resetErrorMessage = null;

        try
        {
            try
            {
                await GiftExchangeService.ResetGiftExchangeByPublicIdAsync(Event.PublicId, CurrentUserId);
                _eventStateChanged = true;
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Failed to reset gift exchange for event {EventPublicId}", Event.PublicId);
                await ReconcileGiftExchangeStateAsync(
                    namesShouldBeDrawn: false,
                    UiText.Get("Web.ExchangeResetFailed"),
                    UiText.Get("Web.ResetResponseInterrupted"));
                return;
            }

            try
            {
                await OnNamesDrawn.InvokeAsync();
                CancelReset();
                _eventStateChanged = false;
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Gift exchange was reset but event {EventPublicId} did not refresh", Event.PublicId);
                _resetErrorMessage = UiText.Get("Web.TheGiftExchangeWasResetButEventDetailsCouldntRefreshReloadThis");
            }
        }
        finally
        {
            _resetting = false;
        }
    }

    private void OpenDrawConfirmation()
    {
        _drawErrorMessage = null;
        _showDrawConfirm = true;
        _focusDrawConfirm = true;
    }

    private void OpenResetConfirmation()
    {
        _resetErrorMessage = null;
        _showResetConfirm = true;
        _focusResetConfirm = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusDrawConfirm && _showDrawConfirm)
        {
            _focusDrawConfirm = false;
            await _drawConfirmButton.FocusAsync();
        }

        if (_focusResetConfirm && _showResetConfirm)
        {
            _focusResetConfirm = false;
            await _resetCancelButton.FocusAsync();
        }
    }

    private void CancelReset()
    {
        _showResetConfirm = false;
        _resetErrorMessage = null;
    }

    private void CancelDrawConfirmation()
    {
        _showDrawConfirm = false;
        _drawErrorMessage = null;
    }

    private async Task RefreshPairingRulesAfterMutationAsync(string successMessage)
    {
        if (Event?.PublicId == null)
        {
            return;
        }

        try
        {
            var rules = await GiftExchangeService.GetPairingRulesByPublicIdAsync(Event.PublicId, CurrentUserId);
            _pairingRules = rules.ToList();
            _pairingRuleMessage = successMessage;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Pairing rule changed but refresh failed for event {EventPublicId}", Event.PublicId);
            _pairingRulesLoadError = UiText.Get("Web.YourChangeWasSavedButTheRuleListCouldntBeRefreshedTry");
        }
    }

    private void ReloadEvent() => NavigationManager.NavigateTo(NavigationManager.Uri, forceLoad: true);

    private async Task ReconcilePairingRuleAddAsync(
        CustomPairingRuleModel expectedRule,
        string successMessage,
        string failureMessage)
    {
        try
        {
            var rules = (await GiftExchangeService.GetPairingRulesByPublicIdAsync(Event!.PublicId, CurrentUserId)).ToList();
            _pairingRules = rules;
            if (rules.Any(rule => RulesMatch(rule, expectedRule)))
            {
                _newRuleSourceKey = null;
                _newRuleTargetKey = null;
                _showAddRule = false;
                _pairingRuleMessage = successMessage;
                return;
            }

            _pairingRuleError = failureMessage;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not reconcile pairing-rule change for event {EventPublicId}", Event?.PublicId);
            _pairingRulesLoadError = UiText.Get("Web.TheChangeOutcomeCouldntBeConfirmedReloadTheRulesBeforeTryingAgain");
        }
    }

    private async Task ReconcileGiftExchangeStateAsync(
        bool namesShouldBeDrawn,
        string failureMessage,
        string completedMessage)
    {
        try
        {
            var refreshedEvent = await EventService.GetEventByPublicIdAsync(Event!.PublicId, CurrentUserId);
            if (refreshedEvent.NamesDrawnOn.HasValue == namesShouldBeDrawn)
            {
                _eventStateChanged = true;
                await NotifyEventChangedAfterReconciliationAsync(completedMessage);
                return;
            }

            SetGiftExchangeError(namesShouldBeDrawn, failureMessage);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not reconcile gift-exchange state for event {EventPublicId}", Event?.PublicId);
            _eventStateChanged = true;
            SetGiftExchangeError(
                namesShouldBeDrawn,
                UiText.Get("Web.ExchangeResultUnconfirmed"));
        }
    }

    private async Task NotifyEventChangedAfterReconciliationAsync(string completedMessage)
    {
        try
        {
            await OnNamesDrawn.InvokeAsync();
            _eventStateChanged = false;
            _showDrawConfirm = false;
            _showResetConfirm = false;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Gift-exchange state changed but event {EventPublicId} did not refresh", Event?.PublicId);
            if (Event?.NamesDrawnOn.HasValue == true)
            {
                _resetErrorMessage = UiText.Get("Web.ReloadThisEvent", completedMessage);
            }
            else
            {
                _drawErrorMessage = UiText.Get("Web.ReloadThisEvent", completedMessage);
            }
        }
    }

    private void SetGiftExchangeError(bool drawingNames, string message)
    {
        if (drawingNames)
        {
            _drawErrorMessage = message;
        }
        else
        {
            _resetErrorMessage = message;
        }
    }

    private void ResetEventMutationState()
    {
        _eventStateChanged = false;
        _drawErrorMessage = null;
        _resetErrorMessage = null;
        _showDrawConfirm = false;
        _showResetConfirm = false;
    }

    private static bool RulesMatch(CustomPairingRuleModel first, CustomPairingRuleModel second) =>
        ParticipantEquals(first.SourceUserId, first.SourceInviteeEmail, second.SourceUserId, second.SourceInviteeEmail) &&
        ParticipantEquals(first.TargetUserId, first.TargetInviteeEmail, second.TargetUserId, second.TargetInviteeEmail) &&
        string.Equals(first.RuleType, second.RuleType, StringComparison.OrdinalIgnoreCase);

    private static bool IsAccepted(EventUserModel participant) =>
        !participant.Deleted &&
        participant.IsAccepted &&
        string.Equals(participant.Status, "Accepted", StringComparison.OrdinalIgnoreCase);

    private static int GetWishlistItemCount(WishlistModel wishlist) =>
        wishlist.ItemCount > 0 ? wishlist.ItemCount : wishlist.Items?.Count ?? 0;

    private ParticipantOption? FindParticipant(string key) =>
        _participants.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.Ordinal));

    private static string FormatRuleParticipant(CustomPairingRuleModel rule, bool isSource)
    {
        var user = isSource ? rule.SourceUser : rule.TargetUser;
        var inviteeEmail = isSource ? rule.SourceInviteeEmail : rule.TargetInviteeEmail;
        var userId = isSource ? rule.SourceUserId : rule.TargetUserId;

        return user?.UserName
            ?? user?.Email
            ?? inviteeEmail
            ?? (!string.IsNullOrEmpty(userId) ? UiText.Get("Web.Participant") : UiText.Get("Web.Guest"));
    }

    private static bool ParticipantsMatch(CustomPairingRuleModel first, CustomPairingRuleModel second)
    {
        return ParticipantEquals(first.SourceUserId, first.SourceInviteeEmail, second.TargetUserId, second.TargetInviteeEmail) &&
               ParticipantEquals(first.TargetUserId, first.TargetInviteeEmail, second.SourceUserId, second.SourceInviteeEmail);
    }

    private static bool ParticipantEquals(string? firstUserId, string? firstEmail, string? secondUserId, string? secondEmail)
    {
        if (!string.IsNullOrEmpty(firstUserId) && string.Equals(firstUserId, secondUserId, StringComparison.Ordinal))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(firstEmail) && !string.IsNullOrWhiteSpace(secondEmail))
        {
            return string.Equals(firstEmail, secondEmail, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool HasParticipantData(string? userId, string? email) =>
        !string.IsNullOrEmpty(userId) || !string.IsNullOrWhiteSpace(email);

    private enum PairingRuleAction
    {
        Toggle,
        Remove
    }

    private sealed record ParticipantOption(string Key, string Label, string? UserId, string? Email)
    {
        public bool IsEmailOnly => string.IsNullOrEmpty(UserId) && !string.IsNullOrWhiteSpace(Email);
    }
}
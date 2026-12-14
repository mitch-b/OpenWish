using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using OpenWish.Shared.Localization;
using OpenWish.Shared.Models;
using OpenWish.Web.UI.Components.Shared;

namespace OpenWish.Web.UI.Components.Event;

public partial class EventInvitations
{
    [Parameter] public string EventId { get; set; } = string.Empty;
    [Parameter] public bool IsOwner { get; set; }
    [Parameter] public string? CurrentUserId { get; set; }
    [Parameter] public bool NamesDrawn { get; set; }
    [Parameter] public bool AllowGuests { get; set; }
    [Parameter] public EventCallback OnInvitationsChanged { get; set; }
    private Dialog? _markAcceptedDialog;
    private EventUserModel? _invitationPendingAccept;
    private string _markAcceptedName = string.Empty;
    private string? _markAcceptedError;
    private bool _isMarkingAccepted;
    private int _sendTotal;
    private int _sendCompleted;
    private string? _sendCurrent;
    private Dialog? _guestRevokeDialog;
    private EventUserModel? _guestPendingRevoke;
    private bool _removeGuest;
    private string? _processingGuestPublicId;

    private List<EventUserModel> _invitations = new();
    private List<ApplicationUserModel>? _friends = null;
    private List<CircleModel> _circles = [];
    private string? _circleSelectionMessage;
    private List<PendingFriendInviteModel>? _pendingFriendInvites = null;
    private readonly HashSet<string> _selectedFriendIds = new();
    private readonly HashSet<string> _selectedPendingInviteEmails = new();
    private bool _isLoading = true;
    private bool _isSending = false;
    private bool _showRemoveConfirmation = false;
    private bool _isRemovingParticipant;
    private string? _processingInvitationId;
    private string? _processingInvitationAction;
    private string _filter = "All";
    private string _inviteMode = "email";
    private string _emailsToInvite = string.Empty;
    private string _friendSearchTerm = string.Empty;
    private string? _errorMessage;
    private string? _successMessage;
    private string? _inlineErrorMessage;
    private string? _inlineSuccessMessage;
    private string? _loadErrorMessage;
    private string? _friendsLoadError;
    private EventUserModel? _invitationPendingRemoval;
    private bool IsInvitationActionBusy => _processingInvitationId is not null || _isRemovingParticipant || _isMarkingAccepted;
    private bool ActionsDisabled => IsInvitationActionBusy || !RendererInfo.IsInteractive;
    private bool ComposerDisabled => _isSending || !RendererInfo.IsInteractive;
    private string? _copiedInvitationId;
    private CancellationTokenSource? _copiedResetCts;
    private Dialog? _cancelInvitationDialog;
    private EventUserModel? _invitationPendingCancel;
    private int SendProgressPercent => _sendTotal == 0 ? 0 : (int)Math.Round(_sendCompleted * 100.0 / _sendTotal);
    private string InvitationGuidance => !IsOwner
        ? UiText.Get("Web.PeopleInvitedToThisEventAndWhereTheyStand")
        : NamesDrawn
            ? UiText.Get("Web.WhoJoinedTheExchangeAndWhoHasntAnsweredYet")
            : AllowGuests
                ? UiText.Get("Web.AddPeopleByEmailTheyCanAcceptAndSeeTheirOwnMatch")
                : UiText.Get("Web.AddPeopleByEmailOrFromYourFriendsTheyllGetAnEmail");
    private bool IsProcessingInvitation(string invitationId, string action) =>
        _processingInvitationId == invitationId &&
        string.Equals(_processingInvitationAction, action, StringComparison.Ordinal);
    private IReadOnlyList<string> ParsedEmailAddresses => ParseEmailAddresses(_emailsToInvite);
    private bool DisableSendButton =>
        _isSending ||
        (_inviteMode == "email"
            ? ParsedEmailAddresses.Count == 0
            : !_selectedFriendIds.Any() && !_selectedPendingInviteEmails.Any());
    private string SendButtonLabel => _inviteMode == "email" && ParsedEmailAddresses.Count > 1
        ? UiText.Get("Web.SendInvitations2", ParsedEmailAddresses.Count)
        : UiText.Get("Web.SendInvitation");
    private string FilteredInvitationCountMessage
    {
        get
        {
            return UiText.Plural($"Invitations.Shown.{FilterKey(_filter)}", FilteredInvitations.Count());
        }
    }

    private IEnumerable<EventUserModel> FilteredInvitations =>
        _filter == "All" ? _invitations : _invitations.Where(i => i.Status == _filter);

    private IEnumerable<ApplicationUserModel> FilteredFriends =>
        string.IsNullOrWhiteSpace(_friendSearchTerm)
            ? _friends ?? Enumerable.Empty<ApplicationUserModel>()
            : (_friends ?? Enumerable.Empty<ApplicationUserModel>())
                .Where(friend =>
                    (!string.IsNullOrEmpty(friend.UserName) && friend.UserName.Contains(_friendSearchTerm, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(friend.Email) && friend.Email.Contains(_friendSearchTerm, StringComparison.OrdinalIgnoreCase)));

    private IEnumerable<PendingFriendInviteModel> FilteredPendingInvites =>
        string.IsNullOrWhiteSpace(_friendSearchTerm)
            ? _pendingFriendInvites ?? Enumerable.Empty<PendingFriendInviteModel>()
            : (_pendingFriendInvites ?? Enumerable.Empty<PendingFriendInviteModel>())
                .Where(invite => invite.Email.Contains(_friendSearchTerm, StringComparison.OrdinalIgnoreCase));

    // Carried from prerendering so the list doesn't flash back to a busy state while the interactive render reloads it.
    [PersistentState]
    public List<EventUserModel>? PrerenderedInvitations { get; set; }

    protected override async Task OnInitializedAsync()
    {
        if (PrerenderedInvitations is not null)
        {
            _invitations = PrerenderedInvitations;
            _isLoading = false;
            return;
        }

        await LoadInvitations();
        if (_loadErrorMessage is null)
        {
            PrerenderedInvitations = _invitations;
        }
    }

    private bool IsCurrentUserInvitee(EventUserModel invitation)
    {
        if (string.IsNullOrEmpty(CurrentUserId))
        {
            return false;
        }

        return invitation.UserId == CurrentUserId;
    }

    private async Task LoadInvitations()
    {
        _isLoading = true;
        _loadErrorMessage = null;
        try
        {
            if (string.IsNullOrEmpty(CurrentUserId))
            {
                _loadErrorMessage = UiText.Get("Web.AuthenticationRequiredToViewInvitations");
                return;
            }

            var invitations = await EventInvitationService.GetEventInvitationsByPublicIdAsync(EventId, CurrentUserId);
            _invitations = invitations.ToList();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to load invitations for event {EventPublicId}", EventId);
            _invitations.Clear();
            _loadErrorMessage = UiText.Get("Web.WeCouldntLoadEventInvitationsTryAgain");
        }
        finally
        {
            _isLoading = false;
        }
    }

    public async Task FocusComposerAsync()
    {
        if (!IsOwner || NamesDrawn)
        {
            return;
        }

        if (_inviteMode != "email")
        {
            _inviteMode = "email";
            StateHasChanged();
            await Task.Yield();
        }

        try
        {
            await JSRuntime.InvokeVoidAsync("openWishFocusElement", "emailInput");
        }
        catch (JSException ex)
        {
            Logger.LogDebug(ex, "Invitation composer could not be focused");
        }
    }

    private Task NotifyInvitationsChangedAsync() => OnInvitationsChanged.InvokeAsync();

    private bool IsAlreadyInvited(ApplicationUserModel friend) =>
        _invitations.Any(invitation => !invitation.Deleted &&
            !HasStatus(invitation, "Rejected") &&
            (string.Equals(invitation.UserId, friend.Id, StringComparison.Ordinal) ||
             (!string.IsNullOrWhiteSpace(friend.Email) &&
              string.Equals(invitation.InviteeEmail, friend.Email, StringComparison.OrdinalIgnoreCase))));

    private bool CanMarkAccepted(EventUserModel invitation) =>
        IsOwner && !NamesDrawn && HasStatus(invitation, "Pending");

    private static string GetInvitationDisplayName(EventUserModel invitation)
    {
        if (!string.IsNullOrWhiteSpace(invitation.GuestDisplayName))
        {
            return invitation.GuestDisplayName;
        }
        if (!string.IsNullOrWhiteSpace(invitation.User?.UserName))
        {
            return invitation.User.UserName!;
        }

        if (!string.IsNullOrWhiteSpace(invitation.User?.Email))
        {
            return invitation.User.Email!;
        }

        if (!string.IsNullOrWhiteSpace(invitation.InviteeEmail))
        {
            return invitation.InviteeEmail;
        }

        return UiText.Get("Web.ThisParticipant");
    }

    private string GuestAccessStatus(EventUserModel invitation)
    {
        if (!AllowGuests)
        {
            return invitation.GuestDisplayName is not null ? UiText.Get("Web.NoAccountGetsTheirMatchByEmail") : UiText.Get("Web.NoAccountYet2");
        }
        if (invitation.GuestAccessExpiresOn <= DateTimeOffset.UtcNow)
        {
            return UiText.Get("Web.GuestAccessExpiredResendIt");
        }
        return invitation.HasGuestAccess
            ? (invitation.GuestEmailSentOn.HasValue ? UiText.Get("Web.GuestAccessEmailed") : UiText.Get("Web.GuestEmailNeedsResend"))
            : UiText.Get("Web.GuestAccessRevokedOrNotSent");
    }

    private string GetInvitationName(string invitationId)
    {
        var invitation = _invitations.FirstOrDefault(item => item.PublicId == invitationId);
        return invitation is null ? UiText.Get("Web.ThisParticipant") : GetInvitationDisplayName(invitation);
    }

    private async Task RunInvitationActionAsync(
        string invitationId,
        string action,
        string successMessage,
        string errorMessage,
        Func<string, Task<bool>> operation)
    {
        if (IsInvitationActionBusy)
        {
            return;
        }

        _inlineErrorMessage = null;
        _inlineSuccessMessage = null;
        _processingInvitationId = invitationId;
        _processingInvitationAction = action;

        try
        {
            var userId = await UserContextService.GetUserIdAsync();
            if (string.IsNullOrWhiteSpace(userId))
            {
                _inlineErrorMessage = UiText.Get("Web.SignInAgainToThisInvitation", action);
                return;
            }

            var succeeded = await operation(userId);
            if (!succeeded)
            {
                _inlineErrorMessage = errorMessage;
                return;
            }

            _inlineSuccessMessage = successMessage;
            await LoadInvitations();
            await NotifyInvitationsChangedAsync();
        }
        catch (Exception ex)
        {
            Logger.LogError(
                ex,
                "Failed to {InvitationAction} invitation {InvitationPublicId} for event {EventPublicId}",
                action,
                invitationId,
                EventId);
            _inlineErrorMessage = errorMessage;
        }
        finally
        {
            _processingInvitationId = null;
            _processingInvitationAction = null;
        }
    }

    private static string StatusKey(string? status) => status switch
    {
        "Pending" => "pending",
        "Accepted" => "accepted",
        "Rejected" => "declined",
        _ => "other"
    };

    private static string StatusLabel(string? status) => status switch
    {
        "Pending" => UiText.Get("Event.Waiting"),
        "Accepted" => UiText.Get("Event.Accepted"),
        "Rejected" => UiText.Get("Event.Declined"),
        _ => status ?? UiText.Get("Event.Unknown")
    };

    private static string StatusIcon(string? status) => status switch
    {
        "Pending" => "hourglass-split",
        "Accepted" => "check-circle-fill",
        "Rejected" => "x-circle",
        _ => "info-circle"
    };

    private static string FilterKey(string filter) => filter switch
    {
        "Pending" => "Waiting",
        "Accepted" => "Accepted",
        "Rejected" => "Declined",
        _ => "All"
    };

    public void Dispose()
    {
        _copiedResetCts?.Cancel();
        _copiedResetCts?.Dispose();
    }
}
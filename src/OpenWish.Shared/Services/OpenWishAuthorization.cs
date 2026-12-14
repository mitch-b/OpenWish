namespace OpenWish.Shared.Services;

/// <summary>Names shared by the authorization policy, Identity roles, and the operator console.</summary>
public static class OpenWishAuthorization
{
    /// <summary>Policy for operator console pages and future administrator settings.</summary>
    public const string AdministratorPolicy = "OpenWishAdministrator";

    /// <summary>Identity role granted in the console or to the first account.</summary>
    public const string AdministratorRole = "Administrator";
}
using Microsoft.AspNetCore.Identity;
using OpenWish.Shared.Localization;

namespace OpenWish.Web.Services;

public sealed class LocalizedIdentityErrors : IdentityErrorDescriber
{
    public override IdentityError DefaultError() => Translate(base.DefaultError());
    public override IdentityError InvalidToken() => Translate(base.InvalidToken());
    public override IdentityError PasswordMismatch() => Translate(base.PasswordMismatch());
    public override IdentityError LoginAlreadyAssociated() => Translate(base.LoginAlreadyAssociated());
    public override IdentityError UserAlreadyHasPassword() => Translate(base.UserAlreadyHasPassword());
    public override IdentityError InvalidUserName(string? userName) => Translate(base.InvalidUserName(userName));
    public override IdentityError InvalidEmail(string? email) => Translate(base.InvalidEmail(email));
    public override IdentityError DuplicateUserName(string userName) => Translate(base.DuplicateUserName(userName));
    public override IdentityError DuplicateEmail(string email) => Translate(base.DuplicateEmail(email));
    public override IdentityError PasswordTooShort(int length) => Translate(base.PasswordTooShort(length), length);
    public override IdentityError PasswordRequiresUniqueChars(int uniqueChars) => Translate(base.PasswordRequiresUniqueChars(uniqueChars), uniqueChars);
    public override IdentityError PasswordRequiresNonAlphanumeric() => Translate(base.PasswordRequiresNonAlphanumeric());
    public override IdentityError PasswordRequiresDigit() => Translate(base.PasswordRequiresDigit());
    public override IdentityError PasswordRequiresLower() => Translate(base.PasswordRequiresLower());
    public override IdentityError PasswordRequiresUpper() => Translate(base.PasswordRequiresUpper());

    private static IdentityError Translate(IdentityError error, params object?[] arguments)
    {
        if (UiText.CurrentLanguage != UiText.DefaultLanguage && UiText.Find($"Identity.{error.Code}") is not null)
        {
            error.Description = UiText.Get($"Identity.{error.Code}", arguments);
        }

        return error;
    }
}
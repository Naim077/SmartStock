namespace AIMS.Web.Ui.Services;

/// <summary>
/// Stable internal actor for anonymous checkout ledger/audit foreign keys.
/// This identity has no password and is never assigned an application role.
/// Actual guest buyers remain Customer records with UserId = null.
/// </summary>
public static class GuestCheckoutIdentity
{
    public static readonly Guid ActorUserId = Guid.Parse("F4E221A0-5A9D-4D1C-9A36-4E0A2D768C61");
    public const string UserName = "__system_guest_checkout__";
}

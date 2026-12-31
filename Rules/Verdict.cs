using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown.Rules;

/// <summary>
/// What a rule makes of a request.
/// </summary>
/// <param name="Status">The status to refuse it with, or <c>null</c> to let it through.</param>
/// <param name="Reason">Why, for an admin to read, or empty if there is nothing to tell them.</param>
/// <param name="ItemId">The item it asks for.</param>
public sealed record Verdict(int? Status, string Reason, Guid? ItemId)
{
    /// <summary>Gets the verdict that lets a request through.</summary>
    public static Verdict Allow { get; } = new(null, string.Empty, null);

    /// <summary>
    /// Lets a request through, and tells the admin why.
    /// </summary>
    /// <param name="reason">Why.</param>
    /// <param name="itemId">The item asked for.</param>
    /// <returns>The verdict.</returns>
    public static Verdict LetIn(string reason, Guid? itemId) => new(null, reason, itemId);

    /// <summary>
    /// Refuses a caller who has not shown who they are.
    /// </summary>
    /// <param name="reason">Why.</param>
    /// <param name="itemId">The item asked for.</param>
    /// <returns>The verdict.</returns>
    public static Verdict Unauthorized(string reason, Guid? itemId) => new(StatusCodes.Status401Unauthorized, reason, itemId);

    /// <summary>
    /// Refuses a caller who may not know the item exists.
    /// </summary>
    /// <param name="reason">Why.</param>
    /// <param name="itemId">The item asked for.</param>
    /// <returns>The verdict.</returns>
    public static Verdict NotFound(string reason, Guid? itemId) => new(StatusCodes.Status404NotFound, reason, itemId);

    /// <summary>
    /// Refuses a caller because of where they are.
    /// </summary>
    /// <param name="reason">Why.</param>
    /// <returns>The verdict.</returns>
    public static Verdict Forbidden(string reason) => new(StatusCodes.Status403Forbidden, reason, null);
}

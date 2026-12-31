using Jellyfin.Data;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Credentials;
using Jellyfin.Plugin.Lockdown.Modules;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.Lockdown.Rules;

/// <summary>
/// Media and images: the caller must show who they are, and be allowed to see the item.
/// </summary>
public sealed class CredentialRule : IModuleRule
{
    private readonly CredentialResolver _resolver;
    private readonly ImageTagVerifier _imageTags;
    private readonly LoginRules _logins;
    private readonly RecentLogins _recent;
    private readonly DecisionCache _decisions;
    private readonly ClientAddress _addresses;
    private readonly IUserManager _users;
    private readonly ILibraryManager _library;

    /// <summary>
    /// Initializes a new instance of the <see cref="CredentialRule"/> class.
    /// </summary>
    /// <param name="resolver">Finds out who is asking.</param>
    /// <param name="imageTags">Checks image tags.</param>
    /// <param name="logins">Jellyfin's own rules.</param>
    /// <param name="recent">Who was signed in where.</param>
    /// <param name="decisions">Requests let through a moment ago.</param>
    /// <param name="addresses">Finds out where a request comes from.</param>
    /// <param name="users">The server's users.</param>
    /// <param name="library">The server's items.</param>
    public CredentialRule(
        CredentialResolver resolver,
        ImageTagVerifier imageTags,
        LoginRules logins,
        RecentLogins recent,
        DecisionCache decisions,
        ClientAddress addresses,
        IUserManager users,
        ILibraryManager library)
    {
        _resolver = resolver;
        _imageTags = imageTags;
        _logins = logins;
        _recent = recent;
        _decisions = decisions;
        _addresses = addresses;
        _users = users;
        _library = library;
    }

    /// <inheritdoc />
    public bool Covers(ModuleGroup group) => group is ModuleGroup.Media or ModuleGroup.Images;

    /// <inheritdoc />
    public async Task<Verdict> JudgeAsync(HttpContext http, ModuleDefinition module, LockdownSettings settings)
    {
        var exempt = module.Group == ModuleGroup.Media ? settings.MediaExemptNetworks : settings.ImageExemptNetworks;
        var address = _addresses.Trusted(http);
        if (exempt.Contains(address) || (module.ServesItself && ClientAddress.IsServer(http)))
        {
            return Verdict.Allow;
        }

        var wanted = module.Locate(http.Request);
        var key = DecisionCache.Key(http.Request, module, wanted, address);
        if (_decisions.Has(key, settings))
        {
            return Verdict.Allow;
        }

        var answer = await _resolver.ResolveAsync(http, wanted, module.Accepts).ConfigureAwait(false);
        if (answer.Caller is not null)
        {
            var verdict = Judge(answer.Caller, module, wanted);
            if (verdict.Status is null)
            {
                _decisions.Add(key, settings, answer.Expires);
            }

            return verdict;
        }

        var problem = answer.Problem ?? (wanted.Playlist is null
            ? "Nothing says who is asking"
            : "Nothing says who is asking, and this address was not given the playlist");
        var refusal = module.LocateImage is { } locate
            ? JudgeTag(settings.ModeOf(module), problem, wanted.ItemId, () => _imageTags.Check(locate(http.Request)))
            : Verdict.Unauthorized(problem, wanted.ItemId);
        if (refusal.Status is null || answer.Problem is not null || settings.RecentLoginWindow is not { } window || address is null)
        {
            return refusal;
        }

        // It sent nothing at all, and the admin takes the word of whoever is signed in at its address.
        foreach (var (caller, expires) in _recent.Find(address, window))
        {
            if (Judge(caller, module, wanted).Status is null && await _logins.StillAllowAsync(http, caller).ConfigureAwait(false))
            {
                _decisions.Add(key, settings, expires);

                // Not for pictures. Browsers never send a login for those, so an admin would hear of nothing else.
                return module.Group == ModuleGroup.Media
                    ? Verdict.LetIn($"Nothing says who is asking, but {_users.GetUserById(caller.UserId)?.Username} was signed in at this address", wanted.ItemId)
                    : Verdict.Allow;
            }
        }

        return refusal;
    }

    private static Guid? RunningItem(MediaRequest wanted) => Guid.TryParse(wanted.RunningSourceId, out var item) ? item : null;

    // Nobody signed in, so it comes down to the picture's tag, unless the module takes nothing but a
    // login. When it only logs, say what each of the two modes would do.
    private static Verdict JudgeTag(ModuleMode mode, string problem, Guid? itemId, Func<ImageTagResult> check)
    {
        if (mode == ModuleMode.RequireLogin)
        {
            return Verdict.Unauthorized(problem, itemId);
        }

        var (allow, note) = check() switch
        {
            ImageTagResult.Right => (true, "its image tag is right"),
            ImageTagResult.NoImage => (true, "there is no such image"),
            ImageTagResult.Absent => (false, "it has no image tag"),
            _ => (false, "its image tag is wrong or out of date")
        };
        return allow && mode == ModuleMode.RequireTag
            ? Verdict.Allow
            : Verdict.Unauthorized($"{problem}; {note}{(allow ? ", so only Require a login would refuse it" : string.Empty)}", itemId);
    }

    private Verdict Judge(Caller caller, ModuleDefinition module, MediaRequest wanted)
    {
        if (wanted.IsUntraceable)
        {
            return Verdict.NotFound("No transcode with this name is running", wanted.ItemId);
        }

        if (!MaySee(caller, wanted.ItemId) || !MaySee(caller, RunningItem(wanted)))
        {
            return Verdict.NotFound("This user may not see the item", wanted.ItemId);
        }

        return caller.IsApiKey || module.Permission is not { } permission || _users.GetUserById(caller.UserId)?.HasPermission(permission) == true
            ? Verdict.Allow
            : Verdict.NotFound("This user has no access to this in Jellyfin", wanted.ItemId);
    }

    private bool MaySee(Caller caller, Guid? itemId)
    {
        // An API key belongs to no user, so nothing is hidden from it. An item that does not exist is
        // left for Jellyfin to say so.
        if (caller.IsApiKey || itemId is not { } id || id == Guid.Empty || _library.GetItemById(id) is not { } item)
        {
            return true;
        }

        return _users.GetUserById(caller.UserId) is { } user && item.IsVisibleStandalone(user);
    }
}

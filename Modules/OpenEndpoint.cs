using Jellyfin.Plugin.Lockdown.Credentials;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing.Template;

namespace Jellyfin.Plugin.Lockdown.Modules;

/// <summary>
/// An action that asks for no login and that no module covers. Most are from other plugins. An admin can have
/// Lockdown ask for one.
/// </summary>
/// <param name="Id">The name it is saved under. It is the action's and not its path's, because an action can have several paths.</param>
/// <param name="Methods">The HTTP methods it answers.</param>
/// <param name="Paths">Its paths.</param>
/// <param name="Action">The controller and action behind it.</param>
/// <param name="Source">The assembly it is in: Jellyfin's own, or a plugin's.</param>
public sealed record OpenEndpoint(string Id, string Methods, IReadOnlyList<string> Paths, string Action, string Source)
{
    /// <summary>What a request may show who is asking with.</summary>
    public const CredentialKinds Accepts = CredentialKinds.Login | CredentialKinds.LegacyToken | CredentialKinds.ApiKeyHeader;

    private static readonly ModuleMode[] _modes = [ModuleMode.Off, ModuleMode.RequireLogin];

    /// <summary>
    /// Checks whether an action can be called without a login. One without a path of its own cannot be called at
    /// all: ASP.NET takes any public class whose name ends in Controller for one.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <returns><c>true</c> if it can.</returns>
    public static bool IsOpen(ControllerActionDescriptor action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return action.AttributeRouteInfo is not null
            && (action.EndpointMetadata.OfType<IAllowAnonymous>().Any() || !action.EndpointMetadata.OfType<IAuthorizeData>().Any());
    }

    /// <summary>
    /// Checks whether an action is a plugin's, and not Jellyfin's own.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <returns><c>true</c> if it is.</returns>
    public static bool IsFromPlugin(ControllerActionDescriptor action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return SourceOf(action) != "Jellyfin.Api";
    }

    /// <summary>
    /// Gets the name an action is saved under.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <returns>Its name, with the assembly it is in, because two plugins may use the same one.</returns>
    public static string IdOf(ControllerActionDescriptor action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return $"{SourceOf(action)}/{action.ControllerName}.{action.ActionName}";
    }

    /// <summary>
    /// Describes an action's descriptors, of which there is one for each of its paths.
    /// </summary>
    /// <param name="actions">The descriptors, all of the same action.</param>
    /// <returns>The endpoint.</returns>
    public static OpenEndpoint Of(IReadOnlyCollection<ControllerActionDescriptor> actions)
    {
        var first = actions.First();
        var methods = actions.SelectMany(action => action.ActionConstraints ?? []).OfType<HttpMethodActionConstraint>().SelectMany(constraint => constraint.HttpMethods);
        return new OpenEndpoint(
            IdOf(first),
            string.Join(", ", methods.Distinct()),
            actions.Select(PathOf).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            $"{first.ControllerName}: {first.ActionName}",
            SourceOf(first));
    }

    /// <summary>
    /// Checks whether an address is one of the endpoint's.
    /// </summary>
    /// <param name="path">The address, without Jellyfin's base URL.</param>
    /// <returns><c>true</c> if it is.</returns>
    public bool Answers(string path)
        => Paths.Any(template => new TemplateMatcher(TemplateParser.Parse(template[1..]), []).TryMatch(path, []));

    /// <summary>
    /// Makes a module of an open action, so that it goes the way of the others.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <returns>The module, or <c>null</c> if the action asks for a login itself.</returns>
    public static ModuleDefinition? ModuleFor(ControllerActionDescriptor action)
        => !IsOpen(action) ? null : new ModuleDefinition
        {
            Id = IdOf(action),
            Name = PathOf(action),
            Description = string.Empty,
            ClientImpact = string.Empty,
            Group = ModuleGroup.OpenEndpoints,
            Actions = [new ModuleAction(action.ControllerName, action.ActionName)],
            Modes = _modes,
            Accepts = Accepts
        };

    private static string PathOf(ControllerActionDescriptor action) => "/" + action.AttributeRouteInfo?.Template;

    private static string SourceOf(ControllerActionDescriptor action) => action.ControllerTypeInfo.Assembly.GetName().Name ?? string.Empty;
}

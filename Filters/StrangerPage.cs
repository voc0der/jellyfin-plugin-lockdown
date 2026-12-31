using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Lockdown.Configuration;
using Jellyfin.Plugin.Lockdown.Diagnostics;
using Jellyfin.Plugin.Lockdown.Rules;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Plugin.Lockdown.Filters;

/// <summary>
/// Puts <see cref="StrangerPage"/> in front of the server and of what other plugins put there.
/// </summary>
public sealed class StrangerPageStartupFilter : IStartupFilter
{
    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        => app =>
        {
            // Jellyfin does this too, but later. ASP.NET does it once, wherever it was asked for first.
            app.UseForwardedHeaders();
            app.UseMiddleware<StrangerPage>();
            next(app);
        };
}

/// <summary>
/// Gives strangers Jellyfin Web's page without what plugins added to it, and hides the description of the server's
/// API from them, which lists plugins' endpoints. A script or stylesheet stays if strangers can see its address: with
/// automatic sign-in, that is how they get to sign in.
/// </summary>
public sealed class StrangerPage
{
    private const string LoaderResource = "Jellyfin.Plugin.Lockdown.Filters.strangerPage.js";
    private const string ApiDocs = "/api-docs";

    // The server also finds the page under an address with more slashes in it.
    private static readonly Regex _page = new("/web/+(index\\.html)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Jellyfin Web's own page has no comments, and no script that is not a file.
    private static readonly Regex _parts = new(
        @"(<script\b(?<tag>[^>]*)>.*?</script>|<link\b(?<tag>[^>]*)>|<!--.*?-->)\s*",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static readonly Regex _address = new(
        @"\b(?:src|href)=(?:""(?<address>[^""]*)""|'(?<address>[^']*)'|(?<address>[^\s""']+))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Uri _server = new("http://jellyfin/web/index.html");

    private readonly RequestDelegate _next;
    private readonly Strangers _strangers;
    private readonly StartupAudit _audit;
    private readonly SettingsStore _configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="StrangerPage"/> class.
    /// </summary>
    /// <param name="next">The server.</param>
    /// <param name="strangers">Knows who is a stranger.</param>
    /// <param name="audit">Knows the open endpoints.</param>
    /// <param name="configuration">The settings.</param>
    public StrangerPage(RequestDelegate next, Strangers strangers, StartupAudit audit, SettingsStore configuration)
    {
        _next = next;
        _strangers = strangers;
        _audit = audit;
        _configuration = configuration;
    }

    /// <summary>Gets what loads the page again once someone has signed in.</summary>
    public static string Loader { get; } = ReadLoader();

    /// <summary>
    /// Handles a request.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <returns>A task.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var path = context.Request.Path.Value ?? string.Empty;
        var docs = path.IndexOf(ApiDocs, StringComparison.OrdinalIgnoreCase);
        if ((docs < 0 && !_page.IsMatch(path)) || !_strangers.SeeNoPlugins || !await IsStrangerAsync(context).ConfigureAwait(false))
        {
            await _next(context).ConfigureAwait(false);
        }
        else if (docs >= 0)
        {
            // Nothing answers this address, so the server says so in its own way.
            context.Request.Path = path[..(docs + ApiDocs.Length)];
            await _next(context).ConfigureAwait(false);
        }
        else
        {
            await AnswerAsync(context, path[.._page.Match(path).Index]).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Takes what plugins added out of Jellyfin Web's page.
    /// </summary>
    /// <param name="page">The page.</param>
    /// <param name="baseUrl">What Jellyfin's addresses start with, or nothing.</param>
    /// <returns>The page as Jellyfin made it, with what strangers can see and <see cref="Loader"/>.</returns>
    public string Clean(string page, string baseUrl)
    {
        var clean = _parts.Replace(page, part => IsForStrangers(_address.Match(part.Groups["tag"].Value), baseUrl) ? part.Value : string.Empty);
        var head = clean.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        return head < 0 ? clean : clean.Insert(head, Loader);
    }

    private static string ReadLoader()
    {
        using var reader = new StreamReader(typeof(StrangerPage).Assembly.GetManifestResourceStream(LoaderResource)!);
        var lines = reader.ReadToEnd().Split('\n').Where(line => line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal));
        return $"<script>{string.Join('\n', lines)}</script>";
    }

    // Whether something in the page is Jellyfin Web's own file, or at an address that strangers can see.
    private bool IsForStrangers(Match address, string baseUrl)
    {
        if (!address.Success
            || !Uri.TryCreate(_server, WebUtility.HtmlDecode(address.Groups["address"].Value), out var file)
            || file.Host != _server.Host)
        {
            return false;
        }

        // Most are written from beside the page. One that starts at the top has the base URL in it.
        var path = file.AbsolutePath;
        if (baseUrl.Length > 0 && path.StartsWith(baseUrl + "/", StringComparison.OrdinalIgnoreCase))
        {
            path = path[baseUrl.Length..];
        }

        return path.StartsWith("/web/", StringComparison.OrdinalIgnoreCase)
            ? !path.Contains("ConfigurationPage", StringComparison.OrdinalIgnoreCase)
            : _audit.OpenEndpoints.Any(endpoint => _configuration.Current.ShowsToStrangers(endpoint.Id) && endpoint.Answers(path));
    }

    private async Task<bool> IsStrangerAsync(HttpContext context)
    {
        // The server has not asked who this is yet. It gets the same answer when it does.
        if ((await context.AuthenticateAsync().ConfigureAwait(false)).Principal is { } user)
        {
            context.User = user;
        }

        return await _strangers.IsStrangerAsync(context).ConfigureAwait(false);
    }

    private async Task AnswerAsync(HttpContext context, string baseUrl)
    {
        // The whole page, uncompressed, even if this browser has a copy from when it was signed in.
        foreach (var name in new[] { HeaderNames.AcceptEncoding, HeaderNames.IfNoneMatch, HeaderNames.IfModifiedSince, HeaderNames.Range, HeaderNames.IfRange })
        {
            context.Request.Headers.Remove(name);
        }

        // By the feature and not only the stream: Jellyfin sends files past a stream that was put in place of its own.
        var original = context.Features.Get<IHttpResponseBodyFeature>()!;
        using var buffer = new MemoryStream();
        var capture = new StreamResponseBodyFeature(buffer);
        context.Features.Set<IHttpResponseBodyFeature>(capture);
        try
        {
            await _next(context).ConfigureAwait(false);
            await capture.CompleteAsync().ConfigureAwait(false);
        }
        finally
        {
            context.Features.Set(original);
        }

        var body = buffer.ToArray();
        var response = context.Response;
        if (response.StatusCode == StatusCodes.Status200OK)
        {
            // These tell when the page was last changed, or that something rewrote it.
            response.Headers.Remove(HeaderNames.ETag);
            response.Headers.Remove(HeaderNames.LastModified);
            response.Headers.Remove(HeaderNames.AcceptRanges);
            response.ContentType = "text/html";
            body = Encoding.UTF8.GetBytes(Clean(Encoding.UTF8.GetString(body), baseUrl));
        }

        // There is no body to measure if only the headers were asked for.
        response.ContentLength = HttpMethods.IsHead(context.Request.Method) ? null : body.Length;
        await original.Stream.WriteAsync(body, context.RequestAborted).ConfigureAwait(false);
    }
}

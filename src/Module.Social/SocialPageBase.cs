using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.Extensions.Localization;
using soft.square.net.ModularBlazor.Abstractions;
using soft.square.net.ModularBlazor.Abstractions.MudTail;
using soft.square.net.ModularBlazor.Abstractions.Shell;
using soft.square.net.ModularBlazor.Abstractions.Users;
using soft.square.net.WebApi.Modules.Social.Client;

namespace soft.square.net.Module.Social;

/// <summary>
/// What every page of this module shares: the API client on the host's "WebApi" HttpClient (the gateway, with the access
/// token), the texts (English keys, Arabic in i18n/ar.json; Arabic is the default and the pages are right to left), what
/// the user may do, one-call-at-a-time state and readable error messages.
/// </summary>
public abstract class SocialPageBase : ComponentBase, IDisposable
{
    public const string ManagePermission = "social.accounts.manage";
    public const string PublishPermission = "social.publish";
    public const string SettingsManagePermission = "social.settings.manage";

    [Inject] protected IHttpClientFactory HttpClients { get; set; } = default!;
    [Inject] protected IStringLocalizerFactory TextFactory { get; set; } = default!;
    [Inject] protected MudTailRuntime MudTail { get; set; } = default!;
    [Inject] protected NavigationManager Nav { get; set; } = default!;
    [Inject] protected IUserPermissions Permissions { get; set; } = default!;
    [Inject] protected IUserNameService UserNames { get; set; } = default!;
    [Inject] protected AuthenticationStateProvider Auth { get; set; } = default!;

    private IStringLocalizer? _l;

    /// <summary>The module's texts: <c>L["English text"]</c>.</summary>
    protected IStringLocalizer L => _l ??= TextFactory.Create(typeof(SocialPageBase));

    /// <summary>The module's routes (/api/social/...) reach the pool that runs the module through the gateway.</summary>
    protected SocialClient Api => new(HttpClients.CreateClient(HttpClientNames.WebApi));

    protected bool CanManage => Permissions.Has(ManagePermission);
    protected bool CanManageSettings => Permissions.Has(SettingsManagePermission);
    protected bool CanPublish => Permissions.Has(PublishPermission);

    protected bool Busy { get; private set; }
    protected string? Error { get; set; }

    protected override void OnInitialized() => Permissions.Changed += OnPermissionsChanged;

    private void OnPermissionsChanged() => InvokeAsync(StateHasChanged);

    public virtual void Dispose()
    {
        Permissions.Changed -= OnPermissionsChanged;
        GC.SuppressFinalize(this);
    }

    /// <summary>Runs one API call: busy flag, error message and toast, and <paramref name="then"/> when it succeeded.</summary>
    protected async Task<bool> RunAsync(Func<Task> call, Func<Task>? then = null, bool toast = true)
    {
        Busy = true;
        Error = null;
        StateHasChanged();
        try
        {
            await call();
        }
        catch (AccessTokenNotAvailableException ex)
        {
            ex.Redirect(); // the session ended: sign in again and come back
            return false;
        }
        catch (Exception ex)
        {
            Error = Describe(ex);
            if (toast) await MudTail.ToastAsync(Error, "error");
            return false;
        }
        finally
        {
            Busy = false;
            StateHasChanged();
        }

        if (then is not null) await then();
        StateHasChanged();
        return true;
    }

    protected string Describe(Exception ex) => ex switch
    {
        SocialApiException { StatusCode: 400 } api when Mentions(api, "tenant") => L["No tenant: social accounts belong to an organisation. Sign in to one to use them."],
        SocialApiException { StatusCode: 401 } => L["The gateway did not accept the access token. Sign in again."],
        SocialApiException { StatusCode: 403 } api => ProblemDetail(api) ?? L["Your account lacks the permission for this (social.* in this organisation)."],
        SocialApiException api => ProblemDetail(api) ?? $"{api.StatusCode}: {FirstLine(api.Message)}",
        HttpRequestException http => string.Format(L["The gateway is not reachable ({0})."], http.Message),
        _ => ex.Message,
    };

    /// <summary>The "detail" (else "title") of a problem-details response body, if it is one.</summary>
    private static string? ProblemDetail(SocialApiException api)
    {
        if (string.IsNullOrWhiteSpace(api.Response) || !api.Response.TrimStart().StartsWith('{')) return null;
        try
        {
            using var json = JsonDocument.Parse(api.Response);
            foreach (var name in new[] { "detail", "title" })
                if (json.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                    && value.GetString() is { Length: > 0 } text)
                    return text;
        }
        catch (JsonException) { }
        return null;
    }

    private static bool Mentions(SocialApiException api, string word) =>
        (api.Response ?? "").Contains(word, StringComparison.OrdinalIgnoreCase);

    private static string? FirstLine(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Split('\n', 2)[0].Trim();

    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);

    /// <summary>The signed-in user's id (the token's subject), once <see cref="LoadNamesAsync"/> ran.</summary>
    protected string? Me { get; set; }

    /// <summary>Looks up the display names of these user ids (one call for a page's ids; it never throws), so <see cref="Who"/> shows people by name.</summary>
    protected async Task LoadNamesAsync(IEnumerable<string?> userIds)
    {
        if (Me is null)
        {
            var user = (await Auth.GetAuthenticationStateAsync()).User;
            Me = user.FindFirst("sub")?.Value ?? user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "";
        }
        var wanted = userIds.Where(id => !string.IsNullOrWhiteSpace(id) && !_names.ContainsKey(id!)).Distinct().OfType<string>().ToList();
        if (wanted.Count == 0) return;
        foreach (var (id, name) in await UserNames.ResolveAsync(wanted)) _names[id] = name;
    }

    private const char LeftToRight = (char)0x2066, PopDirection = (char)0x2069; // Unicode LRI and PDI

    /// <summary>A person's label: their name, "you" for the signed-in user, or the start of the id as a left-to-right run for an id that is not a member.</summary>
    protected string Who(string? userId) => userId switch
    {
        null or "" => "",
        _ when userId == Me => _names.TryGetValue(userId, out var mine) ? L["{0} (you)", mine] : L["you"],
        _ => _names.TryGetValue(userId, out var name) ? name : L["unknown user ({0})", LeftToRight + (userId.Length > 8 ? userId[..8] + "…" : userId) + PopDirection]
    };

    protected static string When(DateTimeOffset? at) => at?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "";

    /// <summary>The label of a network key (the names are the networks' own).</summary>
    protected string NetworkName(string network) => network switch
    {
        "telegram" => "Telegram",
        "facebook" => L["Facebook Page"],
        "youtube" => "YouTube",
        "x" => "X",
        "instagram" => "Instagram",
        "linkedin" => "LinkedIn",
        "tiktok" => "TikTok",
        _ => network
    };

    /// <summary>A chip's text and CSS tone for a status or state word from the API.</summary>
    protected (string Text, string Tone) Chip(string status) => status switch
    {
        "Connected" => (L["Connected"], "ok"),
        "NeedsReconnect" => (L["Needs reconnecting"], "warn"),
        "Disconnected" => (L["Disconnected"], "muted"),
        "Posting" => (L["Sending"], "warn"),
        "Posted" => (L["Posted"], "ok"),
        "Failed" => (L["Failed"], "error"),
        "Deleted" => (L["Deleted"], "muted"),
        "Draft" => (L["Draft"], "warn"),
        "Scheduled" => (L["Scheduled"], "warn"),
        "Cancelled" => (L["Cancelled"], "muted"),
        "PendingApproval" => (L["Waiting for approval"], "warn"),
        "Approved" => (L["Approved"], "ok"),
        _ => (status, "muted")
    };
}

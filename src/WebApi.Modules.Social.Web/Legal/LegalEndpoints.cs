using System.Text.Json.Serialization;
using soft.square.net.WebApi.Modules.Social.UseCases.Legal;

namespace soft.square.net.WebApi.Modules.Social.Web.Legal;

/// <summary>
/// The public, anonymous legal pages and Meta's data-deletion callback, under <c>/api/social/legal</c>. They are HTML (or Meta's small JSON answer), not part of the
/// OpenAPI document or the generated client, and they take no permission: what they show is the organisation's public details only. Each endpoint only binds
/// and sends the answer; the work is in <see cref="LegalPagesService"/> and <see cref="DataDeletionService"/>.
/// </summary>
internal static class LegalHttp
{
    public static string Origin(HttpRequest request) => $"{request.Scheme}://{request.Host}";

    /// <summary>The page with a strict content policy, no sniffing and no caching (the pages change with the organisation's data).</summary>
    public static IResult Html(HttpContext context, LegalPageResult page)
    {
        var headers = context.Response.Headers;
        headers["Content-Security-Policy"] = LegalPageRenderer.ContentSecurityPolicy;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Cache-Control"] = "no-store";
        if (page.StatusCode == StatusCodes.Status503ServiceUnavailable) headers["Retry-After"] = "3600";
        return Results.Content(page.Html, "text/html; charset=utf-8", System.Text.Encoding.UTF8, page.StatusCode);
    }
}

/// <summary>GET /legal/privacy: the privacy policy (Arabic by default, <c>?lang=en</c> for English).</summary>
public sealed class GetPrivacyPage : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder legal) =>
        legal.MapGet("/privacy", HandleAsync).AllowAnonymous().ExcludeFromDescription().WithName("Social_PrivacyPage");

    public static async Task<IResult> HandleAsync(HttpContext context, LegalPagesService pages, string? lang, CancellationToken ct) =>
        LegalHttp.Html(context, await pages.PageAsync(LegalPageKind.Privacy, lang, LegalHttp.Origin(context.Request), ct));
}

/// <summary>GET /legal/terms: the terms of service.</summary>
public sealed class GetTermsPage : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder legal) =>
        legal.MapGet("/terms", HandleAsync).AllowAnonymous().ExcludeFromDescription().WithName("Social_TermsPage");

    public static async Task<IResult> HandleAsync(HttpContext context, LegalPagesService pages, string? lang, CancellationToken ct) =>
        LegalHttp.Html(context, await pages.PageAsync(LegalPageKind.Terms, lang, LegalHttp.Origin(context.Request), ct));
}

/// <summary>GET /legal/data-deletion: how to delete your data, and a form for the status of a request.</summary>
public sealed class GetDataDeletionPage : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder legal) =>
        legal.MapGet("/data-deletion", HandleAsync).AllowAnonymous().ExcludeFromDescription().WithName("Social_DataDeletionPage");

    public static async Task<IResult> HandleAsync(HttpContext context, LegalPagesService pages, string? lang, CancellationToken ct) =>
        LegalHttp.Html(context, await pages.PageAsync(LegalPageKind.DataDeletion, lang, LegalHttp.Origin(context.Request), ct));
}

/// <summary>GET /legal/data-deletion/status?code=: the status of one request (404 for a code nobody was given).</summary>
public sealed class GetDeletionStatusPage : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder legal) =>
        legal.MapGet("/data-deletion/status", HandleAsync).AllowAnonymous().ExcludeFromDescription().WithName("Social_DataDeletionStatusPage");

    public static async Task<IResult> HandleAsync(HttpContext context, DataDeletionService deletions, string? code, string? lang, CancellationToken ct) =>
        LegalHttp.Html(context, await deletions.StatusPageAsync(code, lang, LegalHttp.Origin(context.Request), ct));
}

/// <summary>
/// POST /legal/meta/data-deletion: Meta's data-deletion request callback (the "Data Deletion Request URL" of the Meta app). Meta posts the form field
/// <c>signed_request</c>; a correctly signed one is queued and answered with <c>{"url", "confirmation_code"}</c>. Anything else is refused and nothing is stored.
/// </summary>
public sealed class ReceiveMetaDeletion : IEndpoint
{
    public const int MaxBody = 8192;

    /// <summary>What Meta expects back.</summary>
    public sealed record Receipt([property: JsonPropertyName("url")] string Url, [property: JsonPropertyName("confirmation_code")] string ConfirmationCode);

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder legal) =>
        legal.MapPost("/meta/data-deletion", HandleAsync).AllowAnonymous().ExcludeFromDescription().WithName("Social_MetaDataDeletion");

    public static async Task<IResult> HandleAsync(HttpContext context, DataDeletionService deletions, CancellationToken ct)
    {
        var request = context.Request;
        context.Response.Headers["Cache-Control"] = "no-store";
        if (!request.HasFormContentType) return Results.Problem("Send the form field signed_request.", statusCode: StatusCodes.Status415UnsupportedMediaType);
        if (request.ContentLength is not { } length || length > MaxBody) return Results.Problem("The request is not accepted.", statusCode: StatusCodes.Status413PayloadTooLarge);

        var form = await request.ReadFormAsync(ct);
        var answer = await deletions.ReceiveMetaAsync(form["signed_request"].ToString(), LegalHttp.Origin(request), ct);
        return answer.Outcome switch
        {
            ReceiveOutcome.Accepted => Results.Json(new Receipt(answer.Receipt!.StatusUrl, answer.Receipt.Code)),
            ReceiveOutcome.NotConfigured => Results.Problem("Facebook is not set up on this platform.", statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => Results.Problem("The signed request is not valid.", statusCode: StatusCodes.Status400BadRequest)
        };
    }
}

/// <summary>
/// POST /legal/meta/deauthorize: Meta's deauthorize callback (the "Deauthorize Callback URL" of the Meta app), called when a person removes the app. A correctly signed
/// request disconnects that person's accounts and answers 200 (also for a person nobody knows); anything else is refused (400) and nothing changes.
/// </summary>
public sealed class ReceiveMetaDeauthorize : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder legal) =>
        legal.MapPost("/meta/deauthorize", HandleAsync).AllowAnonymous().ExcludeFromDescription().WithName("Social_MetaDeauthorize");

    public static async Task<IResult> HandleAsync(HttpContext context, DeauthorizationService deauthorization, CancellationToken ct)
    {
        var request = context.Request;
        context.Response.Headers["Cache-Control"] = "no-store";
        if (!request.HasFormContentType) return Results.Problem("Send the form field signed_request.", statusCode: StatusCodes.Status415UnsupportedMediaType);
        if (request.ContentLength is not { } length || length > ReceiveMetaDeletion.MaxBody) return Results.Problem("The request is not accepted.", statusCode: StatusCodes.Status413PayloadTooLarge);

        var form = await request.ReadFormAsync(ct);
        return await deauthorization.ReceiveMetaAsync(form["signed_request"].ToString(), ct) switch
        {
            DeauthorizeOutcome.Done => Results.Json(new { }),
            DeauthorizeOutcome.NotConfigured => Results.Problem("Facebook is not set up on this platform.", statusCode: StatusCodes.Status503ServiceUnavailable),
            DeauthorizeOutcome.Failed => Results.Problem("Try again later.", statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => Results.Problem("The signed request is not valid.", statusCode: StatusCodes.Status400BadRequest)
        };
    }
}

/// <summary>
/// POST /legal/tiktok/webhook: TikTok's webhook (the callback URL in TikTok's developer portal), for its <c>authorization.removed</c> event: the person disconnected the app
/// from TikTok (or deleted their account). The <c>TikTok-Signature</c> header is checked before the body is read; a good one disconnects that person's accounts and answers
/// 200 (also for a person nobody knows); anything else is refused (400) and nothing changes.
/// </summary>
public sealed class ReceiveTikTokWebhook : IEndpoint
{
    public const int MaxBody = 8192;

    public static RouteHandlerBuilder Map(IEndpointRouteBuilder legal) =>
        legal.MapPost("/tiktok/webhook", HandleAsync).AllowAnonymous().ExcludeFromDescription().WithName("Social_TikTokWebhook");

    public static async Task<IResult> HandleAsync(HttpContext context, TikTokWebhookService webhook, CancellationToken ct)
    {
        var request = context.Request;
        context.Response.Headers["Cache-Control"] = "no-store";
        if (request.ContentLength is not { } length || length > MaxBody) return Results.Problem("The request is not accepted.", statusCode: StatusCodes.Status413PayloadTooLarge);

        string body;
        using (var reader = new StreamReader(request.Body, System.Text.Encoding.UTF8, false, 1024, leaveOpen: true)) body = await reader.ReadToEndAsync(ct);
        return await webhook.ReceiveAsync(request.Headers["TikTok-Signature"].ToString(), body, ct) switch
        {
            TikTokWebhookOutcome.Done => Results.Json(new { }),
            TikTokWebhookOutcome.NotConfigured => Results.Problem("TikTok is not set up on this platform.", statusCode: StatusCodes.Status503ServiceUnavailable),
            TikTokWebhookOutcome.Failed => Results.Problem("Try again later.", statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => Results.Problem("The signature is not valid.", statusCode: StatusCodes.Status400BadRequest)
        };
    }
}

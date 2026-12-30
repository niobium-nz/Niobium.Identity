using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Niobium.Platform;
using Niobium.Platform.Identity;

namespace Niobium.Identity.API;

/// <summary>HTTP contract for the coordinated app-login cutover. No legacy decoding or continuation state.</summary>
internal static class AppLoginHttp
{
    private const int MaximumBody = 64 * 1024;

    internal static async Task<IActionResult> AuthenticateAsync(HttpRequest request, Guid application,
        InteractiveAppLogin login, Func<CancellationToken, TOTPLoginLifecycle> createEmail, CancellationToken cancellationToken)
    {
        var response = request.HttpContext.Response;
        response.Headers.CacheControl = "no-store";
        // Functions invocation cancellation and the HTTP disconnect can arrive separately.
        // The operation store and every call into it must receive the same token.
        var abort = request.HttpContext.RequestAborted;
        using var linked = abort.CanBeCanceled && cancellationToken.CanBeCanceled && abort != cancellationToken
            ? CancellationTokenSource.CreateLinkedTokenSource(abort, cancellationToken) : null;
        var operation = linked?.Token ?? (abort.CanBeCanceled ? abort : cancellationToken);
        operation.ThrowIfCancellationRequested();
        try
        {
            return await DispatchAsync(request, application, login, createEmail, operation);
        }
        catch (OperationCanceledException) when (!operation.IsCancellationRequested)
        {
            // A provider may time out independently of the caller. Never retry a possible write.
            return new StatusCodeResult(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IActionResult> DispatchAsync(HttpRequest request, Guid application,
        InteractiveAppLogin login, Func<CancellationToken, TOTPLoginLifecycle> createEmail, CancellationToken cancellationToken)
    {
        var headers = request.Headers;
        if (application == Guid.Empty || !HttpMethods.IsPost(request.Method) || request.QueryString.HasValue ||
            headers.ContainsKey(Constants.IDTokenHeaderKey) || headers.ContainsKey("Content-Encoding") ||
            headers.ContentLength is < 0 or > MaximumBody ||
            (headers.ContainsKey("Content-Length") && (headers["Content-Length"].Count != 1 ||
                headers.ContentLength is null || headers.ContainsKey("Transfer-Encoding"))))
            return new BadRequestResult();

        if (headers.TryGetValue("Authorization", out var authorization))
        {
            if (authorization.Count != 1 || headers.ContentLength is > 0 ||
                await request.Body.ReadAsync(new byte[1], cancellationToken) != 0)
                return new BadRequestResult();

            if (!AuthenticationHeaderValue.TryParse(authorization[0], out var header) ||
                !string.Equals(header.Scheme, AuthenticationScheme.BearerLoginScheme, StringComparison.OrdinalIgnoreCase))
                return new BadRequestResult();
            if (string.IsNullOrWhiteSpace(header.Parameter) || header.Parameter.Length > MaximumBody ||
                header.Parameter.Any(c => char.IsWhiteSpace(c) || c == ','))
                return Reject(request);

            var validated = await login.ValidateBearerAsync(application, header.Parameter, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return validated switch
            {
                AppLoginCheckOutcome.Confirmed => new NoContentResult(),
                AppLoginCheckOutcome.Rejected => Reject(request),
                _ => new StatusCodeResult(StatusCodes.Status503ServiceUnavailable),
            };
        }

        if (headers.ContentType.Count != 1 || !MediaTypeHeaderValue.TryParse(request.ContentType, out var type) ||
            !string.Equals(type.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
            return new BadRequestResult();
        var charsets = type.Parameters.Where(p => string.Equals(p.Name, "charset", StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (charsets.Length > 1 || (charsets.Length == 1 &&
            !string.Equals(charsets[0].Value, "utf-8", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(charsets[0].Value, "\"utf-8\"", StringComparison.OrdinalIgnoreCase)))
            return new BadRequestResult();

        byte[] bytes = new byte[MaximumBody + 1];
        try
        {
            int size = await request.Body.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken);
            if (size is 0 or > MaximumBody || headers.ContentLength is long declared && size != declared)
                return new BadRequestResult();

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(bytes.AsMemory(0, size),
                    new JsonDocumentOptions { MaxDepth = 3, AllowDuplicateProperties = false });
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            {
                // Duplicate detection decodes property names. Invalid Unicode can
                // fail during this parse, before the shared request reader.
                return new BadRequestResult();
            }

            using (document)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = await login.AuthenticateAsync(application, document.RootElement, createEmail(cancellationToken),
                    request.GetRemoteIP(), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return Respond(request, result);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static UnauthorizedResult Reject(HttpRequest request)
    {
        request.DeliverChallenge(null, AuthenticationScheme.BearerLoginScheme);
        return new UnauthorizedResult();
    }

    private static IActionResult Respond(HttpRequest request, InteractiveAppLoginResult result)
    {
        if (result.Outcome == AppLoginCandidateOutcome.AssertionIssued && !string.IsNullOrWhiteSpace(result.Assertion))
        {
            request.DeliverToken(result.Assertion, AuthenticationScheme.BearerLoginScheme);
            return new OkResult();
        }
        return result.Outcome switch
        {
            AppLoginCandidateOutcome.Malformed => new BadRequestResult(),
            AppLoginCandidateOutcome.Rejected => Reject(request),
            AppLoginCandidateOutcome.Throttled => new StatusCodeResult(StatusCodes.Status429TooManyRequests),
            AppLoginCandidateOutcome.EmailDeliveryAccepted => new JsonResult(new { method = "email" })
                { StatusCode = StatusCodes.Status202Accepted },
            AppLoginCandidateOutcome.AuthenticatorRequested => new JsonResult(new { method = "authenticator" })
                { StatusCode = StatusCodes.Status403Forbidden },
            _ => new StatusCodeResult(StatusCodes.Status503ServiceUnavailable),
        };
    }
}

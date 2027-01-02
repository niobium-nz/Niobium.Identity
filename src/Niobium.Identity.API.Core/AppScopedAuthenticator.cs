using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Niobium.Identity.API;

/// <summary>App-scoped HTTP boundary. The held owning lifecycle stays internal to Core.</summary>
internal sealed class AppScopedAuthenticator(InteractiveAppLogin login,
    Func<CancellationToken, TOTPLoginLifecycle> createEmail) : IAuthenticator
{
    public Task<IActionResult> AuthenticateAsync(HttpRequest req, Guid application, CancellationToken cancellationToken)
        => AppLoginHttp.AuthenticateAsync(req, application, login, createEmail, cancellationToken);
}

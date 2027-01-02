using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;

namespace Niobium.Identity.API.Server
{
    public class Authenticate(IAuthenticator authenticator)
    {
        [Function(nameof(Authenticate))]
        public async Task<IActionResult> RunAsync(
            [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "applications/{application:guid}/auth")]
            HttpRequest req, Guid application,
            CancellationToken cancellationToken)
        {
            ReleaseMarker.Apply(req.HttpContext.Response);
            return await authenticator.AuthenticateAsync(req, application, cancellationToken);
        }
    }
}

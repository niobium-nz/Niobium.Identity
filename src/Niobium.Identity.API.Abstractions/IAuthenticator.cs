using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Niobium.Identity.API
{
    public interface IAuthenticator
    {
        Task<IActionResult> AuthenticateAsync(HttpRequest req, Guid application, CancellationToken cancellationToken);
    }
}

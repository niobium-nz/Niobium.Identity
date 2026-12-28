using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Niobium.Platform;

namespace Niobium.Identity.API;

public static partial class DependencyModule
{
    // The current named client is for Profile workload OIDC discovery only.
    // Preserve the existing hosted standard policy for metadata reads, but
    // do not select it by deployment name or retry an unsafe HTTP method.
    // This is not the interactive credential transport.
    internal static void AddIdentityDiscoveryClient(IServiceCollection services)
    {
        IHttpClientBuilder discovery = services.AddHttpClient(Constants.DefaultHttpClientName, httpClient =>
        {
            httpClient.BaseAddress = new Uri("https://login.microsoftonline.com/");
        }).ConfigureAutoRedirect(false);
        discovery.AddStandardResilienceHandler(options => options.Retry.DisableForUnsafeHttpMethods());
    }
}

using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.Hosting;
using Niobium.Identity.API;
using Niobium.Identity.API.Server;

// Retain only the actual process environment as the independent host identity input.
IdentityHostAuthority rawAuthority = IdentityHostAuthority.CaptureProcessEnvironment();

FunctionsApplication.CreateBuilder(args)
    .ConfigureFunctionsWebApplication()
    .AddIdentityAPI(rawAuthority)
    .UseIdentityAPI()
    .Build()
    .Run();

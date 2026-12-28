using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.Hosting;

namespace Niobium.Identity.API.Server;

internal static class IdentityStartup
{
    // This same path is composed in an isolated process regression. Only
    // its descriptor source is a fictional fixture there; never run a real
    // provider from that test. The actual worker always loads its package.
    internal static IHost BuildHost(string[] args, Func<IdentityHostAuthority, EmailDeliveryDescriptor> descriptor)
    {
        string phase = "raw-authority";
        try
        {
            IdentityHostAuthority raw = IdentityHostAuthority.CaptureProcessEnvironment();
            phase = "builder";
            var builder = FunctionsApplication.CreateBuilder(args);
            phase = "web";
            builder.ConfigureFunctionsWebApplication();
            phase = "composed-authority";
            IdentityHostAuthority authority = IdentityHostAuthority.Select(raw, builder.Configuration);
            phase = "descriptor";
            EmailDeliveryDescriptor delivery = descriptor(authority);
            phase = "registration";
            builder.AddIdentityAPI(authority, delivery);
            phase = "middleware";
            builder.UseIdentityAPI();
            phase = "host-build";
            return builder.Build();
        }
        catch
        {
            Report(phase);
            throw;
        }
    }

    internal static void Run(string[] args)
    {
        IHost host = BuildHost(args, EmailDeliveryDescriptor.Load);
        try
        {
            host.Run();
        }
        catch
        {
            Report("host-run");
            throw;
        }
    }

    private static void Report(string phase)
    {
        // Closed source-defined phases only. Do not log exception details,
        // host settings, identifiers or descriptor contents here.
        try
        {
            Console.Error.WriteLine("IdentityBootstrapV1:" + phase);
        }
#pragma warning disable CA1031 // A best-effort diagnostic must never replace the original startup failure.
        catch (Exception) { }
#pragma warning restore CA1031
    }
}

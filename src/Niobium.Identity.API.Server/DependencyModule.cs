using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Niobium.Platform.Functions;

namespace Niobium.Identity.API.Server
{
    internal static class DependencyModule
    {
        private sealed class ServerRegistration { }

        internal static TBuilder AddIdentityAPI<TBuilder>(this TBuilder builder)
            where TBuilder : IHostApplicationBuilder
        {
            if (!builder.Services.TryBeginModuleRegistration<ServerRegistration>())
                return builder;

            Platform.Functions.DependencyModule.AddPlatform(builder);
            builder.AddCore();
            builder.AddAppLogin();
            return builder;
        }

        public static TBuilder UseIdentityAPI<TBuilder>(this TBuilder builder) where TBuilder : IFunctionsWorkerApplicationBuilder
            => builder.UsePlatform();
    }
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Hosting;
using Niobium.Platform;
using Niobium.Platform.Functions;

namespace Niobium.Identity.API.Server
{
    internal static class DependencyModule
    {
        private static volatile bool used;

        private sealed record DeliveryRegistration(IdentityHostAuthority Authority, EmailDeliveryDescriptor Delivery);

        public static TBuilder AddIdentityAPI<TBuilder>(this TBuilder builder, IdentityHostAuthority rawAuthority)
             where TBuilder : IHostApplicationBuilder
        {
            IdentityHostAuthority authority = IdentityHostAuthority.Select(rawAuthority, builder.Configuration);
            return builder.AddIdentityAPI(authority, EmailDeliveryDescriptor.Load(authority));
        }

        internal static TBuilder AddIdentityAPI<TBuilder>(this TBuilder builder,
            IdentityHostAuthority authority, EmailDeliveryDescriptor delivery)
             where TBuilder : IHostApplicationBuilder
        {
            authority.RequireSame(builder.Configuration);
            delivery.RequireAuthority(authority);
            var previous = builder.Services.Where(d => d.ServiceType == typeof(DeliveryRegistration)).ToArray();
            DeliveryRegistration registration = new(authority, delivery);
            if (previous.Length != 0)
            {
                if (previous.Length != 1 || previous[0].ImplementationInstance is not DeliveryRegistration saved
                    || saved != registration)
                    throw new InvalidOperationException("Identity delivery authority changed during composition.");
                builder.AddCoreForAuthority(authority);
                return builder;
            }

            Platform.Functions.DependencyModule.AddPlatform(builder);
            builder.AddCoreForAuthority(authority);
            authority.RequireSame(builder.Configuration);
            builder.Services.AddSingleton(registration);
            builder.Services.AddSingleton<IEmailCodeSender>(_ => delivery.CreateSender(authority));
            return builder;
        }

        public static TBuilder UseIdentityAPI<TBuilder>(this TBuilder builder) where TBuilder : IFunctionsWorkerApplicationBuilder
        {
            if (used)
            {
                return builder;
            }

            used = true;

            builder.ToMiddlewareHost().UsePlatform();
            return builder;
        }
    }
}

using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Niobium.Platform.Functions;
using TableSettings = Niobium.Database.StorageTable.Constants;

namespace Niobium.Identity.API.Server
{
    internal static class DependencyModule
    {
        private sealed class ServerRegistration { }

        internal static TBuilder AddIdentityAPI<TBuilder>(this TBuilder builder)
            where TBuilder : IHostApplicationBuilder
            => builder.AddIdentityAPI(EmailDeliveryDescriptor.Load);

        internal static TBuilder AddIdentityAPI<TBuilder>(this TBuilder builder,
            Func<Guid?, EmailDeliveryDescriptor> loadDelivery) where TBuilder : IHostApplicationBuilder
        {
            if (!builder.Services.TryBeginModuleRegistration<ServerRegistration>())
                return builder;

            Platform.Functions.DependencyModule.AddPlatform(builder);
            builder.AddCore();

            // Keep the current packaged delivery policy bound to the selected workload
            // until the coordinated migration of the legacy fixture readers.
            string? client = builder.Configuration[TableSettings.ManagedIdentitySetting];
            Guid? workload = String.IsNullOrEmpty(client) ? null
                : Guid.TryParseExact(client, "D", out Guid id) && id != Guid.Empty ? id
                : throw new InvalidOperationException("Invalid Identity Table configuration.");
            EmailDeliveryDescriptor delivery = loadDelivery(workload);
            if (delivery.WorkloadClientId != workload)
                throw new InvalidOperationException("Identity email delivery configuration does not match the deployed authority.");
            builder.Services.AddSingleton(new EmailChallengeStoragePolicy(delivery.Mode == EmailDeliveryMode.OperatorAssisted));
            builder.Services.AddSingleton<IEmailCodeSender>(_ => delivery.CreateSender());
            return builder;
        }

        public static TBuilder UseIdentityAPI<TBuilder>(this TBuilder builder) where TBuilder : IFunctionsWorkerApplicationBuilder
            => builder.UsePlatform();
    }
}

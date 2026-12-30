using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Niobium.Messaging.ServiceBus;
using Niobium.Notification;
using BusSettings = Niobium.Messaging.ServiceBus.Constants;

namespace Niobium.Identity.API.Server;

internal sealed class NotificationQueueOptions : ServiceBusOptions;

internal static class AppLoginRegistration
{
    private sealed class Registration;

    // Held for the coordinated route and consumer cutover. The active host still uses its descriptor.
    internal static TBuilder AddAppLogin<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        var services = builder.Services;
        if (!services.TryBeginModuleRegistration<Registration>())
            return builder;

        var configuration = builder.Configuration;
        var queue = configuration.GetSection(nameof(NotificationQueueOptions));

        // The typed broker builds fresh options for each resolution. Check the same settings at
        // startup and on that path, before the factory can fall back to a default or delegated queue.
        void ConfigureNotification(ServiceBusOptions options)
        {
            queue.Bind(options);
            string? host = options.FullyQualifiedNamespace;
            string? client = configuration[BusSettings.ManagedIdentitySetting];
            if (string.IsNullOrEmpty(host) || !host.Contains('.') || host.EndsWith('.')
                || Uri.CheckHostName(host) != UriHostNameType.Dns || options.EnableInteractiveIdentity
                || options.Keys is { Count: > 0 } || client is not { Length: 36 }
                || !Guid.TryParseExact(client, "D", out var id) || id == Guid.Empty)
                throw new OptionsValidationException(Options.DefaultName, typeof(NotificationQueueOptions),
                    ["Invalid Identity Notification configuration."]);

            // An uncertain enqueue must not be repeated with the original relative lifetime.
            options.MaxRetries = 0;
        }

        // The builder overload can select a development broker that logs serialized credentials.
        Platform.ServiceBus.DependencyModule.AddMessaging(services, testMode: false);
        services.AddOptions<NotificationQueueOptions>().Configure(ConfigureNotification).ValidateOnStart();
        services.AddMessagingBroker<NotifyCommand>(testMode: false, options: ConfigureNotification);
        services.AddAppLoginHandlers();
        return builder;
    }
}

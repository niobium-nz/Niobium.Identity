using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using Niobium.Database.StorageTable;
using Niobium.Identity.API.Server;
using Niobium.Messaging;
using Niobium.Messaging.ServiceBus;
using Niobium.Notification;

namespace Niobium.Identity.API.Core.Tests;

public sealed partial class TOTPLoginLifecycleTests
{
    private const string NotificationNamespace = "NotificationQueueOptions:FullyQualifiedNamespace";
    private const string NotificationClient = "AzureWebJobsServiceBus:clientId";

    private static HostApplicationBuilder NotificationBuilder()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        var configuration = builder.Configuration;
        configuration["AZURE_FUNCTIONS_ENVIRONMENT"] = "Development";
        configuration["AzureWebJobsStorage:tableServiceUri"] = "https://data.example.invalid/";
        configuration["AzureWebJobsStorage:clientId"] = Guid.NewGuid().ToString("D");
        configuration["AzureWebJobsServiceBus:fullyQualifiedNamespace"] = "default.example.invalid";
        configuration[NotificationNamespace] = "notification.example.invalid";
        configuration[NotificationClient] = Guid.NewGuid().ToString("D");
        return builder.AddCore().AddAppLogin();
    }

    [TestMethod]
    [DataRow(NotificationNamespace, null)]
    [DataRow(NotificationNamespace, " ")]
    [DataRow(NotificationNamespace, "https://notification.example.invalid")]
    [DataRow(NotificationNamespace, "notification.example.invalid/path")]
    [DataRow(NotificationNamespace, "127.0.0.1")]
    [DataRow(NotificationNamespace, "@Microsoft.KeyVault(unresolved)")]
    [DataRow(NotificationClient, null)]
    [DataRow(NotificationClient, "malformed")]
    [DataRow(NotificationClient, "00000000-0000-0000-0000-000000000000")]
    [DataRow("NotificationQueueOptions:EnableInteractiveIdentity", "true")]
    [DataRow("NotificationQueueOptions:Keys:unused", "unexpected")]
    public async Task NotificationBindingRequiresItsOwnNamespaceAndNoninteractiveWorkload(string key, string? value)
    {
        var builder = NotificationBuilder();
        builder.Configuration[key] = value;
        using var host = builder.Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
        CollectionAssert.AreEqual(new[] { "Invalid Identity Notification configuration." }, error.Failures.ToArray());
        Assert.ThrowsExactly<OptionsValidationException>(() => host.Services.GetRequiredService<IMessagingBroker<NotifyCommand>>());
    }

    [TestMethod]
    public async Task NotificationBindingUsesTheTypedTransportEvenInDevelopmentAndChecksEveryResolution()
    {
        var builder = NotificationBuilder().AddAppLogin();
        Assert.AreEqual(1, builder.Services.Count(d => d.ServiceType == typeof(IMessagingBroker<NotifyCommand>)));
        Assert.AreEqual(1, builder.Services.Count(d => d.ServiceType == typeof(IDeliveredLoginChannel)));
        using var host = builder.Build();
        await host.StartAsync();
        var services = host.Services;
        var options = services.GetRequiredService<IOptions<NotificationQueueOptions>>().Value;
        Assert.AreEqual("notification.example.invalid", options.FullyQualifiedNamespace);
        Assert.IsFalse(options.EnableInteractiveIdentity);
        Assert.AreEqual(0, options.MaxRetries);
        Assert.IsNull(services.GetRequiredService<IOptions<ServiceBusOptions>>().Value.FullyQualifiedNamespace);
        // Resolution only. Never submit anything to either the SDK or a logging broker.
        var broker = services.GetRequiredService<IMessagingBroker<NotifyCommand>>();
        Assert.AreSame(typeof(ServiceBusOptions).Assembly, broker.GetType().Assembly);
        Assert.IsInstanceOfType<DeliveredNotificationChannel>(services.GetRequiredService<IDeliveredLoginChannel>());
        builder.Configuration[NotificationClient] = null;
        Assert.ThrowsExactly<OptionsValidationException>(() => services.GetRequiredService<IMessagingBroker<NotifyCommand>>());
        await host.StopAsync();
    }

    [TestMethod]
    public async Task NotificationBindingConnectsTheOperationFactoryAndOnlySendsToTheInjectedDouble()
    {
        var builder = NotificationBuilder();
        Mock<IAzureTableClientFactory> tables = new(MockBehavior.Strict);
        builder.Services.AddSingleton(tables.Object);
        CapturingNotificationBroker capture = new();
        builder.Services.AddSingleton<IMessagingBroker<NotifyCommand>>(capture);
        builder.Services.AddSingleton<TimeProvider>(new ManualClock { Now = Start });
        using var host = builder.Build();
        var services = host.Services;
        var login = services.GetRequiredService<InteractiveAppLogin>();
        var create = services.GetRequiredService<Func<CancellationToken, TOTPLoginLifecycle>>();
        Assert.AreNotSame(create(default), create(default));
        await Expect(login, create, Post("""{"logins":[]}"""), 400);
        // No proof configuration in the synthetic host. Even a valid request cannot issue.
        await Expect(login, create, Post(EmailBody(false)), 503);
        Assert.AreEqual(0, capture.Calls);
        tables.VerifyNoOtherCalls();

        var channel = services.GetRequiredService<IDeliveredLoginChannel>();
        var window = DeliveryWindow();
        Assert.AreEqual(LoginLifecycleDelivery.Accepted, await channel.DeliverAsync(App, Mailbox, window, FictionalCode, default));
        Assert.AreEqual(1, capture.Calls);
        Assert.AreEqual(window.OperationId, capture.Id);
        Assert.AreEqual(window.Deadline - Start, capture.Lifetime);
    }
}

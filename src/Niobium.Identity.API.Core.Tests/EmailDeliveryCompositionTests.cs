using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Niobium.Database.StorageTable;
using Niobium.Identity.API.Server;

namespace Niobium.Identity.API.Core.Tests;

[TestClass]
public sealed class EmailDeliveryCompositionTests
{
    private static readonly Guid TestWorkload = Guid.Parse("f0000000-1111-4444-8888-000000000001");
    private static readonly Guid ProdWorkload = Guid.Parse("f0000000-1111-4444-8888-000000000002");
    private const string TestDescriptor = """{"stage":"test","mode":"operator-assisted","namespace":null,"workloadClientId":"f0000000-1111-4444-8888-000000000001"}""";
    private const string ProdDescriptor = """{"stage":"prod","mode":"check-mailbox","namespace":"niobiumnotify-sb-prod.servicebus.windows.net","workloadClientId":"f0000000-1111-4444-8888-000000000002"}""";

    private static Dictionary<string, string?> Scope(string stage) => new()
    {
        ["WEBSITE_SITE_NAME"] = "niobiumidentity-func-" + stage,
        ["AZURE_FUNCTIONS_ENVIRONMENT"] = stage,
        ["AzureWebJobsStorage:tableServiceUri"] = "https://niobiumidentitystd" + stage + ".table.core.windows.net/",
        ["AzureWebJobsStorage:clientId"] = (stage == "test" ? TestWorkload : ProdWorkload).ToString("D")
    };

    private static IConfigurationRoot Configuration(Dictionary<string, string?> values)
        => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [TestMethod]
    public async Task Explicit_descriptor_selects_the_same_runtime_delivery_without_opening_a_provider()
    {
        IdentityHostAuthority test = IdentityHostAuthority.Capture(Configuration(Scope("test")));
        IdentityHostAuthority prod = IdentityHostAuthority.Capture(Configuration(Scope("prod")));
        EmailDeliveryDescriptor inspection = EmailDeliveryDescriptor.Parse(test, Encoding.UTF8.GetBytes(TestDescriptor));
        EmailDeliveryDescriptor mailbox = EmailDeliveryDescriptor.Parse(prod, Encoding.UTF8.GetBytes(ProdDescriptor));
        Assert.AreEqual(EmailDeliveryMode.OperatorAssisted, inspection.Mode);
        Assert.AreEqual(EmailDeliveryMode.CheckMailbox, mailbox.Mode);
        Assert.IsInstanceOfType<OperatorAssistedEmailCodeSender>(inspection.CreateSender(test));
        await inspection.CreateSender(test).SendAsync(Guid.NewGuid(), "invented@example.invalid", Guid.NewGuid(), "00000000", default);
        await using var sender = (NotificationEmailCodeSender)mailbox.CreateSender(prod);
        // Never send using a hosted adapter in a local test. The existing tests exercise its exact message.
        Assert.AreEqual("niobiumnotify-sb-prod.servicebus.windows.net", mailbox.Namespace);
    }

    [TestMethod]
    public void Missing_wrong_overridden_and_ambiguous_delivery_descriptors_are_rejected()
    {
        IdentityHostAuthority test = IdentityHostAuthority.Capture(Configuration(Scope("test")));
        IdentityHostAuthority prod = IdentityHostAuthority.Capture(Configuration(Scope("prod")));
        foreach (IdentityHostAuthority authority in new[] { test, prod })
            Assert.ThrowsExactly<InvalidOperationException>(() => EmailDeliveryDescriptor.Parse(authority, null));
        Assert.ThrowsExactly<InvalidOperationException>(() => EmailDeliveryDescriptor.Parse(prod, Encoding.UTF8.GetBytes(TestDescriptor)));
        Assert.ThrowsExactly<InvalidOperationException>(() => EmailDeliveryDescriptor.Parse(test, Encoding.UTF8.GetBytes(ProdDescriptor)));
        foreach (string bad in new[]
        {
            """{"stage":"test","mode":"check-mailbox","namespace":null,"workloadClientId":"f0000000-1111-4444-8888-000000000001"}""",
            """{"stage":"test","mode":"operator-assisted","namespace":"other.invalid","workloadClientId":"f0000000-1111-4444-8888-000000000001"}""",
            """{"stage":"test","mode":"operator-assisted","namespace":null,"workloadClientId":"f0000000-1111-4444-8888-000000000001","mode":"operator-assisted"}""",
            """{"stage":"test","mode":"operator-assisted","namespace":null,"workloadClientId":"f0000000-1111-4444-8888-000000000001","extra":true}""",
            """{"stage":"prod","mode":"check-mailbox","namespace":"other.invalid","workloadClientId":"f0000000-1111-4444-8888-000000000002"}"""
        })
        {
            var authority = bad.Contains("\"prod\"", StringComparison.Ordinal) ? prod : test;
            Assert.ThrowsExactly<InvalidOperationException>(() => EmailDeliveryDescriptor.Parse(authority, Encoding.UTF8.GetBytes(bad)));
        }
        Assert.ThrowsExactly<InvalidOperationException>(() => EmailDeliveryDescriptor.Parse(test, Encoding.UTF8.GetBytes(TestDescriptor.Replace(TestWorkload.ToString("D"), ProdWorkload.ToString("D"), StringComparison.Ordinal))));
        IdentityHostAuthority local = IdentityHostAuthority.Capture(Configuration([]));
        Assert.AreEqual(EmailDeliveryMode.Unavailable, EmailDeliveryDescriptor.Parse(local, null).Mode);
        Assert.ThrowsExactly<InvalidOperationException>(() => EmailDeliveryDescriptor.Parse(local, Encoding.UTF8.GetBytes(TestDescriptor)));
    }

    [TestMethod]
    public void Raw_host_and_composed_authority_cannot_be_selected_independently()
    {
        IConfigurationRoot raw = Configuration(Scope("test"));
        IConfigurationRoot wrong = Configuration(Scope("prod"));
        Assert.ThrowsExactly<InvalidOperationException>(() => IdentityHostAuthority.Select(IdentityHostAuthority.Capture(raw), wrong));
        IConfigurationRoot local = Configuration([]);
        Assert.ThrowsExactly<InvalidOperationException>(() => IdentityHostAuthority.Select(IdentityHostAuthority.Capture(local), raw));
        var mutable = Scope("test");
        foreach (var (key, value) in new (string, string?)[]
        {
            ("AzureWebJobsStorage:clientId", null),
            ("AzureWebJobsStorage:clientId", Guid.Empty.ToString("D")),
            ("StorageTableOptions:EnableInteractiveIdentity", "true"),
            ("StorageTableOptions:EnableInteractiveIdentity", "invalid"),
            ("ASPNETCORE_ENVIRONMENT", "prod"),
            ("AZURE_FUNCTIONS_ENVIRONMENT", "Development"),
            ("AZURE_FUNCTIONS_ENVIRONMENT", "Dev"),
            ("AZURE_FUNCTIONS_ENVIRONMENT", "LOCAL"),
            ("ASPNETCORE_ENVIRONMENT", "Development"),
            ("ASPNETCORE_ENVIRONMENT", "Dev"),
            ("ASPNETCORE_ENVIRONMENT", "Local")
        })
        {
            IConfigurationRoot invalid = Configuration(new Dictionary<string, string?>(mutable) { [key] = value });
            Assert.ThrowsExactly<InvalidOperationException>(() => IdentityHostAuthority.Capture(invalid));
        }
    }

    [TestMethod]
    public void Parsed_descriptor_requires_the_same_retained_scope_at_composition_and_sender_creation()
    {
        IdentityHostAuthority test = IdentityHostAuthority.Capture(Configuration(Scope("test")));
        IdentityHostAuthority prod = IdentityHostAuthority.Capture(Configuration(Scope("prod")));
        IdentityHostAuthority changedTest = IdentityHostAuthority.Capture(Configuration(
            new Dictionary<string, string?>(Scope("test")) { ["AzureWebJobsStorage:clientId"] = ProdWorkload.ToString("D") }));
        EmailDeliveryDescriptor inspection = EmailDeliveryDescriptor.Parse(test, Encoding.UTF8.GetBytes(TestDescriptor));
        EmailDeliveryDescriptor mailbox = EmailDeliveryDescriptor.Parse(prod, Encoding.UTF8.GetBytes(ProdDescriptor));
        Assert.ThrowsExactly<InvalidOperationException>(() => inspection.CreateSender(prod));
        Assert.ThrowsExactly<InvalidOperationException>(() => mailbox.CreateSender(test));
        Assert.ThrowsExactly<InvalidOperationException>(() => inspection.CreateSender(changedTest));
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(Scope("test"));
        Assert.ThrowsExactly<InvalidOperationException>(() => builder.AddIdentityAPI(test, mailbox));
        Assert.IsFalse(builder.Services.Any(d => d.ServiceType == typeof(IEmailCodeSender)));
        builder.AddIdentityAPI(test, inspection);
        Assert.AreEqual(1, builder.Services.Count(d => d.ServiceType == typeof(IEmailCodeSender)));
    }

    [TestMethod]
    public void Server_and_core_register_one_retained_delivery_and_storage_authority()
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(Scope("test"));
        IdentityHostAuthority authority = IdentityHostAuthority.Capture(builder.Configuration);
        var descriptor = EmailDeliveryDescriptor.Parse(authority, Encoding.UTF8.GetBytes(TestDescriptor));
        builder.AddIdentityAPI(authority, descriptor);
        builder.AddIdentityAPI(authority, descriptor);
        Assert.AreEqual(1, builder.Services.Count(d => d.ServiceType == typeof(IEmailCodeSender)));
        Assert.AreEqual(1, builder.Services.Count(d => d.ServiceType == typeof(EmailChallengeStoragePolicy)));

        foreach (var (name, value) in Scope("prod"))
            builder.Configuration[name] = value;
        IdentityHostAuthority wrong = IdentityHostAuthority.Capture(builder.Configuration);
        var mailbox = EmailDeliveryDescriptor.Parse(wrong, Encoding.UTF8.GetBytes(ProdDescriptor));
        Assert.ThrowsExactly<InvalidOperationException>(() => builder.AddIdentityAPI(wrong, mailbox));
        foreach (var (name, value) in Scope("test"))
            builder.Configuration[name] = value;
        using IHost host = builder.Build();
        Assert.IsInstanceOfType<OperatorAssistedEmailCodeSender>(host.Services.GetRequiredService<IEmailCodeSender>());
        Assert.IsTrue(host.Services.GetRequiredService<EmailChallengeStoragePolicy>().Inspect);
    }

    [TestMethod]
    public async Task Actual_signed_table_factory_retains_selected_authority_after_configuration_reload()
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(Scope("test"));
        IdentityHostAuthority authority = IdentityHostAuthority.Capture(builder.Configuration);
        builder.AddCoreForAuthority(authority);
        using IHost host = builder.Build();
        IAzureTableClientFactory retained = host.Services.GetRequiredService<IAzureTableClientFactory>();
        Uri approved = new("https://niobiumidentitystdtest.table.core.windows.net/");
        Assert.AreEqual(approved, (await retained.CreateClientAsync([], "Login")).Uri);
        foreach (var (name, value) in Scope("prod"))
            builder.Configuration[name] = value;
        Assert.AreEqual(approved, (await retained.CreateClientAsync([], "Login")).Uri);
        Assert.ThrowsExactly<InvalidOperationException>(() => host.Services.GetRequiredService<IAzureTableClientFactory>());
    }

    [TestMethod]
    public void Effective_table_options_cannot_redirect_the_shared_factory_after_composition()
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(Scope("test"));
        builder.AddCoreForAuthority(IdentityHostAuthority.Capture(builder.Configuration));
        using IHost host = builder.Build();
        host.Services.GetRequiredService<IOptions<StorageTableOptions>>().Value.FullyQualifiedDomainName =
            "https://niobiumidentitystdprod.table.core.windows.net/";
        Assert.ThrowsExactly<InvalidOperationException>(() => host.Services.GetRequiredService<IAzureTableClientFactory>());
    }
}

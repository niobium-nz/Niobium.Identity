using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Niobium.Database.StorageTable;

namespace Niobium.Identity.API.Core.Tests;

[TestClass]
public sealed class ProfileEnvironmentTests
{
    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [TestMethod]
    public void Only_explicit_trusted_client_settings_grant_service_wide_access()
    {
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        Dictionary<string, string?> values = new()
        {
            ["IDENTITYAPIOPTIONS:TENANTID"] = Guid.NewGuid().ToString(),
            ["IDENTITYAPIOPTIONS:APPLICATIONID"] = Guid.NewGuid().ToString(),
            ["IDENTITYAPIOPTIONS:PROFILEWORKLOADCLIENTS:0:CLIENTID"] = Guid.NewGuid().ToString(),
            ["IDENTITYAPIOPTIONS:PROFILEWORKLOADCLIENTS:0:CANREAD"] = "true",
            ["IDENTITYAPIOPTIONS:PROFILEWORKLOADCLIENTS:0:PROFILETENANTS:0"] = Guid.NewGuid().ToString()
        };
        IdentityAPIOptions Bind() => Configuration(values).GetRequiredSection(nameof(IdentityAPIOptions)).Get<IdentityAPIOptions>()!;
        Assert.IsFalse(Bind().HasValidProfilePolicy());

        values["IDENTITYAPIOPTIONS:TRUSTEDPROFILECLIENTS:0:CLIENTID"] = first.ToString();
        values["IDENTITYAPIOPTIONS:TRUSTEDPROFILECLIENTS:0:CANREAD"] = "true";
        values["IDENTITYAPIOPTIONS:TRUSTEDPROFILECLIENTS:1:CLIENTID"] = second.ToString();
        values["IDENTITYAPIOPTIONS:TRUSTEDPROFILECLIENTS:1:CANWRITE"] = "true";
        IdentityAPIOptions bound = Bind();
        Assert.IsTrue(bound.HasValidProfilePolicy());
        CollectionAssert.AreEqual(new[] { first, second }, bound.TrustedProfileClients.Select(c => c.ClientId).ToArray());
        Assert.IsFalse(bound.TrustedProfileClients[0].CanWrite);
        Assert.IsFalse(bound.TrustedProfileClients[1].CanRead);
        values["IDENTITYAPIOPTIONS:TRUSTEDPROFILECLIENTS:1:CLIENTID"] = first.ToString();
        Assert.IsFalse(Bind().HasValidProfilePolicy());
    }

    private static HostApplicationBuilder Builder()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration["WEBSITE_SITE_NAME"] = "new-site";
        builder.Configuration["AzureWebJobsStorage:tableServiceUri"] = "https://fixture.example.invalid/";
        builder.Configuration["AzureWebJobsStorage:clientId"] = Guid.NewGuid().ToString("D");
        return builder;
    }

    [TestMethod]
    [DataRow("AzureWebJobsStorage:tableServiceUri", null)]
    [DataRow("AzureWebJobsStorage:tableServiceUri", "http://example.invalid/")]
    [DataRow("AzureWebJobsStorage:tableServiceUri", "https://example.invalid/table")]
    [DataRow("AzureWebJobsStorage:tableServiceUri", "https://example.invalid/?query")]
    [DataRow("AzureWebJobsStorage:tableServiceUri", "@Microsoft.KeyVault(unresolved)")]
    [DataRow("AzureWebJobsStorage:clientId", null)]
    [DataRow("AzureWebJobsStorage:clientId", "malformed")]
    [DataRow("AzureWebJobsStorage:clientId", "00000000-0000-0000-0000-000000000000")]
    [DataRow("StorageTableOptions:FullyQualifiedDomainName", "another.example.invalid")]
    [DataRow("StorageTableOptions:EnableInteractiveIdentity", "true")]
    public async Task Invalid_or_ambiguous_settings_stop_the_host_before_storage(string key, string? value)
    {
        var builder = Builder();
        builder.Configuration[key] = value;
        using var host = builder.AddCore().Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
        CollectionAssert.AreEqual(new[] { "Invalid Identity Table configuration." }, error.Failures.ToArray());
    }

    [TestMethod]
    public async Task Service_registration_uses_the_composed_provider_and_framework_cache()
    {
        var builder = Builder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AzureWebJobsStorage:tableServiceUri"] = "https://selected.example.invalid/",
            ["StorageTableOptions:ReportSemanticFailures"] = "false"
        });
        using var host = builder.AddCore().AddCore().Build();
        var factory = host.Services.GetRequiredService<IAzureTableClientFactory>();
        Assert.IsTrue(factory.ReportSemanticFailures);
        Assert.IsTrue(factory.GuaranteesSingleAttemptWrites);
        var selected = await factory.CreateClientAsync([DatabasePermissions.Query], "Profile");
        Assert.AreEqual(new Uri("https://selected.example.invalid/"), selected.Uri);
        Assert.AreSame(selected, await factory.CreateClientAsync([DatabasePermissions.Query], "Profile"));
        builder.Configuration["AzureWebJobsStorage:tableServiceUri"] = "https://updated.example.invalid/";
        var updated = await factory.CreateClientAsync([DatabasePermissions.Query], "Profile");
        Assert.AreEqual(new Uri("https://updated.example.invalid/"), updated.Uri);
        Assert.AreNotSame(selected, updated);
    }
}

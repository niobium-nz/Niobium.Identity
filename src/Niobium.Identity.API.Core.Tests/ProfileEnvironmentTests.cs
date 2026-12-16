using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Niobium.Identity.API.Core.Tests;

[TestClass]
public sealed class ProfileEnvironmentTests
{
    private static Dictionary<string, string?> Environment(string stage) => new()
    {
        ["WEBSITE_SITE_NAME"] = "niobiumidentity-func-" + stage,
        ["AZURE_FUNCTIONS_ENVIRONMENT"] = stage,
        ["AzureWebJobsStorage:tableServiceUri"] = "https://niobiumidentitystd" + stage + ".table.core.windows.net/"
    };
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

    [TestMethod]
    [DataRow("test", "prod")] [DataRow("prod", "test")]
    public void Known_sites_require_their_own_effective_Table_endpoint(string stage, string other)
    {
        var config = Environment(stage);
        ProfileEnvironmentBoundary.RequireSameEnvironment(Configuration(config));
        config.Remove("AZURE_FUNCTIONS_ENVIRONMENT"); // Site pin also applies without a tier label.
        ProfileEnvironmentBoundary.RequireSameEnvironment(Configuration(config));
        config["StorageTableOptions:FullyQualifiedDomainName"] = "niobiumidentitystd" + stage + ".table.core.windows.net";
        ProfileEnvironmentBoundary.RequireSameEnvironment(Configuration(config));
        foreach (string wrong in new[] { "https://niobiumidentitystd" + other + ".table.core.windows.net",
            "http://niobiumidentitystd" + stage + ".table.core.windows.net", config["AzureWebJobsStorage:tableServiceUri"] + "other",
            "https://another.example.invalid", "", "@Microsoft.KeyVault(not-a-routing-target)" })
        {
            config["StorageTableOptions:FullyQualifiedDomainName"] = wrong;
            Assert.ThrowsExactly<InvalidOperationException>(() => ProfileEnvironmentBoundary.RequireSameEnvironment(Configuration(config)));
        }
        config["StorageTableOptions:FullyQualifiedDomainName"] = "niobiumidentitystd" + stage + ".table.core.windows.net";
        config["AzureWebJobsStorage:tableServiceUri"] = "https://niobiumidentitystd" + other + ".table.core.windows.net/";
        Assert.ThrowsExactly<InvalidOperationException>(() => ProfileEnvironmentBoundary.RequireSameEnvironment(Configuration(config)));
    }

    [TestMethod]
    public void Only_unhosted_local_config_may_skip_the_reviewed_map()
    {
        ProfileEnvironmentBoundary.RequireSameEnvironment(Configuration([]));
        ProfileEnvironmentBoundary.RequireSameEnvironment(Configuration(new() { ["AZURE_FUNCTIONS_ENVIRONMENT"] = "Development" }));
        Assert.ThrowsExactly<InvalidOperationException>(() => ProfileEnvironmentBoundary.RequireSameEnvironment(
            Configuration(new() { ["AZURE_FUNCTIONS_ENVIRONMENT"] = "test" })));
        foreach (string key in new[] { "AzureWebJobsStorage:tableServiceUri", "StorageTableOptions:FullyQualifiedDomainName" })
        {
            ProfileEnvironmentBoundary.RequireSameEnvironment(Configuration(new() { [key] = "http://127.0.0.1:10002/devstoreaccount1" }));
            foreach (string endpoint in new[] { "niobiumidentitystdtest.table.core.windows.net", "https://niobiumidentitystdprod.table.core.windows.net:443/",
                "NIOBIUMIDENTITYSTDTEST.table.core.windows.net.:443/" })
                Assert.ThrowsExactly<InvalidOperationException>(() => ProfileEnvironmentBoundary.RequireSameEnvironment(Configuration(new() { [key] = endpoint })));
        }
        foreach (string key in new[] { "WEBSITE_SITE_NAME", "WEBSITE_HOSTNAME", "WEBSITE_INSTANCE_ID" })
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => ProfileEnvironmentBoundary.RequireSameEnvironment(Configuration(new() { [key] = "unknown" })));
        }
    }

    [TestMethod]
    public void Actual_core_registration_refuses_a_tier_mismatch_before_repository_registration()
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        var config = Environment("test");
        config["AZURE_FUNCTIONS_ENVIRONMENT"] = "prod";
        builder.Configuration.AddInMemoryCollection(config);
        Assert.ThrowsExactly<InvalidOperationException>(() => builder.AddCore());
    }
}

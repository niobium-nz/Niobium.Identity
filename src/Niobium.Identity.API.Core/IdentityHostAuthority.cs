using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Niobium.Database.StorageTable;
using TableConstants = Niobium.Database.StorageTable.Constants;

namespace Niobium.Identity.API;

/// <summary>The selected host/data authority; delivery configuration cannot change it.</summary>
public sealed record IdentityHostAuthority
{
    private IdentityHostAuthority(string? stage, string? tableUri, string? configuredTableUri,
        Guid? workloadClientId, bool interactive)
    {
        Stage = stage;
        TableUri = tableUri;
        ConfiguredTableUri = configuredTableUri;
        WorkloadClientId = workloadClientId;
        Interactive = interactive;
    }

    public string? Stage { get; }
    public Guid? WorkloadClientId { get; }
    private string? TableUri { get; }
    private string? ConfiguredTableUri { get; }
    private bool Interactive { get; }

    public static IdentityHostAuthority Capture(IConfiguration configuration)
    {
        string? stage = ProfileEnvironmentBoundary.GetStage(configuration);
        foreach (string key in new[] { "AZURE_FUNCTIONS_ENVIRONMENT", "ASPNETCORE_ENVIRONMENT" })
        {
            string? selector = configuration[key]?.Trim().ToLowerInvariant();
            if ((selector is "test" or "prod") && selector != stage
                || (stage != null && selector is ("development" or "dev" or "local")))
                throw InvalidAuthority();
        }

        string? selectorValue = configuration[TableConstants.ManagedIdentitySetting];
        Guid? workload = String.IsNullOrEmpty(selectorValue) ? null
            : Guid.TryParse(selectorValue, out Guid id) && id != Guid.Empty ? id : throw InvalidAuthority();
        string? interactiveValue = configuration["StorageTableOptions:EnableInteractiveIdentity"];
        bool interactive = interactiveValue == null ? false
            : bool.TryParse(interactiveValue, out bool value) ? value : throw InvalidAuthority();
        if (stage != null && (!workload.HasValue || interactive))
            throw InvalidAuthority();
        return new(stage, configuration[TableConstants.DefaultTableServiceUriSetting],
            configuration["StorageTableOptions:FullyQualifiedDomainName"], workload, interactive);
    }

    public static IdentityHostAuthority CaptureProcessEnvironment()
    {
        // Only non-secret authority selectors, not a copy of the entire process environment.
        string[] keys =
        [
            "WEBSITE_SITE_NAME", "WEBSITE_HOSTNAME", "WEBSITE_INSTANCE_ID",
            "AZURE_FUNCTIONS_ENVIRONMENT", "ASPNETCORE_ENVIRONMENT",
            TableConstants.DefaultTableServiceUriSetting, TableConstants.ManagedIdentitySetting,
            "StorageTableOptions:FullyQualifiedDomainName", "StorageTableOptions:EnableInteractiveIdentity"
        ];
        // Match the actual .NET environment provider's key normalization,
        // including case on Linux. Retain only these known non-secret
        // selector values; refuse multiple spellings for one selector.
        HashSet<string> selectors = new(keys, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string?> values = new(StringComparer.OrdinalIgnoreCase);
        foreach (string name in Environment.GetEnvironmentVariables().Keys)
        {
            string key = name.Replace("__", ":", StringComparison.Ordinal);
            if (selectors.Contains(key) && !values.TryAdd(key, Environment.GetEnvironmentVariable(name)))
                throw InvalidAuthority();
        }
        return Capture(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }

    public static IdentityHostAuthority Select(IdentityHostAuthority raw, IConfiguration composed)
    {
        IdentityHostAuthority selected = Capture(composed);
        // A development builder may add local options, but never acquire a hosted authority.
        if (raw.Stage == null ? selected.Stage != null : raw != selected)
            throw InvalidAuthority();
        return selected;
    }

    public void RequireSame(IConfiguration configuration)
    {
        if (Capture(configuration) != this)
            throw InvalidAuthority();
    }

    internal void RequireRegistered(IServiceCollection services)
    {
        var registrations = services.Where(d => d.ServiceType == typeof(IdentityHostAuthority)).ToArray();
        if (registrations.Length != 1 || registrations[0].ImplementationInstance is not IdentityHostAuthority previous
            || previous != this)
            throw InvalidAuthority();
    }

    internal void BindStorageFactory(IServiceCollection services)
    {
        // Keep the signed framework's actual Table factory and its cache. Its current 5.0.142
        // implementation otherwise reads the configured endpoint/client selector independently
        // when each client is created. Give that factory only the retained authority values.
        var descriptors = services.Where(d => d.ServiceType == typeof(IAzureTableClientFactory)).ToArray();
        if (descriptors.Length != 1 || descriptors[0].ImplementationType is not Type implementation
            || implementation.FullName != "Niobium.Database.StorageTable.AzureTableClientFactory"
            || descriptors[0].Lifetime != ServiceLifetime.Transient)
            throw InvalidAuthority();
        IConfiguration retained = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                [TableConstants.DefaultTableServiceUriSetting] = TableUri,
                [TableConstants.ManagedIdentitySetting] = WorkloadClientId?.ToString("D")
            }).Build();
        services.Remove(descriptors[0]);
        services.AddTransient<IAzureTableClientFactory>(provider =>
        {
            RequireSame(provider.GetRequiredService<IConfiguration>());
            StorageTableOptions current = provider.GetRequiredService<IOptions<StorageTableOptions>>().Value;
            if (!String.Equals(current.FullyQualifiedDomainName, ConfiguredTableUri, StringComparison.Ordinal)
                || Stage != null && current.EnableInteractiveIdentity)
                throw InvalidAuthority();
            StorageTableOptions pinned = new()
            {
                FullyQualifiedDomainName = ConfiguredTableUri,
                EnableInteractiveIdentity = Stage == null && current.EnableInteractiveIdentity,
                MaxRetries = current.MaxRetries,
                MaxDelay = current.MaxDelay,
                ConnectionIdleTimeout = current.ConnectionIdleTimeout
            };
            return (IAzureTableClientFactory)ActivatorUtilities.CreateInstance(provider, implementation,
                Options.Create(pinned), retained);
        });
    }

    private static InvalidOperationException InvalidAuthority()
        => new("Identity host and Table authority do not match the retained deployment.");
}

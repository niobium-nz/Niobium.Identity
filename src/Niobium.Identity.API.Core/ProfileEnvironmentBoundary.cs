using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Niobium.Identity.API;

/// <summary>Resolve the hosted provider from trusted deployment metadata, never from Host, JWT audience or a route ID.</summary>
public static class ProfileEnvironmentBoundary
{
    private sealed record Target(string FunctionApp, string DataAccount);
    private static readonly Lazy<Dictionary<string, Target>> Targets = new(() =>
    {
        using Stream resource = typeof(ProfileEnvironmentBoundary).Assembly.GetManifestResourceStream("Niobium.Identity.ProfileEnvironments.json")
            ?? throw new InvalidOperationException("Identity deployment map is missing.");
        return JsonSerializer.Deserialize<Dictionary<string, Target>>(resource, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Identity deployment map is invalid.");
    });

    public static void RequireSameEnvironment(IConfiguration configuration) => _ = GetStage(configuration);

    internal static string? GetStage(IConfiguration configuration)
    {
        string? site = configuration["WEBSITE_SITE_NAME"];
        // Bicep already declares test/prod here. Standard SDK values (e.g. Development)
        // are not tier identifiers: Azure's immutable site name remains authoritative.
        string? declaredStage = configuration["AZURE_FUNCTIONS_ENVIRONMENT"]?.ToLowerInvariant();
        string? stage = declaredStage is "test" or "prod" ? declaredStage : null;
        if (String.IsNullOrEmpty(site) && String.IsNullOrEmpty(stage)
            && String.IsNullOrEmpty(configuration["WEBSITE_INSTANCE_ID"]) && String.IsNullOrEmpty(configuration["WEBSITE_HOSTNAME"]))
        {
            // Local tooling may use an emulator or a distinct development account, never these live accounts.
            if (IsHostedAccount(configuration[Niobium.Database.StorageTable.Constants.DefaultTableServiceUriSetting])
                || IsHostedAccount(configuration["StorageTableOptions:FullyQualifiedDomainName"]))
                throw new InvalidOperationException("Local Identity configuration cannot use a TEST or production data account.");
            return null;
        }
        // Never infer a hosted target from a request, a token, or the environment label alone.
        Target? target = Targets.Value.Values.SingleOrDefault(t => String.Equals(t.FunctionApp, site, StringComparison.OrdinalIgnoreCase));
        if (target == null || (stage != null && (!Targets.Value.TryGetValue(stage, out Target? declared) || declared != target)))
            throw new InvalidOperationException("Identity deployment environment and Function App do not match.");

        string host = target.DataAccount + ".table.core.windows.net";
        string? fallback = configuration[Niobium.Database.StorageTable.Constants.DefaultTableServiceUriSetting];
        string? configured = configuration["StorageTableOptions:FullyQualifiedDomainName"];
        if (!IsAccountEndpoint(fallback, host, false) || (configured != null && !IsAccountEndpoint(configured, host, true)))
            throw new InvalidOperationException("Identity Table configuration does not match the hosted environment.");
        return Targets.Value.Single(pair => pair.Value == target).Key;
    }

    private static bool IsHostedAccount(string? value)
    {
        if (String.IsNullOrWhiteSpace(value)) return false;
        // A bare "hostname:port" is otherwise parsed as an absolute URI with hostname as its scheme.
        string absolute = value.Contains("://", StringComparison.Ordinal) ? value : "https://" + value;
        if (!Uri.TryCreate(absolute, UriKind.Absolute, out Uri? uri))
            return false;
        return Targets.Value.Values.Any(t => String.Equals(uri.IdnHost.TrimEnd('.'), t.DataAccount + ".table.core.windows.net",
            StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsAccountEndpoint(string? value, string host, bool allowBareHost) =>
        (allowBareHost && String.Equals(value, host, StringComparison.OrdinalIgnoreCase))
        || String.Equals(value, "https://" + host, StringComparison.OrdinalIgnoreCase)
        || String.Equals(value, "https://" + host + "/", StringComparison.OrdinalIgnoreCase);
}

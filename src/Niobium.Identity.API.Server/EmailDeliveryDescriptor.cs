using System.Text.Json;

namespace Niobium.Identity.API.Server;

internal enum EmailDeliveryMode { Unavailable, OperatorAssisted, CheckMailbox }

/// <summary>Non-secret values carried in the reviewed deployment package, not request or mutable runtime settings.</summary>
internal sealed record EmailDeliveryDescriptor
{
    private EmailDeliveryDescriptor(IdentityHostAuthority authority, EmailDeliveryMode mode, string? destination)
    {
        Authority = authority;
        Mode = mode;
        Namespace = destination;
    }

    private IdentityHostAuthority Authority { get; }
    internal EmailDeliveryMode Mode { get; }
    internal string? Namespace { get; }
    internal const string FileName = "identity-email-delivery.json";
    private const int MaximumBytes = 1024;
    internal static EmailDeliveryDescriptor Load(IdentityHostAuthority authority)
    {
        string path = Path.Combine(AppContext.BaseDirectory, FileName);
        if (!File.Exists(path))
            return Parse(authority, null);
        using FileStream stream = File.OpenRead(path);
        if (stream.Length is <= 0 or > MaximumBytes)
            throw InvalidDescriptor();
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
            throw InvalidDescriptor();
        return Parse(authority, bytes);
    }

    internal static EmailDeliveryDescriptor Parse(IdentityHostAuthority authority, ReadOnlyMemory<byte>? bytes)
    {
        if (authority.Stage == null && bytes == null)
            return new(authority, EmailDeliveryMode.Unavailable, null);
        if (authority.Stage == null || !bytes.HasValue || bytes.Value.Length is <= 0 or > MaximumBytes)
            throw InvalidDescriptor();

        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes.Value, new JsonDocumentOptions { MaxDepth = 2 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw InvalidDescriptor();
            Dictionary<string, JsonElement> properties = new(StringComparer.Ordinal);
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
                if (!properties.TryAdd(property.Name, property.Value))
                    throw InvalidDescriptor();
            if (properties.Count != 4 || !properties.TryGetValue("stage", out JsonElement stage)
                || stage.ValueKind != JsonValueKind.String || stage.GetString() != authority.Stage
                || !properties.TryGetValue("mode", out JsonElement mode) || mode.ValueKind != JsonValueKind.String
                || !properties.TryGetValue("namespace", out JsonElement destination)
                || !properties.TryGetValue("workloadClientId", out JsonElement workload)
                || workload.ValueKind != JsonValueKind.String
                || !Guid.TryParseExact(workload.GetString(), "D", out Guid client)
                || client == Guid.Empty || client != authority.WorkloadClientId)
                throw InvalidDescriptor();
            return mode.GetString() switch
            {
                "operator-assisted" when authority.Stage == "test" && destination.ValueKind == JsonValueKind.Null
                    => new(authority, EmailDeliveryMode.OperatorAssisted, null),
                "check-mailbox" when authority.Stage == "prod" && destination.ValueKind == JsonValueKind.String
                    && destination.GetString() == "niobiumnotify-sb-prod.servicebus.windows.net"
                    && authority.WorkloadClientId.HasValue
                    => new(authority, EmailDeliveryMode.CheckMailbox, destination.GetString()),
                _ => throw InvalidDescriptor()
            };
        }
        catch (JsonException)
        {
            throw InvalidDescriptor();
        }
    }

    internal void RequireAuthority(IdentityHostAuthority authority)
    {
        if (Authority != authority)
            throw InvalidDescriptor();
    }

    internal IEmailCodeSender CreateSender(IdentityHostAuthority authority)
    {
        RequireAuthority(authority);
        return Mode switch
        {
            EmailDeliveryMode.OperatorAssisted => new OperatorAssistedEmailCodeSender(),
            EmailDeliveryMode.CheckMailbox when Namespace != null && Authority.WorkloadClientId is Guid client
                => new NotificationEmailCodeSender(Namespace, client),
            _ => new UnavailableEmailCodeSender()
        };
    }

    private static InvalidOperationException InvalidDescriptor()
        => new("Identity email delivery configuration does not match the deployed authority.");
}

internal sealed class OperatorAssistedEmailCodeSender : IEmailCodeSender
{
    public Task SendAsync(Guid application, string mailbox, Guid challenge, string code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // The existing isolated Login fixture reader supplies the code privately.
        return Task.CompletedTask;
    }
}

internal sealed class UnavailableEmailCodeSender : IEmailCodeSender
{
    public Task SendAsync(Guid application, string mailbox, Guid challenge, string code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new IOException("Email delivery is not configured.");
    }
}

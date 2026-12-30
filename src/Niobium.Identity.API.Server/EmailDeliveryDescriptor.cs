using System.Text.Json;

namespace Niobium.Identity.API.Server;

internal enum EmailDeliveryMode { Unavailable, OperatorAssisted, CheckMailbox }

/// <summary>Non-secret values carried in the reviewed deployment package, not request or mutable runtime settings.</summary>
internal sealed record EmailDeliveryDescriptor
{
    private EmailDeliveryDescriptor(Guid? workloadClientId, EmailDeliveryMode mode, string? destination)
    {
        WorkloadClientId = workloadClientId;
        Mode = mode;
        Namespace = destination;
    }

    internal Guid? WorkloadClientId { get; }
    internal EmailDeliveryMode Mode { get; }
    internal string? Namespace { get; }
    internal const string FileName = "identity-email-delivery.json";
    private const int MaximumBytes = 1024;
    internal static EmailDeliveryDescriptor Load(Guid? workloadClientId)
    {
        string path = Path.Combine(AppContext.BaseDirectory, FileName);
        if (!File.Exists(path))
            return Parse(workloadClientId, null);
        using FileStream stream = File.OpenRead(path);
        if (stream.Length is <= 0 or > MaximumBytes)
            throw InvalidDescriptor();
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
            throw InvalidDescriptor();
        return Parse(workloadClientId, bytes);
    }

    internal static EmailDeliveryDescriptor Parse(Guid? workloadClientId, ReadOnlyMemory<byte>? bytes)
    {
        if (workloadClientId == null && bytes == null)
            return new(workloadClientId, EmailDeliveryMode.Unavailable, null);
        if (workloadClientId == null || !bytes.HasValue || bytes.Value.Length is <= 0 or > MaximumBytes)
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
                || stage.ValueKind != JsonValueKind.String
                || !properties.TryGetValue("mode", out JsonElement mode) || mode.ValueKind != JsonValueKind.String
                || !properties.TryGetValue("namespace", out JsonElement destination)
                || !properties.TryGetValue("workloadClientId", out JsonElement workload)
                || workload.ValueKind != JsonValueKind.String
                || !Guid.TryParseExact(workload.GetString(), "D", out Guid client)
                || client == Guid.Empty || client != workloadClientId)
                throw InvalidDescriptor();
            return mode.GetString() switch
            {
                "operator-assisted" when stage.GetString() == "test" && destination.ValueKind == JsonValueKind.Null
                    => new(workloadClientId, EmailDeliveryMode.OperatorAssisted, null),
                "check-mailbox" when stage.GetString() == "prod" && destination.ValueKind == JsonValueKind.String
                    && Uri.CheckHostName(destination.GetString()) == UriHostNameType.Dns
                    && destination.GetString()!.EndsWith(".servicebus.windows.net", StringComparison.OrdinalIgnoreCase)
                    => new(workloadClientId, EmailDeliveryMode.CheckMailbox, destination.GetString()),
                _ => throw InvalidDescriptor()
            };
        }
        catch (JsonException)
        {
            throw InvalidDescriptor();
        }
    }

    internal IEmailCodeSender CreateSender()
    {
        return Mode switch
        {
            EmailDeliveryMode.OperatorAssisted => new OperatorAssistedEmailCodeSender(),
            EmailDeliveryMode.CheckMailbox when Namespace != null && WorkloadClientId is Guid client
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

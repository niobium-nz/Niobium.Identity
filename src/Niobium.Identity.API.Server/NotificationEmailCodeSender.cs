using System.Text.Json;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Configuration;
using Niobium.Notification;

namespace Niobium.Identity.API.Server;

/// <summary>Send only to this tier's Notification queue. Local tests replace the sender.</summary>
public sealed class NotificationEmailCodeSender(IConfiguration configuration) : IEmailCodeSender, IAsyncDisposable
{
    public bool InspectInTest { get; } = String.Equals(configuration["WEBSITE_SITE_NAME"],
        "niobiumidentity-func-test", StringComparison.OrdinalIgnoreCase);

    private readonly Lazy<(ServiceBusClient Client, ServiceBusSender Queue)> connection = new(() =>
    {
        string? host = NamespaceFor(configuration["WEBSITE_SITE_NAME"]);
        if (host == null || !Guid.TryParse(configuration["AzureWebJobsStorage:clientId"], out Guid workload)
            || workload == Guid.Empty)
            throw new IOException("Email delivery is unavailable in this environment.");
        ServiceBusClient client = new(host, new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(workload.ToString("D"))));
        return (client, client.CreateSender("notifycommand"));
    });

    internal static string? NamespaceFor(string? site) => site?.ToLowerInvariant() switch
    {
        "niobiumidentity-func-prod" => "niobiumnotify-sb-prod.servicebus.windows.net",
        _ => null,
    };

    internal static ServiceBusMessage Build(Guid app, string mailbox, Guid challenge, string code)
    {
        string id = $"identity-email-{challenge:N}";
        NotifyCommand command = new()
        {
            ID = id, Tenant = app, Channel = "EmailVerification", Destination = mailbox,
            Parameters = new()
            {
                ["VerificationCode"] = code,
                ["ValidityMinutes"] = "10",
            },
        };
        return new ServiceBusMessage(JsonSerializer.Serialize(command, JsonSerializerOptions.Web))
        {
            MessageId = id, ContentType = "application/json", TimeToLive = TimeSpan.FromMinutes(10),
        };
    }

    public async Task SendAsync(Guid application, string mailbox, Guid challenge, string code, CancellationToken cancellationToken)
    {
        try
        {
            await connection.Value.Queue.SendMessageAsync(Build(application, mailbox, challenge, code), cancellationToken);
        }
        catch (Exception error) when (error is ServiceBusException or AuthenticationFailedException or UnauthorizedAccessException)
        {
            // Keep transport details out of the public error path.
            throw new IOException("Email delivery is unavailable.", error);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (connection.IsValueCreated)
        {
            await connection.Value.Queue.DisposeAsync();
            await connection.Value.Client.DisposeAsync();
        }
    }
}

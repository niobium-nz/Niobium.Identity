using System.Diagnostics;
using System.Text;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Niobium.Database.StorageTable;
using Niobium.Identity.API.Server;
using Niobium.Messaging;
using Niobium.Messaging.ServiceBus;
using Niobium.Notification;
using Niobium.Platform;
using Niobium.Platform.Functions;

namespace Niobium.Identity.API.Core.Tests;

[TestClass]
public sealed class EmailDeliveryCompositionTests
{
    private static readonly Guid TestWorkload = Guid.Parse("f0000000-1111-4444-8888-000000000001");
    private static readonly Guid ProdWorkload = Guid.Parse("f0000000-1111-4444-8888-000000000002");
    [TestMethod]
    public async Task Actual_functions_bootstrap_in_a_credential_free_process()
    {
        static string NotificationWorkload(string tier) => tier == "test"
            ? "f0000000-1111-4444-8888-000000000003" : "f0000000-1111-4444-8888-000000000004";
        static string NotificationNamespace(string tier) => $"notification-{tier}.example.invalid";
        const string fixtureKey = "IDENTITY_FUNCTIONS_BOOTSTRAP_FIXTURE";
        const string fixtureDirectoryKey = "IDENTITY_FUNCTIONS_BOOTSTRAP_FIXTURE_DIRECTORY";
        string? fixture = Environment.GetEnvironmentVariable(fixtureKey);
        if (fixture is "test" or "prod")
        {
            // MTP may set the working directory to the test assembly directory.
            // Use the parent's explicit private absolute temp directory instead.
            string? directory = Environment.GetEnvironmentVariable(fixtureDirectoryKey);
            Assert.IsNotNull(directory, "Missing isolated fixture directory.");
            Assert.IsTrue(Path.IsPathFullyQualified(directory), "Invalid isolated fixture directory.");
            string absolute = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            Assert.AreEqual(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())), absolute,
                "Isolated fixture directory differs from child temp root.");
            Assert.IsTrue(Directory.Exists(absolute), "Isolated fixture directory is absent.");
            string tier = fixture;
            var builder = FunctionsApplication.CreateBuilder([]).ConfigureFunctionsWebApplication();
            builder.AddIdentityAPI().UseIdentityAPI();
            IHost host = builder.Build();
            try
            {
                Assert.IsNull(host.Services.GetService<EmailChallengeStoragePolicy>());
                Assert.IsNull(host.Services.GetService<IEmailCodeSender>());
                Assert.IsNull(host.Services.GetService<IEmailRegistration>());
                Assert.IsInstanceOfType<AppScopedAuthenticator>(host.Services.GetRequiredService<IAuthenticator>());
                var tableFactory = host.Services.GetRequiredService<IAzureTableClientFactory>();
                Assert.IsTrue(tableFactory.ReportSemanticFailures);
                Assert.IsTrue(tableFactory.GuaranteesSingleAttemptWrites);
                var options = host.Services.GetRequiredService<IOptions<StorageTableOptions>>().Value;
                Assert.IsFalse(options.EnableInteractiveIdentity);
                Assert.AreEqual(3, options.MaxRetries);
                var configuration = host.Services.GetRequiredService<IConfiguration>();
                Assert.AreEqual((tier == "test" ? TestWorkload : ProdWorkload).ToString("D"),
                    configuration["AzureWebJobsStorage:clientId"]);
                // Both fixture contexts resolve exactly the same ordinary broker.
                // The invented selector is distinct from the Table fixture to
                // demonstrate independent configuration; infrastructure binds both.
                Assert.AreEqual(NotificationNamespace(tier), configuration["NotificationQueueOptions:FullyQualifiedNamespace"]);
                Assert.AreEqual(NotificationWorkload(tier), configuration["AzureWebJobsServiceBus:clientId"]);
                // Construct SDK clients only. No service request or token acquisition.
                Uri expected = new($"https://data-{tier}.example.invalid/");
                var read = await tableFactory.CreateClientAsync([DatabasePermissions.Query], "Login");
                var write = await tableFactory.CreateClientAsync([DatabasePermissions.Add], "Login");
                Assert.AreEqual(expected, read.Uri);
                Assert.AreEqual(expected, write.Uri);
                Assert.AreSame(write, await tableFactory.CreateClientAsync([DatabasePermissions.Update], "Login"));
                Assert.AreNotSame(read, write, "Mutation retry policy must have a separate SDK client.");
                Assert.IsNotNull(host.Services.GetRequiredService<FunctionMiddlewareAdaptor<ErrorHandlingMiddleware>>(),
                    "The actual Functions host must retain the shared typed failure boundary.");
                var broker = host.Services.GetRequiredService<IMessagingBroker<NotifyCommand>>();
                Assert.AreSame(typeof(ServiceBusOptions).Assembly, broker.GetType().Assembly);
                var queue = host.Services.GetRequiredService<IOptions<NotificationQueueOptions>>().Value;
                Assert.AreEqual(NotificationNamespace(tier), queue.FullyQualifiedNamespace);
                Assert.IsFalse(queue.EnableInteractiveIdentity);
                Assert.AreEqual(0, queue.MaxRetries);
                Assert.IsNotNull(host.Services.GetRequiredService<InteractiveAppLogin>());
                Assert.IsNotNull(host.Services.GetRequiredService<Func<CancellationToken, TOTPLoginLifecycle>>()(default));
                // Deliberately never start the host or invoke an actual sender or Table operation.
            }
            finally
            {
                if (host is IAsyncDisposable asyncHost) await asyncHost.DisposeAsync();
                else host.Dispose();
            }
            await using FileStream receipt = new(Path.Combine(absolute, "identity-bootstrap-fixture.receipt"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await receipt.WriteAsync(Encoding.UTF8.GetBytes("fixture-compiled:" + fixture));
            return;
        }

        Assert.IsNull(fixture, "Unexpected isolated fixture selector.");
        Assert.IsNull(Environment.GetEnvironmentVariable(fixtureDirectoryKey), "Unexpected isolated fixture directory.");

        // Invoke the same built test assembly with the installed runtime, not
        // an arbitrary testhost process or shell command.
        string runtime = new DirectoryInfo(Path.GetDirectoryName(typeof(object).Assembly.Location)!)
            .Parent!.Parent!.Parent!.FullName;
        string executable = Path.Combine(runtime, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        Assert.IsTrue(File.Exists(executable), "Missing installed .NET fixture runtime.");
        string filter = "FullyQualifiedName=" + typeof(EmailDeliveryCompositionTests).FullName
            + "." + nameof(Actual_functions_bootstrap_in_a_credential_free_process);
        foreach (string scenario in new[] { "test", "prod" })
        {
            string tier = scenario;
            string scratch = Path.Combine(Path.GetTempPath(), "identity-bootstrap-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            try
            {
                ProcessStartInfo start = new(executable)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = scratch
                };
                start.ArgumentList.Add(typeof(EmailDeliveryCompositionTests).Assembly.Location);
                start.ArgumentList.Add("--filter");
                start.ArgumentList.Add(filter);
                start.ArgumentList.Add("--minimum-expected-tests");
                start.ArgumentList.Add("1");
                start.ArgumentList.Add("--results-directory");
                start.ArgumentList.Add(scratch);
                start.Environment.Clear();
                start.Environment["DOTNET_ROOT"] = runtime;
                start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
                start.Environment["TESTINGPLATFORM_TELEMETRY_OPTOUT"] = "1";
                start.Environment["OTEL_TRACES_EXPORTER"] = "none";
                start.Environment["OTEL_LOGS_EXPORTER"] = "none";
                start.Environment["OTEL_METRICS_EXPORTER"] = "none";
                start.Environment["HOME"] = scratch;
                start.Environment["USERPROFILE"] = scratch;
                start.Environment["TMPDIR"] = scratch;
                start.Environment["TMP"] = scratch;
                start.Environment["TEMP"] = scratch;
                start.Environment[fixtureKey] = scenario;
                // Both fixture contexts receive ordinary inputs, never an
                // actual namespace, managed identity or signed-in service.
                start.Environment["NOTIFICATIONQUEUEOPTIONS__FULLYQUALIFIEDNAMESPACE"] = NotificationNamespace(tier);
                start.Environment["AZUREWEBJOBSSERVICEBUS__CLIENTID"] = NotificationWorkload(tier);
                start.Environment[fixtureDirectoryKey] = scratch;
                start.Environment["WEBSITE_SITE_NAME"] = "unfamiliar-fixture";
                start.Environment["AZURE_FUNCTIONS_ENVIRONMENT"] = tier == "test" ? "Development" : "Production";
                start.Environment["StorageTableOptions__MaxRetries"] = "3";
                start.Environment["AZUREWEBJOBSSTORAGE__TABLESERVICEURI"] =
                    $"https://data-{tier}.example.invalid/";
                start.Environment["AZUREWEBJOBSSTORAGE__CLIENTID"] =
                    (tier == "test" ? TestWorkload : ProdWorkload).ToString("D");
                start.Environment["Functions__Worker__HostEndpoint"] = "http://127.0.0.1:1";
                using Process child = Process.Start(start) ?? throw new InvalidOperationException("Missing fixture process.");
                Task<string> output = child.StandardOutput.ReadToEndAsync();
                Task<string> errors = child.StandardError.ReadToEndAsync();
                using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(60));
                try { await child.WaitForExitAsync(deadline.Token); }
                catch (OperationCanceledException)
                {
                    if (!child.HasExited) child.Kill(entireProcessTree: true);
                    await child.WaitForExitAsync();
                    Assert.Fail("Isolated Functions bootstrap fixture exceeded its deadline.");
                }
                await Task.WhenAll(output, errors);
                Assert.AreEqual(0, child.ExitCode, "Isolated Functions bootstrap failed.");
                string receipt = Path.Combine(scratch, "identity-bootstrap-fixture.receipt");
                Assert.IsTrue(File.Exists(receipt), "Isolated bootstrap fixture did not produce its explicit receipt.");
                Assert.AreEqual("fixture-compiled:" + scenario, await File.ReadAllTextAsync(receipt));
            }
            finally { Directory.Delete(scratch, recursive: true); }
        }
    }

    [TestMethod]
    public void Common_registration_is_idempotent_and_does_not_register_legacy_sender()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration["AzureWebJobsStorage:clientId"] = TestWorkload.ToString("D");
        builder.Configuration["AzureWebJobsStorage:tableServiceUri"] = "https://example.invalid/";
        builder.Configuration["AzureWebJobsServiceBus:clientId"] = ProdWorkload.ToString("D");
        builder.Configuration["NotificationQueueOptions:FullyQualifiedNamespace"] = "notification.example.invalid";
        builder.AddIdentityAPI().AddIdentityAPI();
        Assert.AreEqual(1, builder.Services.Count(d => d.ServiceType == typeof(IAuthenticator)));
        Assert.AreEqual(1, builder.Services.Count(d => d.ServiceType == typeof(IMessagingBroker<NotifyCommand>)));
        Assert.AreEqual(1, builder.Services.Count(d => d.ServiceType == typeof(IAzureTableClientFactory)));
        Assert.AreEqual(0, builder.Services.Count(d => d.ServiceType == typeof(IEmailCodeSender)));
        Assert.AreEqual(0, builder.Services.Count(d => d.ServiceType == typeof(EmailChallengeStoragePolicy)));
    }
}

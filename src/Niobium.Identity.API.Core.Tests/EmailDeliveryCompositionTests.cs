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
    private const string TestDescriptor = """{"stage":"test","mode":"operator-assisted","namespace":null,"workloadClientId":"f0000000-1111-4444-8888-000000000001"}""";
    private const string ProdDescriptor = """{"stage":"prod","mode":"check-mailbox","namespace":"fixture.servicebus.windows.net","workloadClientId":"f0000000-1111-4444-8888-000000000002"}""";

    [TestMethod]
    public async Task Explicit_descriptor_selects_the_same_runtime_delivery_without_opening_a_provider()
    {
        Guid test = TestWorkload;
        Guid prod = ProdWorkload;
        EmailDeliveryDescriptor inspection = EmailDeliveryDescriptor.Parse(test, Encoding.UTF8.GetBytes(TestDescriptor));
        EmailDeliveryDescriptor mailbox = EmailDeliveryDescriptor.Parse(prod, Encoding.UTF8.GetBytes(ProdDescriptor));
        Assert.AreEqual(EmailDeliveryMode.OperatorAssisted, inspection.Mode);
        Assert.AreEqual(EmailDeliveryMode.CheckMailbox, mailbox.Mode);
        Assert.IsInstanceOfType<OperatorAssistedEmailCodeSender>(inspection.CreateSender());
        await inspection.CreateSender().SendAsync(Guid.NewGuid(), "invented@example.invalid", Guid.NewGuid(), "00000000", default);
        await using var sender = (NotificationEmailCodeSender)mailbox.CreateSender();
        // Never send using a hosted adapter in a local test. The existing tests exercise its exact message.
        Assert.AreEqual("fixture.servicebus.windows.net", mailbox.Namespace);
    }

    [TestMethod]
    public async Task Actual_functions_bootstrap_in_a_credential_free_process()
    {
        static string NotificationWorkload(string tier) => tier == "test"
            ? "f0000000-1111-4444-8888-000000000003" : "f0000000-1111-4444-8888-000000000004";
        static string NotificationNamespace(string tier) => $"notification-{tier}.example.invalid";
        const string fixtureKey = "IDENTITY_FUNCTIONS_BOOTSTRAP_FIXTURE";
        const string fixtureDirectoryKey = "IDENTITY_FUNCTIONS_BOOTSTRAP_FIXTURE_DIRECTORY";
        string? fixture = Environment.GetEnvironmentVariable(fixtureKey);
        if (fixture is "test" or "prod" or "app-login-test" or "app-login-prod")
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
            bool compose = fixture is "app-login-test" or "app-login-prod";
            string tier = fixture is "test" or "app-login-test" ? "test" : "prod";
            string descriptor = tier == "test" ? TestDescriptor : ProdDescriptor;
            var builder = FunctionsApplication.CreateBuilder([]).ConfigureFunctionsWebApplication();
            builder.AddIdentityAPI(workload => EmailDeliveryDescriptor.Parse(workload, Encoding.UTF8.GetBytes(descriptor)))
                .UseIdentityAPI();
            if (compose)
                builder.AddAppLogin();
            IHost host = builder.Build();
            try
            {
                Assert.AreEqual(tier == "test", host.Services.GetRequiredService<EmailChallengeStoragePolicy>().Inspect);
                var sender = host.Services.GetRequiredService<IEmailCodeSender>();
                Assert.IsTrue(tier == "test" ? sender is OperatorAssistedEmailCodeSender : sender is NotificationEmailCodeSender);
                var tableFactory = host.Services.GetRequiredService<IAzureTableClientFactory>();
                Assert.IsTrue(tableFactory.ReportSemanticFailures);
                Assert.IsTrue(tableFactory.GuaranteesSingleAttemptWrites);
                var options = host.Services.GetRequiredService<IOptions<StorageTableOptions>>().Value;
                Assert.IsFalse(options.EnableInteractiveIdentity);
                Assert.AreEqual(3, options.MaxRetries);
                var configuration = host.Services.GetRequiredService<IConfiguration>();
                Assert.AreEqual((tier == "test" ? TestWorkload : ProdWorkload).ToString("D"),
                    configuration["AzureWebJobsStorage:clientId"]);
                // Staging ordinary settings does not register the held broker
                // or replace the descriptor-selected sender. The invented
                // selector is distinct from the Table fixture to demonstrate
                // independent configuration; infrastructure uses its existing
                // assigned identity for both settings.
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
                var broker = host.Services.GetService<IMessagingBroker<NotifyCommand>>();
                if (compose)
                {
                    Assert.IsNotNull(broker);
                    Assert.AreSame(typeof(ServiceBusOptions).Assembly, broker.GetType().Assembly);
                    var queue = host.Services.GetRequiredService<IOptions<NotificationQueueOptions>>().Value;
                    Assert.AreEqual(NotificationNamespace(tier), queue.FullyQualifiedNamespace);
                    Assert.IsFalse(queue.EnableInteractiveIdentity);
                    Assert.AreEqual(0, queue.MaxRetries);
                    Assert.IsNotNull(host.Services.GetRequiredService<InteractiveAppLogin>());
                    Assert.IsNotNull(host.Services.GetRequiredService<Func<CancellationToken, TOTPLoginLifecycle>>()(default));
                }
                else
                {
                    Assert.IsNull(broker);
                    Assert.IsNull(host.Services.GetService<IDeliveredLoginChannel>());
                }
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
        foreach (string scenario in new[] { "test", "prod", "app-login-test", "app-login-prod" })
        {
            string tier = scenario is "test" or "app-login-test" ? "test" : "prod";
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
                // Both legacy-only and held composition cases receive the
                // staged ordinary inputs, never an actual namespace or identity.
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
    public void Missing_wrong_overridden_and_ambiguous_delivery_descriptors_are_rejected()
    {
        Guid test = TestWorkload;
        Guid prod = ProdWorkload;
        foreach (Guid authority in new[] { test, prod })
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
        Guid? local = null;
        Assert.AreEqual(EmailDeliveryMode.Unavailable, EmailDeliveryDescriptor.Parse(local, null).Mode);
        Assert.ThrowsExactly<InvalidOperationException>(() => EmailDeliveryDescriptor.Parse(local, Encoding.UTF8.GetBytes(TestDescriptor)));
    }

    [TestMethod]
    public void Workload_must_match_the_package_and_registration_is_idempotent()
    {
        var delivery = EmailDeliveryDescriptor.Parse(TestWorkload, Encoding.UTF8.GetBytes(TestDescriptor));
        static HostApplicationBuilder Builder(Guid workload)
        {
            var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
            builder.Configuration["AzureWebJobsStorage:clientId"] = workload.ToString("D");
            builder.Configuration["AzureWebJobsStorage:tableServiceUri"] = "https://example.invalid/";
            return builder;
        }
        var wrong = Builder(ProdWorkload);
        Assert.ThrowsExactly<InvalidOperationException>(() => wrong.AddIdentityAPI(_ => delivery));
        Assert.IsFalse(wrong.Services.Any(d => d.ServiceType == typeof(IEmailCodeSender)));
        var correct = Builder(TestWorkload);
        correct.AddIdentityAPI(_ => delivery).AddIdentityAPI(_ => delivery);
        Assert.AreEqual(1, correct.Services.Count(d => d.ServiceType == typeof(IEmailCodeSender)));
        Assert.AreEqual(1, correct.Services.Count(d => d.ServiceType == typeof(EmailChallengeStoragePolicy)));
        Assert.AreEqual(1, correct.Services.Count(d => d.ServiceType == typeof(IAzureTableClientFactory)));
    }
}

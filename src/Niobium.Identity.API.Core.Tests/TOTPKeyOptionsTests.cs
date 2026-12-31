using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Niobium.Identity.API.Core.Tests;

[TestClass]
public sealed class TOTPKeyOptionsTests
{
    private static readonly Guid App = Guid.NewGuid();

    private static string FreshMaterial() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static IHost KeyHost(string? current, string? previous, int limit = 10)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration["AzureWebJobsStorage:tableServiceUri"] = "http://127.0.0.1:10002/devstoreaccount1";
        builder.Configuration["IdentityAPIOptions:SelfRegistrationLimitPerMinute"] = limit.ToString(System.Globalization.CultureInfo.InvariantCulture);

        // Exercise the real environment provider with isolated names, without modifying deployed settings.
        string prefix = $"SYNTHETIC_{Guid.NewGuid():N}_";
        string shared = prefix + "IDENTITYAPIOPTIONS__TOTPKEY";
        string legacy = prefix + "IDENTITYAPIOPTIONS__EMAILCODEKEY";
        try
        {
            if (current != null) Environment.SetEnvironmentVariable(shared, current);
            if (previous != null) Environment.SetEnvironmentVariable(legacy, previous);
            builder.Configuration.AddEnvironmentVariables(prefix);
            return builder.AddCore().Build();
        }
        finally
        {
            Environment.SetEnvironmentVariable(shared, null);
            Environment.SetEnvironmentVariable(legacy, null);
        }
    }

    private static void CheckContinuity(IHost issue, IHost verify)
    {
        byte[]? before = issue.Services.GetRequiredService<DeliveredLoginProofPolicy>().KeyFor(App);
        byte[]? after = verify.Services.GetRequiredService<DeliveredLoginProofPolicy>().KeyFor(App);
        Assert.IsNotNull(before);
        Assert.IsNotNull(after);
        Login row = new()
        {
            PartitionKey = Login.BuildPartitionKey(AuthenticationKind.Email, App.ToKey()),
            RowKey = "synthetic",
        };
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string? code = row.Issue(before, now, inspectInTest: false);
        Assert.IsNotNull(code);
        Assert.IsTrue(code.Length == 8 && code.All(char.IsAsciiDigit));
        Assert.IsTrue(row.IsActive(row.Challenge, now));
        Assert.IsTrue(row.TryConsume(after, code));
        Assert.IsFalse(row.IsActive(row.Challenge, now));
    }

    [TestMethod]
    public async Task LegacyChallengeSurvivesKeyRenameOverlapAndRollback()
    {
        string value = FreshMaterial();
        using var previous = KeyHost(null, value);
        using var overlap = KeyHost(value, value);
        using var current = KeyHost(value, null);
        await previous.StartAsync();
        await overlap.StartAsync();
        await current.StartAsync();
        CheckContinuity(previous, overlap);
        CheckContinuity(previous, current);
        CheckContinuity(overlap, current);
        CheckContinuity(current, previous);
        await current.StopAsync();
        await overlap.StopAsync();
        await previous.StopAsync();
    }

    [TestMethod]
    public void DeliveredCodesSurviveEitherDirectionAndStayBoundToTheirChannel()
    {
        string value = FreshMaterial();
        using var previous = KeyHost(null, value);
        using var overlap = KeyHost(value, value);
        using var current = KeyHost(value, null);
        var old = previous.Services.GetRequiredService<DeliveredLoginProofPolicy>();
        var both = overlap.Services.GetRequiredService<DeliveredLoginProofPolicy>();
        var next = current.Services.GetRequiredService<DeliveredLoginProofPolicy>();
        var now = DateTimeOffset.UtcNow;
        DeliveredLoginKey LoginFor(AuthenticationKind kind) =>
            new(Login.BuildPartitionKey(kind, App.ToKey()), Login.BuildRowKey("synthetic"));
        var email = LoginFor(AuthenticationKind.Email);
        var second = LoginFor(AuthenticationKind.SMS);
        foreach (var (issuer, reader) in new[] { (old, both), (old, next), (both, next), (next, old) })
        {
            foreach (var login in new[] { email, second })
            {
                var proof = issuer.Establish(login, now);
                Assert.IsNotNull(proof);
                Assert.IsTrue(proof.Code.Length == 6 && proof.Code.All(char.IsAsciiDigit));
                Assert.AreEqual(LoginLifecycleProof.Match,
                    reader.Check(login, proof.OperationId, proof.Code, proof.ProtectedVerifier));
                Assert.AreEqual(LoginLifecycleProof.Mismatch,
                    reader.Check(login == email ? second : email, proof.OperationId, proof.Code, proof.ProtectedVerifier));
            }
            Assert.IsNull(issuer.Establish(LoginFor(AuthenticationKind.Authenticator), now));
            Assert.IsNull(issuer.Establish(LoginFor(AuthenticationKind.Username), now));
        }
    }

    [TestMethod]
    public void FreshDeliveredKeyValidatesItsOwnProofNotOutstandingOldMaterial()
    {
        using var oldHost = KeyHost(null, FreshMaterial());
        using var newHost = KeyHost(FreshMaterial(), null);
        var previous = oldHost.Services.GetRequiredService<DeliveredLoginProofPolicy>();
        var current = newHost.Services.GetRequiredService<DeliveredLoginProofPolicy>();
        // The registered eight-digit path and the separately composed six-digit
        // policy both use the setting. Exercise each with synthetic, in-memory data.
        byte[]? oldKey = previous.KeyFor(App);
        byte[]? newKey = current.KeyFor(App);
        Assert.IsNotNull(oldKey);
        Assert.IsNotNull(newKey);
        Login oldRow = new()
        {
            PartitionKey = Login.BuildPartitionKey(AuthenticationKind.Email, App.ToKey()),
            RowKey = "synthetic",
        };
        string? oldCode = oldRow.Issue(oldKey, DateTimeOffset.UtcNow, inspectInTest: false);
        Assert.IsNotNull(oldCode);
        Assert.IsFalse(oldRow.TryConsume(newKey, oldCode));
        CheckContinuity(newHost, newHost);

        var login = new DeliveredLoginKey(Login.BuildPartitionKey(AuthenticationKind.Email, App.ToKey()),
            Login.BuildRowKey("synthetic"));
        var oldProof = previous.Establish(login, DateTimeOffset.UtcNow);
        var freshProof = current.Establish(login, DateTimeOffset.UtcNow);
        Assert.IsNotNull(oldProof);
        Assert.IsNotNull(freshProof);
        Assert.AreEqual(LoginLifecycleProof.Match, previous.Check(login, oldProof.OperationId, oldProof.Code, oldProof.ProtectedVerifier));
        Assert.AreEqual(LoginLifecycleProof.Mismatch, current.Check(login, oldProof.OperationId, oldProof.Code, oldProof.ProtectedVerifier));
        Assert.AreEqual(LoginLifecycleProof.Match, current.Check(login, freshProof.OperationId, freshProof.Code, freshProof.ProtectedVerifier));
    }

    [TestMethod]
    public async Task ConflictingBindingsFailStartupWithOnlyAFixedMessage()
    {
        string value = FreshMaterial();
        foreach (string conflicting in new[] { " ", FreshMaterial() })
        {
            using var host = KeyHost(value, conflicting);
            var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
            CollectionAssert.AreEqual(new[] { "Conflicting delivered-code key configuration." }, error.Failures.ToArray());
            Assert.IsFalse(error.ToString().Contains(value, StringComparison.Ordinal));
            if (!string.IsNullOrWhiteSpace(conflicting))
                Assert.IsFalse(error.ToString().Contains(conflicting, StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public void MissingOrInvalidMaterialNeverEnablesDelivery()
    {
        foreach (string? unusable in new[] { null, " ", new string('!', 44), Convert.ToBase64String(new byte[32]),
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(31)) })
        {
            using var shared = KeyHost(unusable, null);
            using var legacy = KeyHost(null, unusable);
            Assert.IsNull(shared.Services.GetRequiredService<DeliveredLoginProofPolicy>().KeyFor(App));
            Assert.IsNull(legacy.Services.GetRequiredService<DeliveredLoginProofPolicy>().KeyFor(App));
        }
    }

    [TestMethod]
    public void SharedSettingPreservesTheSingleWorkerBudgetAndAppRequirement()
    {
        string value = FreshMaterial();
        using var disabled = KeyHost(value, null, limit: 0);
        Assert.IsNull(disabled.Services.GetRequiredService<DeliveredLoginProofPolicy>().KeyFor(App));
        using var host = KeyHost(value, value, limit: 1);
        var policy = host.Services.GetRequiredService<DeliveredLoginProofPolicy>();
        Assert.AreSame(policy, host.Services.GetRequiredService<DeliveredLoginProofPolicy>());
        Assert.IsNull(policy.KeyFor(Guid.Empty));
        Assert.IsNotNull(policy.KeyFor(App));
        using var first = policy.Acquire();
        Assert.IsTrue(first?.IsAcquired);
        var otherCaller = host.Services.GetRequiredService<DeliveredLoginProofPolicy>();
        Assert.AreEqual(LoginLifecyclePermit.Limited, otherCaller.AcquireIssuancePermit());
    }
}

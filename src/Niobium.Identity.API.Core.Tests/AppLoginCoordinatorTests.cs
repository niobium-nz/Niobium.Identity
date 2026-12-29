using System.Text.Json;

namespace Niobium.Identity.API.Core.Tests;

public sealed partial class TOTPLoginLifecycleTests
{
    private const string FixtureUsername = "  invented-user ";
    private const string FixturePassword = "  invented phrase α😀\t";
    private const string FixtureFactor = "001234";

    private sealed class ExistingChecks : IExistingAppLoginChecks
    {
        internal readonly List<string> Calls = [];
        internal AppLoginScopeObservation Scope = new(App, AppLoginCheckOutcome.Confirmed);
        internal AppLoginPrimaryObservation Primary = new(App, AppLoginCheckOutcome.Confirmed, Candidate);
        internal AppLoginSubjectObservation ActiveUser = new(App, Candidate, AppLoginCheckOutcome.Confirmed);
        internal AppLoginPolicyObservation Policy = new(App, Candidate, AppLoginPolicyOutcome.PrimaryPermitted, AppLoginEnrollmentEvidence.Unknown);
        internal AppLoginSubjectObservation Factor = new(App, Candidate, AppLoginCheckOutcome.Confirmed);
        internal AppLoginAuditObservation Audit = new(App, Candidate, AppLoginAuditOutcome.RequiredWriteConfirmed);
        internal Action? AuditCallback;
        internal Action? AppObservedCallback;
        internal Action? PolicyCallback;
        private void Observe(string item, Guid application, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Assert.AreEqual(App, application); Calls.Add(item);
        }
        public Task<AppLoginScopeObservation> ObserveAppAsync(Guid application, CancellationToken cancellationToken)
        {
            Observe("app", application, cancellationToken); AppObservedCallback?.Invoke(); return Task.FromResult(Scope);
        }
        public Task<AppLoginPrimaryObservation> CheckUsernameAsync(Guid application, string identity, string credential, CancellationToken cancellationToken)
        {
            Observe("username", application, cancellationToken);
            Assert.AreEqual(FixtureUsername, identity); Assert.AreEqual(FixturePassword, credential);
            return Task.FromResult(Primary);
        }
        public Task<AppLoginSubjectObservation> ObserveActiveUserAsync(Guid application, Guid user, CancellationToken cancellationToken)
        {
            Observe("active", application, cancellationToken); Assert.AreEqual(Candidate, user); return Task.FromResult(ActiveUser);
        }
        public Task<AppLoginPolicyObservation> ObserveCurrentPolicyAsync(Guid application, Guid user, CancellationToken cancellationToken)
        {
            Observe("policy", application, cancellationToken); Assert.AreEqual(Candidate, user); PolicyCallback?.Invoke(); return Task.FromResult(Policy);
        }
        public Task<AppLoginSubjectObservation> CheckEnrolledAuthenticatorAsync(Guid application, Guid user, string credential, CancellationToken cancellationToken)
        {
            Observe("factor", application, cancellationToken); Assert.AreEqual(Candidate, user); Assert.AreEqual(FixtureFactor, credential);
            return Task.FromResult(Factor);
        }
        public Task<AppLoginAuditObservation> CompleteExistingAuditAsync(Guid application, Guid user, CancellationToken cancellationToken)
        {
            Observe("audit", application, cancellationToken); Assert.AreEqual(Candidate, user); AuditCallback?.Invoke(); return Task.FromResult(Audit);
        }
    }

    private static string UsernameBody(bool pair = false, bool reverse = false)
    {
        object username = new { loginKind = "username", identity = FixtureUsername, credential = FixturePassword };
        object factor = new { loginKind = "authenticator", credential = FixtureFactor };
        object[] logins = pair ? reverse ? [factor, username] : [username, factor] : [username];
        return JsonSerializer.Serialize(new { logins });
    }
    private static string EmailBody(bool verify) => verify
        ? JsonSerializer.Serialize(new { logins = new[] { new { loginKind = "email", identity = Mailbox, credential = FictionalCode } } })
        : JsonSerializer.Serialize(new { logins = new[] { new { loginKind = "email", identity = Mailbox } } });

    private static async Task<AppLoginCandidateResult> Evaluate(Fixture fixture, ExistingChecks checks, string body,
        Guid? app = null, CancellationToken token = default)
    {
        using JsonDocument parsed = JsonDocument.Parse(body);
        return await new AppLoginCoordinator(fixture.NewWorker(), checks).EvaluateInteractiveAsync(app ?? App, parsed.RootElement, token);
    }

    private static void CandidateOnly(AppLoginCandidateResult result)
    {
        Assert.AreEqual(AppLoginCandidateOutcome.InteractiveCandidate, result.Outcome);
        Assert.AreEqual(App, result.Application); Assert.AreEqual(Candidate, result.User);
        Assert.AreEqual(nameof(AppLoginCandidateResult), result.ToString());
    }
    private static void NoCandidate(AppLoginCandidateResult result, AppLoginCandidateOutcome outcome)
    {
        Assert.AreEqual(outcome, result.Outcome); Assert.IsNull(result.Application); Assert.IsNull(result.User);
    }
    private static void Calls(ExistingChecks checks, params string[] expected) => CollectionAssert.AreEqual(expected, checks.Calls.ToArray());

    [TestMethod]
    public async Task CoordinatorCompleteShapeRefusesMalformedOrMixedBeforeAnyDependency()
    {
        foreach (string body in new[]
        {
            "{}", "{\"logins\":[]}", "{\"logins\":[{\"loginKind\":\"authenticator\",\"credential\":\"001234\"}]}",
            "{\"logins\":[{\"loginKind\":\"email\",\"identity\":\"invented@example.invalid\"},{\"loginKind\":\"authenticator\",\"credential\":\"001234\"}]}",
            "{\"logins\":[{\"loginKind\":\"email\",\"identity\":\"invented@example.invalid\",\"credential\":null}]}",
            "{\"logins\":[{\"loginKind\":\"username\",\"identity\":\"first\",\"identity\":\"second\",\"credential\":\"invented\"}]}",
            "{\"logins\":[{\"loginKind\":\"email\",\"identity\":\"invented@example.invalid\"}],\"appId\":\"invented\"}",
        })
        {
            Fixture f = new(); ExistingChecks checks = new();
            NoCandidate(await Evaluate(f, checks, body), AppLoginCandidateOutcome.Malformed);
            Calls(checks); Assert.AreEqual(0, f.Store.Calls.Count); Assert.AreEqual(0, f.Channel.Windows.Count);
        }
        Fixture empty = new(); ExistingChecks app = new();
        NoCandidate(await Evaluate(empty, app, EmailBody(false), Guid.Empty), AppLoginCandidateOutcome.Malformed); Calls(app);
    }

    [TestMethod]
    public async Task CoordinatorConsumesOnlyTheAcceptedImmutableRequestAfterAppObservation()
    {
        foreach (bool reverse in new[] { false, true })
        {
            Fixture f = new();
            using JsonDocument parsed = JsonDocument.Parse(UsernameBody(pair: true, reverse: reverse));
            ExistingChecks checks = new()
            {
                AppObservedCallback = parsed.Dispose,
                Policy = new(App, Candidate, AppLoginPolicyOutcome.AuthenticatorRequired, AppLoginEnrollmentEvidence.SupportedEnrolled),
            };
            CandidateOnly(await new AppLoginCoordinator(f.NewWorker(), checks).EvaluateInteractiveAsync(App, parsed.RootElement, default));
            Calls(checks, "app", "username", "active", "policy", "factor", "audit");
            Assert.AreEqual(0, f.Store.Calls.Count);
            Assert.AreEqual(0, f.Channel.Windows.Count);
        }
    }

    [TestMethod]
    public async Task CoordinatorExistingAppGateRejectsUnknownDeniedAndMismatchedBeforeDispatch()
    {
        foreach (var scope in new[]
        {
            new AppLoginScopeObservation(App, AppLoginCheckOutcome.Rejected),
            new AppLoginScopeObservation(App, AppLoginCheckOutcome.Unknown),
            new AppLoginScopeObservation(OtherApp, AppLoginCheckOutcome.Confirmed),
        })
        {
            Fixture f = new(); ExistingChecks checks = new() { Scope = scope };
            NoCandidate(await Evaluate(f, checks, UsernameBody()), scope.Application == App && scope.Outcome == AppLoginCheckOutcome.Rejected
                ? AppLoginCandidateOutcome.Rejected : AppLoginCandidateOutcome.Unavailable); Calls(checks, "app");
            checks.Calls.Clear();
            NoCandidate(await Evaluate(f, checks, EmailBody(false)), scope.Application == App && scope.Outcome == AppLoginCheckOutcome.Rejected
                ? AppLoginCandidateOutcome.Rejected : AppLoginCandidateOutcome.Unavailable);
            Calls(checks, "app"); Assert.AreEqual(0, f.Store.Calls.Count); Assert.AreEqual(0, f.Channel.Windows.Count);
        }
    }

    [TestMethod]
    public async Task CoordinatorEmailDeliveryIsOnlyAcceptanceAndVerifiedEmailUsesExactActivePolicyAudit()
    {
        Fixture f = new(); ExistingChecks checks = new();
        NoCandidate(await Evaluate(f, checks, EmailBody(false)), AppLoginCandidateOutcome.EmailDeliveryAccepted);
        Calls(checks, "app"); Assert.AreEqual(1, f.Channel.Windows.Count); Assert.AreEqual(0, f.CandidateCalls);
        checks.Calls.Clear();
        CandidateOnly(await Evaluate(f, checks, EmailBody(true)));
        Calls(checks, "app", "active", "policy", "audit"); Assert.AreEqual(1, f.CandidateCalls);
        Assert.AreEqual(1, f.Channel.Windows.Count);
        checks.Calls.Clear(); NoCandidate(await Evaluate(f, checks, EmailBody(true)), AppLoginCandidateOutcome.Rejected);
        Calls(checks, "app"); Assert.AreEqual(1, f.Channel.Windows.Count);
    }

    [TestMethod]
    public async Task CoordinatorPasswordPreservesExactSuppliedStringsAndAuditsOnceAfterAllChecks()
    {
        Fixture f = new(); ExistingChecks checks = new();
        CandidateOnly(await Evaluate(f, checks, UsernameBody()));
        Calls(checks, "app", "username", "active", "policy", "audit");
        Assert.AreEqual(0, f.Store.Calls.Count); Assert.AreEqual(0, f.CandidateCalls); Assert.AreEqual(0, f.Channel.Windows.Count);
        checks.Calls.Clear(); checks.Audit = new(App, Candidate, AppLoginAuditOutcome.NoWriteRequiredByExistingContext);
        CandidateOnly(await Evaluate(f, checks, UsernameBody())); Calls(checks, "app", "username", "active", "policy", "audit");
    }

    [TestMethod]
    public async Task CoordinatorPromptRequiresSupportedEnrollmentAndPairRechecksPrimaryInEitherOrder()
    {
        Fixture f = new(); ExistingChecks checks = new()
        { Policy = new(App, Candidate, AppLoginPolicyOutcome.AuthenticatorRequired, AppLoginEnrollmentEvidence.SupportedEnrolled) };
        NoCandidate(await Evaluate(f, checks, UsernameBody()), AppLoginCandidateOutcome.AuthenticatorRequested);
        Calls(checks, "app", "username", "active", "policy");
        foreach (bool reverse in new[] { false, true })
        {
            checks.Calls.Clear(); CandidateOnly(await Evaluate(f, checks, UsernameBody(pair: true, reverse: reverse)));
            Calls(checks, "app", "username", "active", "policy", "factor", "audit");
        }
        checks.Calls.Clear(); checks.Primary = new(App, AppLoginCheckOutcome.Rejected, null);
        NoCandidate(await Evaluate(f, checks, UsernameBody(pair: true)), AppLoginCandidateOutcome.Rejected);
        Calls(checks, "app", "username"); // no retained password success from the prior request
    }

    [TestMethod]
    public async Task CoordinatorNeverDropsSuppliedFactorEvenWhenOptionalAndNeverOffersUnsupportedMethod()
    {
        foreach (var enrollment in new[] { AppLoginEnrollmentEvidence.Unknown, AppLoginEnrollmentEvidence.Unavailable, AppLoginEnrollmentEvidence.UnsupportedOrNotEnrolled })
        {
            Fixture f = new(); ExistingChecks checks = new() { Policy = new(App, Candidate, AppLoginPolicyOutcome.AuthenticatorRequired, enrollment) };
            AppLoginCandidateOutcome expected = enrollment == AppLoginEnrollmentEvidence.UnsupportedOrNotEnrolled
                ? AppLoginCandidateOutcome.Rejected : AppLoginCandidateOutcome.Unavailable;
            NoCandidate(await Evaluate(f, checks, UsernameBody()), expected); Calls(checks, "app", "username", "active", "policy");
            checks.Calls.Clear(); checks.Policy = new(App, Candidate, AppLoginPolicyOutcome.PrimaryPermitted, enrollment);
            NoCandidate(await Evaluate(f, checks, UsernameBody(pair: true)), expected); Calls(checks, "app", "username", "active", "policy");
        }
        foreach (var outcome in new[] { AppLoginCheckOutcome.Unknown, AppLoginCheckOutcome.Rejected })
        {
            Fixture f = new(); ExistingChecks checks = new()
            {
                Policy = new(App, Candidate, AppLoginPolicyOutcome.PrimaryPermitted, AppLoginEnrollmentEvidence.SupportedEnrolled),
                Factor = new(App, Candidate, outcome),
            };
            NoCandidate(await Evaluate(f, checks, UsernameBody(pair: true)), outcome == AppLoginCheckOutcome.Rejected
                ? AppLoginCandidateOutcome.Rejected : AppLoginCandidateOutcome.Unavailable);
            Calls(checks, "app", "username", "active", "policy", "factor");
        }
    }

    [TestMethod]
    public async Task CoordinatorRejectsCrossAppAndCrossUserOrMissingPrimaryActiveAndPolicyEvidence()
    {
        foreach (var primary in new[]
        {
            new AppLoginPrimaryObservation(OtherApp, AppLoginCheckOutcome.Confirmed, Candidate),
            new AppLoginPrimaryObservation(App, AppLoginCheckOutcome.Confirmed, Guid.Empty),
            new AppLoginPrimaryObservation(App, AppLoginCheckOutcome.Unknown, null),
            new AppLoginPrimaryObservation(App, AppLoginCheckOutcome.Rejected, Candidate),
        })
        {
            Fixture f = new(); ExistingChecks checks = new() { Primary = primary };
            NoCandidate(await Evaluate(f, checks, UsernameBody()), AppLoginCandidateOutcome.Unavailable); Calls(checks, "app", "username");
        }
        foreach (var active in new[]
        {
            new AppLoginSubjectObservation(OtherApp, Candidate, AppLoginCheckOutcome.Confirmed),
            new AppLoginSubjectObservation(App, OtherApp, AppLoginCheckOutcome.Confirmed),
            new AppLoginSubjectObservation(App, Candidate, AppLoginCheckOutcome.Unknown),
            new AppLoginSubjectObservation(App, Candidate, AppLoginCheckOutcome.Rejected),
        })
        {
            Fixture f = new(); ExistingChecks checks = new() { ActiveUser = active };
            NoCandidate(await Evaluate(f, checks, UsernameBody()), active.Outcome == AppLoginCheckOutcome.Rejected
                ? AppLoginCandidateOutcome.Rejected : AppLoginCandidateOutcome.Unavailable); Calls(checks, "app", "username", "active");
        }
        foreach (var policy in new[]
        {
            new AppLoginPolicyObservation(OtherApp, Candidate, AppLoginPolicyOutcome.PrimaryPermitted, AppLoginEnrollmentEvidence.Unknown),
            new AppLoginPolicyObservation(App, OtherApp, AppLoginPolicyOutcome.PrimaryPermitted, AppLoginEnrollmentEvidence.Unknown),
            new AppLoginPolicyObservation(App, Candidate, AppLoginPolicyOutcome.Unknown, AppLoginEnrollmentEvidence.SupportedEnrolled),
            new AppLoginPolicyObservation(App, Candidate, AppLoginPolicyOutcome.Denied, AppLoginEnrollmentEvidence.SupportedEnrolled),
        })
        {
            Fixture f = new(); ExistingChecks checks = new() { Policy = policy };
            NoCandidate(await Evaluate(f, checks, UsernameBody()), policy.Outcome == AppLoginPolicyOutcome.Denied
                ? AppLoginCandidateOutcome.Rejected : AppLoginCandidateOutcome.Unavailable); Calls(checks, "app", "username", "active", "policy");
        }
        foreach (var factor in new[] { new AppLoginSubjectObservation(OtherApp, Candidate, AppLoginCheckOutcome.Confirmed),
            new AppLoginSubjectObservation(App, OtherApp, AppLoginCheckOutcome.Confirmed) })
        {
            Fixture f = new(); ExistingChecks checks = new()
            { Policy = new(App, Candidate, AppLoginPolicyOutcome.AuthenticatorRequired, AppLoginEnrollmentEvidence.SupportedEnrolled), Factor = factor };
            NoCandidate(await Evaluate(f, checks, UsernameBody(pair: true)), AppLoginCandidateOutcome.Unavailable);
            Calls(checks, "app", "username", "active", "policy", "factor");
        }
    }

    [TestMethod]
    public async Task CoordinatorUncertainRejectedOrMisboundAuditAndCancellationNeverReturnCandidate()
    {
        foreach (var audit in new[]
        {
            new AppLoginAuditObservation(App, Candidate, AppLoginAuditOutcome.Unknown),
            new AppLoginAuditObservation(App, Candidate, AppLoginAuditOutcome.Refused),
            new AppLoginAuditObservation(OtherApp, Candidate, AppLoginAuditOutcome.RequiredWriteConfirmed),
            new AppLoginAuditObservation(App, OtherApp, AppLoginAuditOutcome.RequiredWriteConfirmed),
        })
        {
            Fixture f = new(); ExistingChecks checks = new() { Audit = audit };
            NoCandidate(await Evaluate(f, checks, UsernameBody()), AppLoginCandidateOutcome.Unavailable);
            Calls(checks, "app", "username", "active", "policy", "audit");
        }
        Fixture cancelled = new(); using CancellationTokenSource source = new(); ExistingChecks callback = new() { AuditCallback = source.Cancel };
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => Evaluate(cancelled, callback, UsernameBody(), token: source.Token));
        Calls(callback, "app", "username", "active", "policy", "audit");
    }

    [TestMethod]
    public async Task CoordinatorEmailCannotPromptForUnapprovedCombinedShapeAndRejectedProofNeverResends()
    {
        Fixture denied = new(); denied.Active(); ExistingChecks checks = new()
        { Policy = new(App, Candidate, AppLoginPolicyOutcome.AuthenticatorRequired, AppLoginEnrollmentEvidence.SupportedEnrolled) };
        NoCandidate(await Evaluate(denied, checks, EmailBody(true)), AppLoginCandidateOutcome.Rejected);
        Calls(checks, "app", "active", "policy"); Assert.AreEqual(0, denied.Channel.Windows.Count);
        Fixture mismatch = new(); mismatch.Active(); mismatch.Policy.Proof = LoginLifecycleProof.Mismatch;
        checks = new(); NoCandidate(await Evaluate(mismatch, checks, EmailBody(true)), AppLoginCandidateOutcome.Rejected);
        Calls(checks, "app"); Assert.AreEqual(0, mismatch.Channel.Windows.Count); Assert.AreEqual(4, mismatch.Store.Logins[Key(App)].AttemptsLeft);
    }

    [TestMethod]
    public async Task CoordinatorCarriesOriginalEmailWindowAcrossPolicyAndAuditWithoutRenewalOrCandidateAfterExpiry()
    {
        foreach (bool expiresDuringAudit in new[] { false, true })
        {
            Fixture f = new(); f.Active(); ExistingChecks checks = new();
            if (expiresDuringAudit) checks.AuditCallback = () => f.Clock.Now = Start.AddMinutes(10);
            else checks.PolicyCallback = () => f.Clock.Now = Start.AddMinutes(10);
            NoCandidate(await Evaluate(f, checks, EmailBody(true)), AppLoginCandidateOutcome.Rejected);
            if (expiresDuringAudit) Calls(checks, "app", "active", "policy", "audit");
            else Calls(checks, "app", "active", "policy");
            Assert.AreEqual(1, f.CandidateCalls); Assert.AreEqual(Candidate, f.Store.Logins[Key(App)].User.Value);
            Assert.AreEqual(Start, f.ReadRecord().OriginalIssuedAt); Assert.IsNull(f.ReadRecord().ProtectedVerifier);
            Assert.AreEqual(0, f.Channel.Windows.Count);
        }
    }
}

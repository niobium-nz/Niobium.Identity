namespace Niobium.Identity.API.Core.Tests;

[TestClass]
public sealed partial class TOTPLoginLifecycleTests
{
    private static readonly Guid App = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid OtherApp = Guid.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly Guid Candidate = Guid.Parse("30000000-0000-0000-0000-000000000003");
    private static readonly Guid Marker = Guid.Parse("40000000-0000-0000-0000-000000000004");
    private static readonly DateTimeOffset Start = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
    private const string Mailbox = "invented@example.invalid";
    private const string Original = "invented@EXAMPLE.INVALID";
    private const string FictionalCode = "012345";
    private static readonly string Placeholder = new('A', 64);
    private static DeliveredLoginKey Key(Guid app, string mailbox = Mailbox) =>
        new(Login.BuildPartitionKey(AuthenticationKind.Email, app.ToKey()), Login.BuildRowKey(mailbox));

    private sealed class ManualClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = Start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // Isolated fake implements exact conditional semantics and records only
    // symbolic calls. It never constructs a real credential, table or client.
    private sealed class MemoryStore : IDeliveredLoginLifecycleStore
    {
        internal readonly Dictionary<DeliveredLoginKey, DeliveredLoginSnapshot> Logins = [];
        internal readonly Dictionary<Guid, DeliveredUserRead> Users = [];
        internal readonly List<string> Calls = [];
        internal readonly List<DeliveredLoginKey> ReadKeys = [];
        internal Func<DeliveredLoginKey, DeliveredLoginRead?>? LoginOverride;
        internal Func<Guid, DeliveredUserRead?>? UserOverride;
        internal Func<string, LoginLifecycleWriteOutcome>? OutcomeOverride;
        internal Action<string>? AfterConfirmed;
        internal Action<DeliveredLoginKey>? AfterLoginRead;
        internal Action<Guid>? AfterUserRead;
        private int version;
        private string NewVersion() => $"fictional-version-{++version}";
        private LoginLifecycleWriteOutcome Apply(string operation, bool eligible, Action change)
        {
            Calls.Add(operation);
            LoginLifecycleWriteOutcome outcome = OutcomeOverride?.Invoke(operation) ??
                (eligible ? LoginLifecycleWriteOutcome.Confirmed : LoginLifecycleWriteOutcome.Rejected);
            if (outcome == LoginLifecycleWriteOutcome.Confirmed)
            {
                Assert.IsTrue(eligible);
                change();
                AfterConfirmed?.Invoke(operation);
            }
            return outcome;
        }
        internal void SeedLogin(DeliveredLoginKey key, string? credentials, int? attempts, Guid user = default,
            LegacyPendingField pending = LegacyPendingField.Missing, LegacyGuidField? marker = null,
            LegacyIssuancePreparation? preparation = null)
        {
            Logins.Add(key, new(key, NewVersion(), LegacyGuidField.Present(user), pending,
                marker ?? LegacyGuidField.Missing, true, credentials, attempts, preparation));
        }
        internal void SeedUser(Guid id, bool disabled = false, LegacyGuidField? marker = null) =>
            Users.Add(id, new(id, LoginLifecycleReadOutcome.Present, id, disabled, marker ?? LegacyGuidField.Missing));
        public Task<DeliveredLoginRead> ReadLoginAsync(DeliveredLoginKey key, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); Calls.Add("read-login"); ReadKeys.Add(key);
            DeliveredLoginRead result = LoginOverride?.Invoke(key) ?? (Logins.TryGetValue(key, out var row)
                ? new(key, LoginLifecycleReadOutcome.Present, row) : new(key, LoginLifecycleReadOutcome.Missing, null));
            AfterLoginRead?.Invoke(key);
            return Task.FromResult(result);
        }
        public Task<DeliveredUserRead> ReadUserAsync(Guid user, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); Calls.Add("read-user");
            DeliveredUserRead result = UserOverride?.Invoke(user) ?? (Users.TryGetValue(user, out var row)
                ? row : new(user, LoginLifecycleReadOutcome.Missing, null, null, default));
            AfterUserRead?.Invoke(user);
            return Task.FromResult(result);
        }
        public Task<LoginLifecycleWriteOutcome> CreateLoginAsync(DeliveredLoginKey key, string credentials, int attemptsLeft, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Apply("create-login", !Logins.ContainsKey(key), () => SeedLogin(key, credentials, attemptsLeft)));
        }
        public Task<LoginLifecycleWriteOutcome> WriteCredentialAsync(DeliveredLoginKey key, string expected, string credentials, int attemptsLeft, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool eligible = Logins.TryGetValue(key, out var row) && row.Version == expected;
            return Task.FromResult(Apply("write-credential", eligible, () => Logins[key] = row! with
            { Version = NewVersion(), Credentials = credentials, AttemptsLeft = attemptsLeft, LegacyPreparation = null }));
        }
        public Task<LoginLifecycleWriteOutcome> ReserveLegacyAsync(DeliveredLoginKey key, string expected, Guid user, Guid registration, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool eligible = Logins.TryGetValue(key, out var row) && row.Version == expected && row.User.Value == Guid.Empty &&
                row.Pending == LegacyPendingField.True && row.Registration == LegacyGuidField.Present(registration);
            return Task.FromResult(Apply("reserve-legacy", eligible, () => Logins[key] = row! with
            { Version = NewVersion(), User = LegacyGuidField.Present(user) }));
        }
        public Task<LoginLifecycleWriteOutcome> CreateUserAsync(Guid user, Guid? legacyRegistration, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Apply("create-user", !Users.ContainsKey(user), () => SeedUser(user, marker:
                legacyRegistration is Guid marker ? LegacyGuidField.Present(marker) : LegacyGuidField.Missing)));
        }
        public Task<LoginLifecycleWriteOutcome> LinkUserAsync(DeliveredLoginKey key, string expected, Guid user, Guid? legacyRegistration, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool eligible = Logins.TryGetValue(key, out var row) && row.Version == expected &&
                (legacyRegistration is Guid marker
                    ? row.Pending == LegacyPendingField.True && row.User.Value == user && row.Registration == LegacyGuidField.Present(marker)
                    : row.Pending != LegacyPendingField.True && row.User.Value == Guid.Empty && row.Registration == LegacyGuidField.Missing);
            return Task.FromResult(Apply("link-user", eligible, () => Logins[key] = row! with
            {
                Version = NewVersion(), User = LegacyGuidField.Present(user),
                Pending = legacyRegistration.HasValue ? LegacyPendingField.False : row!.Pending,
            }));
        }
    }

    private sealed class FictionalPolicy : IDeliveredLoginProofPolicy
    {
        internal LoginLifecycleScope Scope = LoginLifecycleScope.Admitted;
        internal LoginLifecyclePermit Permit = LoginLifecyclePermit.Granted;
        internal LoginLifecycleProof Proof = LoginLifecycleProof.Match;
        internal int EstablishCalls;
        internal int CheckCalls;
        internal Action? BeforeCheck;
        internal Action? BeforeEstablish;
        internal string? ForcedOperation;
        public LoginLifecycleScope ObserveExistingScope(Guid application) => Scope;
        public LoginLifecyclePermit AcquireIssuancePermit() => Permit;
        public SuppliedDeliveredProof Establish(DeliveredLoginKey key, DateTimeOffset originalIssuedAt)
        {
            BeforeEstablish?.Invoke();
            EstablishCalls++;
            return new(ForcedOperation ?? $"fictional-operation-{EstablishCalls}", FictionalCode, Placeholder);
        }
        public LoginLifecycleProof Check(DeliveredLoginKey key, string operationId, string suppliedCode, string protectedVerifier)
        {
            CheckCalls++;
            Assert.AreEqual(FictionalCode, suppliedCode); Assert.AreEqual(Placeholder, protectedVerifier);
            BeforeCheck?.Invoke();
            return Proof;
        }
    }

    private sealed class FictionalChannel : IDeliveredLoginChannel
    {
        internal readonly List<EstablishedNotificationDeliveryWindow> Windows = [];
        internal LoginLifecycleDelivery Outcome = LoginLifecycleDelivery.Accepted;
        internal Action? AfterDelivery;
        public Task<LoginLifecycleDelivery> DeliverAsync(Guid application, string destination,
            EstablishedNotificationDeliveryWindow window, string transientCode, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.AreEqual(App, application); Assert.AreEqual(Mailbox, destination); Assert.AreEqual(FictionalCode, transientCode);
            Windows.Add(window); AfterDelivery?.Invoke(); return Task.FromResult(Outcome);
        }
    }

    private sealed class Fixture
    {
        internal readonly MemoryStore Store = new();
        internal readonly FictionalPolicy Policy = new();
        internal readonly FictionalChannel Channel = new();
        internal readonly ManualClock Clock = new();
        internal int CandidateCalls;
        internal Action? CandidateCallback;
        internal TOTPLoginLifecycle NewWorker() => new(Store, Policy, Channel, Clock, () => { CandidateCalls++; CandidateCallback?.Invoke(); return Candidate; });
        internal Task<AppLoginLifecycleResult> Request(string identity = Mailbox, Guid? app = null) =>
            NewWorker().RequestEmailAsync(app ?? App, identity, CancellationToken.None);
        internal Task<AppLoginLifecycleResult> Verify(string identity = Mailbox, Guid? app = null, string code = FictionalCode) =>
            NewWorker().VerifyEmailAsync(app ?? App, identity, code, CancellationToken.None);
        internal DeliveredCredentialRepresentation ReadRecord(DeliveredLoginKey? key = null)
        {
            var row = Store.Logins[key ?? Key(App)];
            Assert.IsTrue(DeliveredCredentialRepresentation.Read(row.Credentials, out var result) is
                DeliveredCredentialReadShape.KnownOpaqueVerifier or DeliveredCredentialReadShape.KnownNoUsableVerifier);
            Assert.IsNotNull(result); return result;
        }
        internal void Active(Guid user = default, LegacyPendingField pending = LegacyPendingField.Missing, LegacyGuidField? marker = null)
        {
            Store.SeedLogin(Key(App), DeliveredCredentialRepresentation.FromEstablished("fictional-existing", Start, Start, 1,
                Start.AddMinutes(1), Placeholder).Serialize(), 5, user, pending, marker);
        }
        internal void NoCandidate() { Assert.AreEqual(0, CandidateCalls); Assert.IsFalse(Store.Calls.Contains("link-user")); }
    }

    [TestMethod]
    public async Task UnknownAndMalformedOriginalReadNeverFallsBackButKnownMissingRetainsExistingCaseOrder()
    {
        foreach (var outcome in new[] { LoginLifecycleReadOutcome.Unknown, LoginLifecycleReadOutcome.Present, LoginLifecycleReadOutcome.Missing })
        {
            Fixture f = new();
            f.Store.LoginOverride = key => key == Key(App, Original) ? new(key, outcome, outcome == LoginLifecycleReadOutcome.Missing
                ? new(key, "fictional", default, default, default, false, null, null) : null) : null;
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await f.Request(Original)).Status);
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await f.Verify(Original)).Status);
            CollectionAssert.AreEqual(new[] { Key(App, Original), Key(App, Original) }, f.Store.ReadKeys.ToArray());
            Assert.AreEqual(0, f.Policy.EstablishCalls); Assert.AreEqual(0, f.Policy.CheckCalls); f.NoCandidate();
        }
        Fixture known = new();
        Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await known.Request(Original)).Status);
        CollectionAssert.AreEqual(new[] { Key(App, Original), Key(App), Key(App) }, known.Store.ReadKeys.ToArray());
        Assert.IsFalse(known.Store.Logins.ContainsKey(Key(App, Original)));
        Assert.AreEqual(LoginLifecycleStatus.Denied, (await known.Verify(Mailbox, OtherApp)).Status);
        Assert.AreEqual(0, known.Policy.CheckCalls); known.NoCandidate();
    }

    [TestMethod]
    public async Task IssuancePreservesImmutableDeadlineSharedBudgetAndConfirmedDeliveryOnly()
    {
        Fixture f = new();
        Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await f.Request()).Status);
        var first = f.ReadRecord();
        Assert.AreEqual(Start, first.OriginalIssuedAt); Assert.AreEqual(Start.AddMinutes(1), first.ResendNotBefore);
        Assert.AreEqual(Start.AddMinutes(10), f.Channel.Windows.Single().Deadline);
        Assert.AreEqual(5, f.Store.Logins[Key(App)].AttemptsLeft);
        Assert.AreEqual(LoginLifecycleStatus.Limited, (await f.Request()).Status);
        for (int i = 1; i < 5; i++)
        {
            f.Clock.Now = Start.AddMinutes(i);
            Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await f.Request()).Status);
            Assert.AreEqual(Start, f.ReadRecord().SendWindowStart);
            Assert.AreEqual(i + 1, f.ReadRecord().SendCount);
        }
        f.Clock.Now = Start.AddMinutes(5);
        Assert.AreEqual(LoginLifecycleStatus.Limited, (await f.Request()).Status);
        Assert.AreEqual(5, f.Channel.Windows.Count); Assert.AreEqual(5, f.Policy.EstablishCalls);
        f.Clock.Now = Start.AddHours(1);
        Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await f.Request()).Status);
        Assert.AreEqual(f.Clock.Now, f.ReadRecord().SendWindowStart); Assert.AreEqual(1, f.ReadRecord().SendCount);
        Assert.AreEqual(Start, first.OriginalIssuedAt); f.NoCandidate();
    }

    [TestMethod]
    public async Task UncertainAndRejectedIssuanceNeverCallsChannelOrRetriesAndMalformedReadbackRefuses()
    {
        foreach (var outcome in new[] { LoginLifecycleWriteOutcome.Rejected, LoginLifecycleWriteOutcome.Unknown })
        {
            Fixture f = new(); f.Store.OutcomeOverride = _ => outcome;
            var result = await f.Request();
            Assert.AreEqual(outcome == LoginLifecycleWriteOutcome.Rejected ? LoginLifecycleStatus.Limited : LoginLifecycleStatus.Unavailable, result.Status);
            Assert.AreEqual(1, f.Store.Calls.Count(c => c == "create-login")); Assert.AreEqual(0, f.Channel.Windows.Count); f.NoCandidate();
        }
        Fixture altered = new();
        altered.Store.AfterConfirmed = operation =>
        {
            Assert.AreEqual("create-login", operation);
            var row = altered.Store.Logins[Key(App)];
            altered.Store.Logins[Key(App)] = row with { CredentialsObserved = false };
        };
        Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await altered.Request()).Status);
        Assert.AreEqual(0, altered.Channel.Windows.Count);
        Fixture unknownDelivery = new(); unknownDelivery.Channel.Outcome = LoginLifecycleDelivery.Unknown;
        Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await unknownDelivery.Request()).Status);
        Assert.AreEqual(1, unknownDelivery.Channel.Windows.Count);
        Assert.AreEqual(LoginLifecycleStatus.Limited, (await unknownDelivery.Request()).Status);
        Assert.AreEqual(1, unknownDelivery.Channel.Windows.Count);
    }

    [TestMethod]
    public async Task MismatchExhaustionRetainsCooldownAndDoesNotMakeAnotherIssuanceImmediatelyEligible()
    {
        Fixture f = new(); f.Active(); f.Policy.Proof = LoginLifecycleProof.Mismatch;
        for (int remaining = 4; remaining >= 0; remaining--)
        {
            Assert.AreEqual(LoginLifecycleStatus.Denied, (await f.Verify()).Status);
            Assert.AreEqual(remaining, f.Store.Logins[Key(App)].AttemptsLeft);
        }
        var exhausted = f.ReadRecord(); Assert.IsNull(exhausted.ProtectedVerifier);
        Assert.AreEqual(Start.AddMinutes(1), exhausted.ResendNotBefore);
        Assert.AreEqual(LoginLifecycleStatus.Denied, (await f.Verify()).Status);
        Assert.AreEqual(5, f.Policy.CheckCalls);
        Assert.AreEqual(LoginLifecycleStatus.Limited, (await f.Request()).Status);
        f.Clock.Now = Start.AddMinutes(1);
        Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await f.Request()).Status);
        Assert.AreEqual(2, f.ReadRecord().SendCount); f.NoCandidate();
    }

    [TestMethod]
    public async Task ConfirmedOneTimeProofCreatesAndLinksOnceThenReturningProofPreservesExactUser()
    {
        Fixture f = new(); f.Active();
        var result = await f.Verify();
        Assert.AreEqual(LoginLifecycleStatus.VerifiedUserCandidate, result.Status); Assert.AreEqual(Candidate, result.User);
        Assert.AreEqual(1, f.CandidateCalls); Assert.AreEqual(1, f.Store.Calls.Count(c => c == "create-user"));
        Assert.AreEqual(1, f.Store.Calls.Count(c => c == "link-user"));
        var row = f.Store.Logins[Key(App)]; Assert.AreEqual(Candidate, row.User.Value);
        Assert.AreEqual(LegacyPendingField.Missing, row.Pending); Assert.AreEqual(LegacyGuidField.Missing, row.Registration);
        Assert.AreEqual(LegacyGuidField.Missing, f.Store.Users[Candidate].Registration);
        Assert.AreEqual(0, row.AttemptsLeft); Assert.IsNull(f.ReadRecord().ProtectedVerifier); Assert.IsNull(f.ReadRecord().ResendNotBefore);
        Assert.AreEqual(LoginLifecycleStatus.Denied, (await f.Verify()).Status); Assert.AreEqual(1, f.Policy.CheckCalls);
        Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await f.Request()).Status); // success, not exhaustion clears delay
        Assert.AreEqual(2, f.ReadRecord().SendCount);
        Assert.AreEqual(Candidate, (await f.Verify()).User); Assert.AreEqual(1, f.CandidateCalls);
        Assert.AreEqual(1, f.Store.Calls.Count(c => c == "create-user")); Assert.AreEqual(1, f.Store.Calls.Count(c => c == "link-user"));
    }

    [TestMethod]
    public async Task ExactExpiryAndUnknownProofOrWriteCannotProduceCandidateOrUseLegacyCode()
    {
        foreach (int offset in new[] { -1, 10 })
        {
            Fixture f = new(); f.Active(); f.Clock.Now = Start.AddMinutes(offset);
            Assert.AreEqual(LoginLifecycleStatus.Denied, (await f.Verify()).Status); Assert.AreEqual(0, f.Policy.CheckCalls); f.NoCandidate();
        }
        Fixture unknown = new(); unknown.Active(); unknown.Policy.Proof = LoginLifecycleProof.Unknown;
        Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await unknown.Verify()).Status);
        Assert.AreEqual(0, unknown.Store.Calls.Count(c => c == "write-credential")); unknown.NoCandidate();
        foreach (var outcome in new[] { LoginLifecycleWriteOutcome.Rejected, LoginLifecycleWriteOutcome.Unknown })
        {
            Fixture f = new(); f.Active(); f.Store.OutcomeOverride = _ => outcome;
            var result = await f.Verify(); Assert.IsNull(result.User); Assert.AreNotEqual(LoginLifecycleStatus.VerifiedUserCandidate, result.Status);
            Assert.AreEqual(1, f.Store.Calls.Count(c => c == "write-credential")); f.NoCandidate();
        }
        Fixture legacy = new(); legacy.Store.SeedLogin(Key(App), "fictional-legacy", 5);
        Assert.AreEqual(LoginLifecycleStatus.Denied, (await legacy.Verify()).Status);
        Assert.AreEqual(LoginLifecycleStatus.Invalid, (await legacy.Verify(code: "01234567")).Status);
        Assert.AreEqual(LoginLifecycleStatus.Invalid, (await legacy.Verify(code: "１２３４５６")).Status);
        Assert.AreEqual(0, legacy.Policy.CheckCalls); legacy.NoCandidate();
    }

    [TestMethod]
    public async Task ConsumedReadbackMustChangeExactVersionAndPreserveMarkersBeforeAnyCandidate()
    {
        foreach (int fault in new[] { 0, 1, 2 })
        {
            Fixture f = new(); f.Active(); var original = f.Store.Logins[Key(App)];
            f.Store.AfterConfirmed = operation =>
            {
                if (operation != "write-credential") return;
                var row = f.Store.Logins[Key(App)];
                f.Store.Logins[Key(App)] = fault switch
                {
                    0 => row with { Version = original.Version },
                    1 => row with { Credentials = original.Credentials },
                    _ => row with { User = LegacyGuidField.Present(Candidate) },
                };
            };
            var result = await f.Verify(); Assert.AreEqual(LoginLifecycleStatus.Unavailable, result.Status); Assert.IsNull(result.User); f.NoCandidate();
            Assert.AreEqual(0, f.Store.Calls.Count(c => c == "create-user"));
        }
    }

    [TestMethod]
    public async Task ExistingNonemptyReferenceNeverReplacedForDisabledMissingUncertainOrWrongUser()
    {
        foreach (int failure in new[] { 0, 1, 2, 3 })
        {
            Fixture f = new(); f.Active(Candidate);
            if (failure == 0) f.Store.SeedUser(Candidate, disabled: true);
            if (failure == 2) f.Store.UserOverride = id => new(id, LoginLifecycleReadOutcome.Unknown, null, null, default);
            if (failure == 3) f.Store.UserOverride = id => new(id, LoginLifecycleReadOutcome.Present, OtherApp, false, LegacyGuidField.Missing);
            var result = await f.Verify(); Assert.IsNull(result.User);
            Assert.AreEqual(failure is 0 or 1 ? LoginLifecycleStatus.Denied : LoginLifecycleStatus.Unavailable, result.Status);
            Assert.AreEqual(Candidate, f.Store.Logins[Key(App)].User.Value); f.NoCandidate();
            Assert.AreEqual(0, f.Store.Calls.Count(c => c == "create-user"));
        }
    }

    [TestMethod]
    public async Task LegacyPendingReservationCanOnlyCompleteItsExactMarkerAndNeverBeReadAsExistingLink()
    {
        foreach (bool alreadyPresent in new[] { false, true })
        {
            Fixture f = new(); f.Active(Candidate, LegacyPendingField.True, LegacyGuidField.Present(Marker));
            if (alreadyPresent) f.Store.SeedUser(Candidate, marker: LegacyGuidField.Present(Marker));
            var result = await f.Verify(); Assert.AreEqual(Candidate, result.User); Assert.AreEqual(LoginLifecycleStatus.VerifiedUserCandidate, result.Status);
            Assert.AreEqual(0, f.CandidateCalls); Assert.AreEqual(alreadyPresent ? 0 : 1, f.Store.Calls.Count(c => c == "create-user"));
            Assert.AreEqual(LegacyPendingField.False, f.Store.Logins[Key(App)].Pending);
            Assert.AreEqual(LegacyGuidField.Present(Marker), f.Store.Logins[Key(App)].Registration);
        }
        Fixture unreserved = new(); unreserved.Active(pending: LegacyPendingField.True, marker: LegacyGuidField.Present(Marker));
        Assert.AreEqual(Candidate, (await unreserved.Verify()).User); Assert.AreEqual(1, unreserved.CandidateCalls);
        Assert.AreEqual(1, unreserved.Store.Calls.Count(c => c == "reserve-legacy"));
        Fixture mismatch = new(); mismatch.Active(Candidate, LegacyPendingField.True, LegacyGuidField.Present(Marker));
        mismatch.Store.SeedUser(Candidate, marker: LegacyGuidField.Present(OtherApp));
        Assert.IsNull((await mismatch.Verify()).User); mismatch.NoCandidate(); Assert.AreEqual(LegacyPendingField.True, mismatch.Store.Logins[Key(App)].Pending);
    }

    [TestMethod]
    public async Task InterruptedCreateOrLinkRetainsEvidenceWithoutRetryCleanupOrReturningCandidate()
    {
        foreach (string failure in new[] { "create-user", "link-user" })
        {
            Fixture f = new(); f.Active();
            f.Store.OutcomeOverride = operation => operation == failure ? LoginLifecycleWriteOutcome.Unknown : LoginLifecycleWriteOutcome.Confirmed;
            var result = await f.Verify(); Assert.AreEqual(LoginLifecycleStatus.Unavailable, result.Status); Assert.IsNull(result.User);
            Assert.AreEqual(1, f.Store.Calls.Count(c => c == failure));
            Assert.AreEqual(Guid.Empty, f.Store.Logins[Key(App)].User.Value); Assert.IsNull(f.ReadRecord().ProtectedVerifier);
            Assert.AreEqual(failure == "link-user" ? 1 : 0, f.Store.Users.Count);
            Assert.AreEqual(LoginLifecycleStatus.Denied, (await f.Verify()).Status); Assert.AreEqual(1, f.Policy.CheckCalls);
        }
    }

    [TestMethod]
    public async Task LegacyBudgetRequiresExactExplicitPreparationAndNeverResetsOnUnknown()
    {
        Fixture f = new(); f.Store.SeedLogin(Key(App), "fictional-old-format", 0);
        Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await f.Request()).Status);
        var row = f.Store.Logins[Key(App)];
        f.Store.Logins[Key(App)] = row with { LegacyPreparation = new(Key(App), "wrong-version", LegacyBudgetEvidence.NoPriorSend, null, 0, null) };
        Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await f.Request()).Status);
        f.Store.Logins[Key(App)] = row with { LegacyPreparation = new(Key(App), row.Version, LegacyBudgetEvidence.PreservedWindow, Start.AddMinutes(-20), 5, null) };
        Assert.AreEqual(LoginLifecycleStatus.Limited, (await f.Request()).Status);
        f.Store.Logins[Key(App)] = row with { LegacyPreparation = new(Key(App), row.Version, LegacyBudgetEvidence.PreservedWindow, Start.AddMinutes(-20), 4, Start.AddMinutes(1)) };
        Assert.AreEqual(LoginLifecycleStatus.Limited, (await f.Request()).Status);
        f.Clock.Now = Start.AddMinutes(1);
        Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await f.Request()).Status);
        Assert.AreEqual(5, f.ReadRecord().SendCount); Assert.AreEqual(Start.AddMinutes(-20), f.ReadRecord().SendWindowStart);
        Assert.AreEqual(1, f.Channel.Windows.Count); f.NoCandidate();
    }

    [TestMethod]
    public async Task PermitAndUnrepresentableWindowFailBeforeWriteAndExpiredInFlightNeverLinks()
    {
        Fixture limited = new(); limited.Policy.Permit = LoginLifecyclePermit.Limited;
        Assert.AreEqual(LoginLifecycleStatus.Limited, (await limited.Request()).Status); Assert.AreEqual(0, limited.Store.Calls.Count);
        Fixture overflow = new(); overflow.Clock.Now = DateTimeOffset.MaxValue.AddMinutes(-5);
        Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await overflow.Request()).Status);
        Assert.IsFalse(overflow.Store.Calls.Contains("create-login")); Assert.AreEqual(0, overflow.Channel.Windows.Count);
        Fixture elapsed = new(); elapsed.Active(); elapsed.Policy.BeforeCheck = () => elapsed.Clock.Now = Start.AddMinutes(10);
        Assert.AreEqual(LoginLifecycleStatus.Denied, (await elapsed.Verify()).Status); elapsed.NoCandidate();
        Assert.AreEqual(0, elapsed.Store.Calls.Count(c => c == "write-credential" || c == "create-user"));
    }

    [TestMethod]
    public async Task ExistingApplicationGateAndUnknownPermitRefuseBeforeAnyStoreOrProofAction()
    {
        foreach (var scope in new[] { LoginLifecycleScope.Unknown, LoginLifecycleScope.Denied, (LoginLifecycleScope)99 })
        {
            Fixture f = new(); f.Policy.Scope = scope;
            Assert.AreEqual(scope == LoginLifecycleScope.Denied ? LoginLifecycleStatus.Denied : LoginLifecycleStatus.Unavailable, (await f.Request()).Status);
            Assert.IsNull((await f.Verify()).User);
            Assert.AreEqual(0, f.Store.Calls.Count); Assert.AreEqual(0, f.Policy.EstablishCalls); Assert.AreEqual(0, f.Policy.CheckCalls);
        }
        Fixture permit = new(); permit.Policy.Permit = LoginLifecyclePermit.Unknown;
        Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await permit.Request()).Status);
        Assert.AreEqual(0, permit.Store.Calls.Count);
    }

    [TestMethod]
    public async Task InterleavedDistinctWorkersHaveOnlyOneConditionalWinnerAndOneDelivery()
    {
        Fixture issuance = new(); AppLoginLifecycleResult innerIssue = default;
        issuance.Policy.BeforeEstablish = () =>
        {
            issuance.Policy.BeforeEstablish = null;
            innerIssue = issuance.NewWorker().RequestEmailAsync(App, Mailbox, CancellationToken.None).GetAwaiter().GetResult();
        };
        Assert.AreEqual(LoginLifecycleStatus.Limited, (await issuance.Request()).Status);
        Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, innerIssue.Status);
        Assert.AreEqual(1, issuance.Channel.Windows.Count); Assert.AreEqual(1, issuance.ReadRecord().SendCount);
        Assert.AreEqual(2, issuance.Store.Calls.Count(c => c == "create-login"));

        Fixture verification = new(); verification.Active(); AppLoginLifecycleResult innerProof = default;
        verification.Policy.BeforeCheck = () =>
        {
            verification.Policy.BeforeCheck = null;
            innerProof = verification.NewWorker().VerifyEmailAsync(App, Mailbox, FictionalCode, CancellationToken.None).GetAwaiter().GetResult();
        };
        var outer = await verification.Verify();
        Assert.AreEqual(LoginLifecycleStatus.Denied, outer.Status); Assert.IsNull(outer.User);
        Assert.AreEqual(LoginLifecycleStatus.VerifiedUserCandidate, innerProof.Status); Assert.AreEqual(Candidate, innerProof.User);
        Assert.AreEqual(1, verification.CandidateCalls); Assert.AreEqual(1, verification.Store.Calls.Count(c => c == "create-user"));
        Assert.AreEqual(1, verification.Store.Calls.Count(c => c == "link-user"));
        Assert.AreEqual(2, verification.Store.Calls.Count(c => c == "write-credential"));
    }

    [TestMethod]
    public async Task KnownPendingMarkerChangedOnFinalReadAndUnknownReservationNeverProduceCandidate()
    {
        Fixture f = new(); f.Active(Candidate, LegacyPendingField.True, LegacyGuidField.Present(Marker));
        f.Store.SeedUser(Candidate, marker: LegacyGuidField.Present(Marker));
        f.Store.AfterConfirmed = operation =>
        {
            if (operation == "link-user") f.Store.Users[Candidate] = f.Store.Users[Candidate] with { Registration = LegacyGuidField.Present(OtherApp) };
        };
        Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await f.Verify()).Status);
        Assert.AreEqual(Candidate, f.Store.Logins[Key(App)].User.Value); Assert.AreEqual(0, f.CandidateCalls);
        Fixture unresolved = new(); unresolved.Active(Candidate, LegacyPendingField.True, LegacyGuidField.Present(Marker));
        unresolved.Store.UserOverride = id => new(id, LoginLifecycleReadOutcome.Unknown, null, null, default);
        Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await unresolved.Verify()).Status);
        Assert.AreEqual(0, unresolved.Store.Calls.Count(c => c == "create-user" || c == "link-user"));
        Assert.AreEqual(Candidate, unresolved.Store.Logins[Key(App)].User.Value);
    }

    [TestMethod]
    public async Task CancellationAfterFictionalProofNeverWritesOrReturnsCandidate()
    {
        Fixture f = new(); f.Active(); using CancellationTokenSource cancelled = new();
        f.Policy.BeforeCheck = cancelled.Cancel;
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            f.NewWorker().VerifyEmailAsync(App, Mailbox, FictionalCode, cancelled.Token));
        Assert.AreEqual(0, f.Store.Calls.Count(c => c == "write-credential" || c == "create-user" || c == "link-user"));
        f.NoCandidate();
    }

    [TestMethod]
    public async Task NewIssuanceCannotReusePositivelyObservedPriorOperationIdentity()
    {
        Fixture f = new(); f.Active(); f.Clock.Now = Start.AddMinutes(1); f.Policy.ForcedOperation = "fictional-existing";
        var retained = f.Store.Logins[Key(App)];
        Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await f.Request()).Status);
        Assert.AreEqual(retained, f.Store.Logins[Key(App)]); Assert.AreEqual(0, f.Channel.Windows.Count);
        Assert.AreEqual(0, f.Store.Calls.Count(c => c == "write-credential"));
        f.Policy.ForcedOperation = null;
        Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await f.Request()).Status);
        Assert.AreNotEqual("fictional-existing", f.ReadRecord().OperationId); Assert.AreEqual(1, f.Channel.Windows.Count);
    }

    [TestMethod]
    public async Task NoncanonicalWildcardOrWhitespaceVersionNeverAdmitsReadOrConditionalWork()
    {
        foreach (string version in new[] { "*", " * ", "\"*\"", " fictional-version ", "", " " })
        {
            Fixture f = new(); f.Active(); f.Clock.Now = Start.AddMinutes(1);
            f.Store.Logins[Key(App)] = f.Store.Logins[Key(App)] with { Version = version };
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await f.Request()).Status);
            Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await f.Verify()).Status);
            Assert.AreEqual(0, f.Policy.EstablishCalls); Assert.AreEqual(0, f.Policy.CheckCalls);
            Assert.AreEqual(0, f.Store.Calls.Count(c => c == "write-credential")); f.NoCandidate();
        }
    }

    [TestMethod]
    public async Task ContradictoryLegacyAttemptsNeverProduceNewBudgetEvenWithSuppliedPreparation()
    {
        foreach (var budget in new[] { LegacyBudgetEvidence.NoPriorSend, LegacyBudgetEvidence.PreservedWindow })
        {
            foreach (int attempts in new[] { -1, 6 })
            {
                Fixture f = new(); f.Store.SeedLogin(Key(App), "fictional-old-representation", attempts);
                var row = f.Store.Logins[Key(App)];
                var p = budget == LegacyBudgetEvidence.NoPriorSend ? new LegacyIssuancePreparation(Key(App), row.Version, budget, null, 0, null)
                    : new LegacyIssuancePreparation(Key(App), row.Version, budget, Start, 1, null);
                f.Store.Logins[Key(App)] = row with { LegacyPreparation = p };
                Assert.AreEqual(LoginLifecycleStatus.Unavailable, (await f.Request()).Status);
                Assert.AreEqual(0, f.Policy.EstablishCalls); Assert.AreEqual(0, f.Channel.Windows.Count); f.NoCandidate();
            }
        }
        foreach (int? attempts in new int?[] { null, 0 })
        {
            Fixture f = new(); f.Store.SeedLogin(Key(App), null, attempts);
            var row = f.Store.Logins[Key(App)]; f.Store.Logins[Key(App)] = row with
            { LegacyPreparation = new(Key(App), row.Version, LegacyBudgetEvidence.NoPriorSend, null, 0, null) };
            Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await f.Request()).Status);
            Assert.AreEqual(1, f.ReadRecord().SendCount);
        }
    }

    [TestMethod]
    public async Task ExpiryAcrossCandidateGenerationAndAwaitedUserOutcomesFencesEveryFurtherEffect()
    {
        foreach (bool legacy in new[] { false, true })
        {
            Fixture f = new(); if (legacy) f.Active(pending: LegacyPendingField.True, marker: LegacyGuidField.Present(Marker)); else f.Active();
            f.CandidateCallback = () => f.Clock.Now = Start.AddMinutes(10);
            Assert.IsNull((await f.Verify()).User);
            Assert.AreEqual(0, f.Store.Calls.Count(c => c == "reserve-legacy" || c == "create-user" || c == "link-user"));
        }
        Fixture reserved = new(); reserved.Active(Candidate, LegacyPendingField.True, LegacyGuidField.Present(Marker));
        reserved.Store.AfterUserRead = _ => reserved.Clock.Now = Start.AddMinutes(10);
        Assert.IsNull((await reserved.Verify()).User); Assert.AreEqual(0, reserved.Store.Calls.Count(c => c == "create-user" || c == "link-user"));
        Fixture created = new(); created.Active();
        created.Store.AfterConfirmed = op => { if (op == "create-user") created.Clock.Now = Start.AddMinutes(10); };
        Assert.IsNull((await created.Verify()).User); Assert.AreEqual(1, created.Store.Calls.Count(c => c == "create-user"));
        Assert.AreEqual(0, created.Store.Calls.Count(c => c == "link-user"));
        Fixture returning = new(); returning.Active(Candidate); returning.Store.SeedUser(Candidate);
        returning.Store.AfterLoginRead = _ => { if (returning.Store.ReadKeys.Count == 3) returning.Clock.Now = Start.AddMinutes(10); };
        Assert.IsNull((await returning.Verify()).User);
    }

    [TestMethod]
    public async Task CancellationDuringFinalAwaitOrCandidateCallbackCannotReturnCandidateOrBeginFurtherWrite()
    {
        foreach (int branch in new[] { 0, 1, 2, 3 })
        {
            Fixture f = new(); using CancellationTokenSource cancellation = new();
            if (branch == 0)
            {
                f.Active(Candidate); f.Store.SeedUser(Candidate);
                f.Store.AfterLoginRead = _ => { if (f.Store.ReadKeys.Count == 3) cancellation.Cancel(); };
            }
            else if (branch == 1)
            {
                f.Active(); f.Store.AfterUserRead = _ => { if (f.Store.Calls.Count(c => c == "read-user") == 2) cancellation.Cancel(); };
            }
            else if (branch == 2)
            {
                f.Active(Candidate, LegacyPendingField.True, LegacyGuidField.Present(Marker)); f.Store.SeedUser(Candidate, marker: LegacyGuidField.Present(Marker));
                f.Store.AfterUserRead = _ => { if (f.Store.Calls.Count(c => c == "read-user") == 2) cancellation.Cancel(); };
            }
            else { f.Active(); f.CandidateCallback = cancellation.Cancel; }
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => f.NewWorker().VerifyEmailAsync(App, Mailbox, FictionalCode, cancellation.Token));
            if (branch == 3) Assert.AreEqual(0, f.Store.Calls.Count(c => c == "create-user" || c == "link-user"));
        }
        Fixture delivery = new(); using CancellationTokenSource deliveryCancel = new(); delivery.Channel.AfterDelivery = deliveryCancel.Cancel;
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => delivery.NewWorker().RequestEmailAsync(App, Mailbox, deliveryCancel.Token));
        Assert.AreEqual(1, delivery.Channel.Windows.Count); // a prior accepted effect is not retried
    }
}

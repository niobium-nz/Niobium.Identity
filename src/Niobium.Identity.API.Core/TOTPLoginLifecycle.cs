using System.Diagnostics.CodeAnalysis;
using Niobium.Database.StorageTable;

namespace Niobium.Identity.API;

// Only a qualified point read can establish absence. An uncertain write
// cannot authorize a later step, including after a lost response.
internal enum LoginLifecycleReadOutcome { Unknown = 0, Missing, Present }
internal enum LoginLifecycleWriteOutcome { Unknown = 0, Confirmed, Rejected }
internal enum LoginLifecyclePermit { Unknown = 0, Granted, Limited }
internal enum LoginLifecycleScope { Unknown = 0, Admitted, Denied }
internal enum LoginLifecycleProof { Unknown = 0, Match, Mismatch }
internal enum LoginLifecycleDelivery { Unknown = 0, Accepted, Refused }
internal enum LoginLifecycleStatus { Unknown = 0, Invalid, Limited, Unavailable, Denied, DeliveryAccepted, VerifiedUserCandidate }
internal enum LegacyBudgetEvidence { Unknown = 0, NoPriorSend, PreservedWindow }
internal enum LegacySendMetadataShape { Unobserved = 0, Unresolved, ObservedHistoricalWindowShape }

internal readonly record struct DeliveredLoginKey(string Partition, string Row)
{
    public override string ToString() => nameof(DeliveredLoginKey);
}

// Positive legacy preparation is an external reviewed migration prerequisite,
// not something the lifecycle can infer from a legacy string or default field.
internal sealed record LegacyIssuancePreparation(DeliveredLoginKey Key, string Version,
    LegacyBudgetEvidence Budget, DateTimeOffset? WindowStart, int SendCount, DateTimeOffset? ResendNotBefore)
{
    public override string ToString() => nameof(LegacyIssuancePreparation);
}

internal sealed record DeliveredLoginSnapshot(DeliveredLoginKey Key, string Version,
    LegacyGuidField User, LegacyPendingField Pending, LegacyGuidField Registration,
    bool CredentialsObserved, string? Credentials, int? AttemptsLeft, LegacyIssuancePreparation? LegacyPreparation = null,
    DateTimeOffset? ObservedCreatedAt = null)
{
    public override string ToString() => nameof(DeliveredLoginSnapshot);
}

// Inert same-read legacy metadata, not preparation, eligibility or proof.
// Date/time observations are exact mapped SDK UTC values, not a current clock.
internal sealed record LegacySendMetadata(DeliveredLoginKey Key, string Version,
    DateTimeOffset WindowStart, DateTimeOffset SentAt, int Sends, bool RecordedConsumedFlag, int AttemptsLeft)
{
    public override string ToString() => nameof(LegacySendMetadata);
}

internal readonly record struct LegacySendMetadataObservation(LegacySendMetadataShape Shape, LegacySendMetadata? Metadata = null)
{
    public override string ToString() => nameof(LegacySendMetadataObservation);
}

internal sealed record DeliveredLoginRead(DeliveredLoginKey Requested, LoginLifecycleReadOutcome Outcome,
    DeliveredLoginSnapshot? Snapshot, LegacySendMetadataObservation LegacySendObservation = default)
{
    public override string ToString() => nameof(DeliveredLoginRead);
}

internal sealed record DeliveredUserRead(Guid Requested, LoginLifecycleReadOutcome Outcome, Guid? UserId,
    bool? Disabled, LegacyGuidField Registration, DateTimeOffset? ObservedCreatedAt = null)
{
    public override string ToString() => nameof(DeliveredUserRead);
}

/// <summary>Existing-repository boundary; all writes are create-only or exact conditional operations.</summary>
// Confirmed requires one qualified exact-key operation and positive readback, not just a normal SDK return.
// New rows carry the supplied UTC creation observation independently of original issuance, and omit legacy markers.
// A scoped existing legacy reservation alone permits the matching User marker. A cross-table create does not
// atomically prove a Login link; the owning caller must still check the exact conditional and readback results.
// Supplied snapshots are observations, not proof, authority or permission. Unknown never means missing.
internal interface IDeliveredLoginLifecycleStore
{
    Task<DeliveredLoginRead> ReadLoginAsync(DeliveredLoginKey key, CancellationToken cancellationToken);
    Task<DeliveredUserRead> ReadUserAsync(Guid user, CancellationToken cancellationToken);
    Task<LoginLifecycleWriteOutcome> CreateLoginAsync(DeliveredLoginKey key, string credentials, int attemptsLeft,
        DateTimeOffset createdAt, CancellationToken cancellationToken);
    // Credential-only update: preserve existing User and every legacy marker.
    Task<LoginLifecycleWriteOutcome> WriteCredentialAsync(DeliveredLoginKey key, string version, string credentials, int attemptsLeft, CancellationToken cancellationToken);
    // Existing legacy pending compatibility only; do not add a marker to a new row.
    Task<LoginLifecycleWriteOutcome> ReserveLegacyAsync(DeliveredLoginSnapshot expected, Guid user, Guid registration, CancellationToken cancellationToken);
    Task<LoginLifecycleWriteOutcome> CreateUserAsync(DeliveredLoginSnapshot expected, Guid user, Guid? legacyRegistration,
        DateTimeOffset createdAt, CancellationToken cancellationToken);
    Task<LoginLifecycleWriteOutcome> LinkUserAsync(DeliveredLoginSnapshot expected, Guid user, Guid? legacyRegistration, CancellationToken cancellationToken);
}

internal sealed record SuppliedDeliveredProof(string OperationId, string Code, string ProtectedVerifier)
{
    public override string ToString() => nameof(SuppliedDeliveredProof);
}

// The existing delivered-code key/policy and actual transport are separate
// dependencies. Tests supply only invented outcomes and transient strings.
internal interface IDeliveredLoginProofPolicy
{
    // A supplied result from the existing app and policy gate, not a new
    // app registry, entitlement decision or credential implementation.
    LoginLifecycleScope ObserveExistingScope(Guid application);
    LoginLifecyclePermit AcquireIssuancePermit();
    // Future existing proof policy must establish a fresh unique operation ID.
    // The lifecycle also refuses equality with the positively observed prior ID.
    SuppliedDeliveredProof? Establish(DeliveredLoginKey key, DateTimeOffset originalIssuedAt);
    LoginLifecycleProof Check(DeliveredLoginKey key, string operationId, string suppliedCode, string protectedVerifier);
}

internal interface IDeliveredLoginChannel
{
    Task<LoginLifecycleDelivery> DeliverAsync(Guid application, string destination,
        EstablishedNotificationDeliveryWindow window, string transientCode, CancellationToken cancellationToken);
}

internal readonly record struct AppLoginLifecycleResult(LoginLifecycleStatus Status, Guid? User = null,
    EstablishedNotificationDeliveryWindow? EstablishedWindow = null)
{
    public override string ToString() => nameof(AppLoginLifecycleResult);
}

/// <summary>Common delivered-code lifecycle. No assertion or registered route.</summary>
internal sealed class TOTPLoginLifecycle(
    IDeliveredLoginLifecycleStore store, IDeliveredLoginProofPolicy proofs, IDeliveredLoginChannel channel,
    TimeProvider clock, Func<Guid> newUserCandidate)
{
    internal static readonly TimeSpan Validity = TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SendWindow = TimeSpan.FromHours(1);
    private const int Attempts = 5;
    private const int MaximumSends = 5;

    // One coordinator operation owns one store. Bind the same host factory for
    // both tables and retain no version or account observations across requests.
    // A legacy or replaying factory is refused by the adapter before any I/O.
    internal static TOTPLoginLifecycle ForRepository(IAzureTableClientFactory factory,
        IDeliveredLoginProofPolicy proofs, IDeliveredLoginChannel channel, TimeProvider clock,
        CancellationToken operationToken) =>
        new(new DeliveredLoginRepositoryStore(new DeliveredLoginRepositoryOutcomeAdapter(factory), operationToken),
            proofs, channel, clock, Guid.NewGuid);

    // The thin existing email-channel specialization is the only supported
    // public delivered kind in this rollout. No other production channel is registered.
    internal async Task<AppLoginLifecycleResult> RequestEmailAsync(Guid application, string identity, CancellationToken cancellationToken)
    {
        if (application == Guid.Empty || Login.NormalizeEmail(identity) is not string mailbox)
            return Result(LoginLifecycleStatus.Invalid);
        cancellationToken.ThrowIfCancellationRequested();
        if (ScopeFailure(application) is LoginLifecycleStatus failure)
            return Result(failure);
        LoginLifecyclePermit permit = proofs.AcquireIssuancePermit();
        if (permit != LoginLifecyclePermit.Granted)
            return Result(permit == LoginLifecyclePermit.Limited ? LoginLifecycleStatus.Limited : LoginLifecycleStatus.Unavailable);

        DeliveredLoginRead found = await FindEmailAsync(application, identity, mailbox, cancellationToken);
        if (found.Outcome == LoginLifecycleReadOutcome.Unknown)
            return Result(LoginLifecycleStatus.Unavailable);
        DateTimeOffset now = clock.GetUtcNow().ToUniversalTime();
        if (!TryBudget(found.Snapshot, now, out DateTimeOffset windowStart, out int count, out DateTimeOffset? resendNotBefore, out string? priorOperation))
            return Result(LoginLifecycleStatus.Unavailable);
        if (resendNotBefore > now || count >= MaximumSends)
            return Result(LoginLifecycleStatus.Limited);

        SuppliedDeliveredProof? proof = proofs.Establish(found.Requested, now);
        if (proof is null || !IsCode(proof.Code) ||
            (priorOperation is not null && string.Equals(proof.OperationId, priorOperation, StringComparison.Ordinal)) ||
            !TryNewRepresentation(proof, now, windowStart, count + 1, out var record))
            return Result(LoginLifecycleStatus.Unavailable);
        if (!TryWindow(record!, out var window))
            return Result(LoginLifecycleStatus.Unavailable);
        string serialized = record!.Serialize();
        // The creation observation is taken separately from original issuance, immediately before the effect.
        DateTimeOffset creationObservation = clock.GetUtcNow().ToUniversalTime();
        if (creationObservation == default || window.RemainingAt(creationObservation) is null)
            return Result(LoginLifecycleStatus.Unavailable);
        cancellationToken.ThrowIfCancellationRequested();
        LoginLifecycleWriteOutcome write = found.Outcome == LoginLifecycleReadOutcome.Missing
            ? await store.CreateLoginAsync(found.Requested, serialized, Attempts, creationObservation, cancellationToken)
            : await store.WriteCredentialAsync(found.Requested, found.Snapshot!.Version, serialized, Attempts, cancellationToken);
        if (write != LoginLifecycleWriteOutcome.Confirmed)
            return Result(write == LoginLifecycleWriteOutcome.Rejected ? LoginLifecycleStatus.Limited : LoginLifecycleStatus.Unavailable);

        // Independently read back the exact winning record before calling the
        // separate transport; do not send on ambiguous write or changed row.
        var committed = await ReadLoginAsync(found.Requested, cancellationToken);
        var expected = found.Snapshot;
        if (committed.Outcome != LoginLifecycleReadOutcome.Present || committed.Snapshot is not { } current ||
            current.AttemptsLeft != Attempts || current.LegacyPreparation is not null ||
            !string.Equals(current.Credentials, serialized, StringComparison.Ordinal) ||
            (expected is null ? current.User.Value != Guid.Empty || current.Pending != LegacyPendingField.Missing ||
                current.Registration.State != LegacyGuidFieldState.Missing || !ExactCreation(current.ObservedCreatedAt, creationObservation) :
                current.Version == expected.Version || current.User != expected.User || current.Pending != expected.Pending ||
                current.Registration != expected.Registration || !PreservesCreation(expected.ObservedCreatedAt, current.ObservedCreatedAt)))
            return Result(LoginLifecycleStatus.Unavailable);
        cancellationToken.ThrowIfCancellationRequested();
        if (window.RemainingAt(clock.GetUtcNow()) is not TimeSpan remaining || remaining < TimeSpan.FromMilliseconds(1))
            return Result(LoginLifecycleStatus.Unavailable);
        LoginLifecycleDelivery delivered = await channel.DeliverAsync(application, mailbox, window, proof.Code, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return Result(delivered == LoginLifecycleDelivery.Accepted ? LoginLifecycleStatus.DeliveryAccepted : LoginLifecycleStatus.Unavailable);
    }

    internal async Task<AppLoginLifecycleResult> VerifyEmailAsync(Guid application, string identity, string suppliedCode,
        CancellationToken cancellationToken)
    {
        if (application == Guid.Empty || !IsCode(suppliedCode) || Login.NormalizeEmail(identity) is not string mailbox)
            return Result(LoginLifecycleStatus.Invalid);
        cancellationToken.ThrowIfCancellationRequested();
        if (ScopeFailure(application) is LoginLifecycleStatus failure)
            return Result(failure);
        DeliveredLoginRead found = await FindEmailAsync(application, identity, mailbox, cancellationToken);
        if (found.Outcome != LoginLifecycleReadOutcome.Present || found.Snapshot is not DeliveredLoginSnapshot login)
            return Result(found.Outcome == LoginLifecycleReadOutcome.Missing ? LoginLifecycleStatus.Denied : LoginLifecycleStatus.Unavailable);
        if (DeliveredCredentialRepresentation.Read(login.Credentials, out var record) != DeliveredCredentialReadShape.KnownOpaqueVerifier ||
            record is null || login.AttemptsLeft is not (>= 1 and <= Attempts) || !ExactCooldown(record))
            return Result(LoginLifecycleStatus.Denied);
        if (!TryWindow(record, out var window) || window.RemainingAt(clock.GetUtcNow()) is null)
            return Result(LoginLifecycleStatus.Denied);

        LoginLifecycleProof proof = proofs.Check(login.Key, record.OperationId, suppliedCode, record.ProtectedVerifier!);
        if (proof is not (LoginLifecycleProof.Match or LoginLifecycleProof.Mismatch))
            return Result(LoginLifecycleStatus.Unavailable);
        if (window.RemainingAt(clock.GetUtcNow()) is null)
            return Result(LoginLifecycleStatus.Denied);
        int attemptsLeft = proof == LoginLifecycleProof.Match ? 0 : login.AttemptsLeft.Value - 1;
        DeliveredCredentialRepresentation replacement = proof == LoginLifecycleProof.Match
            ? record.SuccessfulProofWriteCandidate()
            : attemptsLeft == 0 ? record.WithoutUsableVerifier() : record;
        string serialized = replacement.Serialize();
        cancellationToken.ThrowIfCancellationRequested();
        LoginLifecycleWriteOutcome write = await store.WriteCredentialAsync(login.Key, login.Version, serialized,
            attemptsLeft, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (write != LoginLifecycleWriteOutcome.Confirmed)
            return Result(write == LoginLifecycleWriteOutcome.Rejected ? LoginLifecycleStatus.Denied : LoginLifecycleStatus.Unavailable);
        if (proof != LoginLifecycleProof.Match || window.RemainingAt(clock.GetUtcNow()) is null)
            return Result(LoginLifecycleStatus.Denied);

        // Neither inactive representation nor attempts=0 establishes success:
        // only this confirmed winning request may read back its own exact consumed candidate.
        DeliveredLoginSnapshot? readback = await ReadConsumedAsync(login.Key, serialized, login.User, login.Pending,
            login.Registration, login.ObservedCreatedAt, cancellationToken);
        if (readback is null || readback.Version == login.Version || window.RemainingAt(clock.GetUtcNow()) is null)
            return Result(LoginLifecycleStatus.Unavailable);
        return await ResolveAfterConfirmedProofAsync(readback, serialized, window, cancellationToken);
    }

    private async Task<DeliveredLoginRead> FindEmailAsync(Guid application, string submitted, string mailbox, CancellationToken token)
    {
        string partition = Login.BuildPartitionKey(AuthenticationKind.Email, application.ToKey());
        string normalized = Login.BuildRowKey(mailbox);
        string? exact = Login.OriginalEmailRowKey(submitted, normalized);
        if (exact is not null)
        {
            DeliveredLoginRead first = await ReadLoginAsync(new(partition, exact), token);
            // Only positively known absence permits the historical normalized fallback.
            if (first.Outcome != LoginLifecycleReadOutcome.Missing)
                return first;
        }
        return await ReadLoginAsync(new(partition, normalized), token);
    }

    private async Task<DeliveredLoginRead> ReadLoginAsync(DeliveredLoginKey key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        DeliveredLoginRead read = await store.ReadLoginAsync(key, token);
        token.ThrowIfCancellationRequested();
        if (read is null || read.Requested != key || (read.Outcome == LoginLifecycleReadOutcome.Missing && read.Snapshot is not null))
            return new(key, LoginLifecycleReadOutcome.Unknown, null);
        if (read.Outcome == LoginLifecycleReadOutcome.Missing)
            return read;
        if (read.Outcome != LoginLifecycleReadOutcome.Present || read.Snapshot is not DeliveredLoginSnapshot s ||
            s.Key != key || !HasVersion(s.Version) || !ValidObservedCreation(s.ObservedCreatedAt) ||
            s.User.State != LegacyGuidFieldState.Present || !s.CredentialsObserved ||
            s.Pending is not (LegacyPendingField.Missing or LegacyPendingField.False or LegacyPendingField.True) ||
            !ValidMarker(s.Registration) || (s.Pending == LegacyPendingField.True && s.Registration.State != LegacyGuidFieldState.Present) ||
            (s.Pending == LegacyPendingField.Missing && s.Registration.State != LegacyGuidFieldState.Missing) ||
            (s.Pending != LegacyPendingField.True && s.User.Value == Guid.Empty && s.Registration.State != LegacyGuidFieldState.Missing))
            return new(key, LoginLifecycleReadOutcome.Unknown, null);
        return read;
    }

    private static bool TryBudget(DeliveredLoginSnapshot? snapshot, DateTimeOffset now,
        out DateTimeOffset windowStart, out int count, out DateTimeOffset? resend, out string? priorOperation)
    {
        windowStart = now; count = 0; resend = null; priorOperation = null;
        if (now == default)
            return false;
        if (snapshot is null)
            return true; // caller positively established missing row
        DeliveredCredentialReadShape shape = DeliveredCredentialRepresentation.Read(snapshot.Credentials, out var record);
        if (shape is DeliveredCredentialReadShape.KnownOpaqueVerifier or DeliveredCredentialReadShape.KnownNoUsableVerifier)
        {
            if (record is null || record.OriginalIssuedAt > now || !ExactCooldown(record) ||
                (shape == DeliveredCredentialReadShape.KnownOpaqueVerifier && snapshot.AttemptsLeft is not (>= 1 and <= Attempts)) ||
                (shape == DeliveredCredentialReadShape.KnownNoUsableVerifier && snapshot.AttemptsLeft != 0))
                return false;
            priorOperation = record.OperationId;
            windowStart = record.SendWindowStart;
            count = record.SendCount;
            resend = record.ResendNotBefore;
        }
        else
        {
            // Unknown/malformed version or legacy evidence is never a fresh
            // budget. Only exact external legacy preparation can admit old formats.
            if (shape is not (DeliveredCredentialReadShape.NullSuppliedValue or DeliveredCredentialReadShape.EmptySuppliedValue or DeliveredCredentialReadShape.LegacyOrUnrecognized) ||
                snapshot.LegacyPreparation is not LegacyIssuancePreparation p || p.Key != snapshot.Key || p.Version != snapshot.Version ||
                snapshot.AttemptsLeft is < 0 or > Attempts)
                return false;
            if (p.Budget == LegacyBudgetEvidence.NoPriorSend)
            {
                if (p.WindowStart is not null || p.SendCount != 0 || p.ResendNotBefore is not null || snapshot.AttemptsLeft > 0)
                    return false;
                return true;
            }
            if (p.Budget != LegacyBudgetEvidence.PreservedWindow || p.WindowStart is not DateTimeOffset prior ||
                prior == default || p.SendCount is < 1 or > MaximumSends)
                return false;
            windowStart = prior.ToUniversalTime(); count = p.SendCount; resend = p.ResendNotBefore?.ToUniversalTime();
            // A supplied preserved window is not a renewal. Do not admit
            // contradictory chronology or an invented future cooldown.
            if (resend is DateTimeOffset limit && (limit <= windowStart || (limit > now && limit - now > Cooldown)))
                return false;
        }
        if (windowStart > now)
            return false;
        if (now - windowStart >= SendWindow)
        {
            windowStart = now;
            count = 0;
        }
        return true;
    }

    private async Task<DeliveredLoginSnapshot?> ReadConsumedAsync(DeliveredLoginKey key, string credentials,
        LegacyGuidField user, LegacyPendingField pending, LegacyGuidField registration,
        DateTimeOffset? observedCreatedAt, CancellationToken token)
    {
        DeliveredLoginRead read = await ReadLoginAsync(key, token);
        if (read.Outcome != LoginLifecycleReadOutcome.Present || read.Snapshot is not DeliveredLoginSnapshot s ||
            s.AttemptsLeft != 0 || s.LegacyPreparation is not null || !string.Equals(s.Credentials, credentials, StringComparison.Ordinal) ||
            s.User != user || s.Pending != pending || s.Registration != registration ||
            !PreservesCreation(observedCreatedAt, s.ObservedCreatedAt))
            return null;
        return s;
    }

    private async Task<AppLoginLifecycleResult> ResolveAfterConfirmedProofAsync(DeliveredLoginSnapshot login,
        string consumed, EstablishedNotificationDeliveryWindow window, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (window.RemainingAt(clock.GetUtcNow()) is null)
            return Result(LoginLifecycleStatus.Denied);

        if (login.Pending == LegacyPendingField.True)
        {
            // Preserve old pending marker recovery, never reinterpret a reservation as a link.
            Guid marker = login.Registration.Value;
            Guid reserved = login.User.Value;
            if (reserved == Guid.Empty)
            {
                token.ThrowIfCancellationRequested();
                if (window.RemainingAt(clock.GetUtcNow()) is null)
                    return Result(LoginLifecycleStatus.Denied);
                reserved = newUserCandidate();
                token.ThrowIfCancellationRequested();
                if (reserved == Guid.Empty || window.RemainingAt(clock.GetUtcNow()) is null || await store.ReserveLegacyAsync(login, reserved, marker, token) != LoginLifecycleWriteOutcome.Confirmed)
                    return Result(LoginLifecycleStatus.Unavailable);
                token.ThrowIfCancellationRequested();
                var reservedRead = await ReadConsumedAsync(login.Key, consumed, LegacyGuidField.Present(reserved),
                    LegacyPendingField.True, login.Registration, login.ObservedCreatedAt, token);
                if (reservedRead is null || reservedRead.Version == login.Version || window.RemainingAt(clock.GetUtcNow()) is null)
                    return Result(LoginLifecycleStatus.Unavailable);
                login = reservedRead;
            }
            DeliveredUserRead legacy = await store.ReadUserAsync(reserved, token);
            token.ThrowIfCancellationRequested();
            DateTimeOffset? createdLegacyAt = null;
            if (KnownMissingUser(legacy, reserved))
            {
                DateTimeOffset creationObservation = clock.GetUtcNow().ToUniversalTime();
                token.ThrowIfCancellationRequested();
                if (creationObservation == default || window.RemainingAt(creationObservation) is null ||
                    await store.CreateUserAsync(login, reserved, marker, creationObservation, token) != LoginLifecycleWriteOutcome.Confirmed)
                    return Result(LoginLifecycleStatus.Unavailable);
                createdLegacyAt = creationObservation;
                token.ThrowIfCancellationRequested();
                legacy = await store.ReadUserAsync(reserved, token);
            }
            token.ThrowIfCancellationRequested();
            if (!ActiveUser(legacy, reserved) || legacy.Registration != login.Registration ||
                (createdLegacyAt is DateTimeOffset expectedCreated && !ExactCreation(legacy.ObservedCreatedAt, expectedCreated)) ||
                window.RemainingAt(clock.GetUtcNow()) is null ||
                await store.LinkUserAsync(login, reserved, marker, token) != LoginLifecycleWriteOutcome.Confirmed)
                return Result(LoginLifecycleStatus.Unavailable);
            token.ThrowIfCancellationRequested();
            var final = await ReadConsumedAsync(login.Key, consumed, LegacyGuidField.Present(reserved),
                LegacyPendingField.False, login.Registration, login.ObservedCreatedAt, token);
            if (final is null || final.Version == login.Version || window.RemainingAt(clock.GetUtcNow()) is null)
                return Result(LoginLifecycleStatus.Unavailable);
            var finalUser = await store.ReadUserAsync(reserved, token);
            token.ThrowIfCancellationRequested();
            if (!ActiveUser(finalUser, reserved) || finalUser.Registration != login.Registration ||
                !PreservesCreation(legacy.ObservedCreatedAt, finalUser.ObservedCreatedAt) ||
                window.RemainingAt(clock.GetUtcNow()) is null)
                return Result(LoginLifecycleStatus.Unavailable);
            return Result(LoginLifecycleStatus.VerifiedUserCandidate, reserved, window);
        }

        if (login.User.Value != Guid.Empty)
        {
            Guid linked = login.User.Value;
            var existing = await store.ReadUserAsync(linked, token);
            token.ThrowIfCancellationRequested();
            if (!ActiveUser(existing, linked))
                return Result(KnownMissingUser(existing, linked) || KnownDisabledUser(existing, linked)
                    ? LoginLifecycleStatus.Denied : LoginLifecycleStatus.Unavailable);
            var retained = await ReadConsumedAsync(login.Key, consumed, login.User, login.Pending, login.Registration, login.ObservedCreatedAt, token);
            token.ThrowIfCancellationRequested();
            return retained is not null && retained.Version == login.Version && window.RemainingAt(clock.GetUtcNow()) is not null
                ? Result(LoginLifecycleStatus.VerifiedUserCandidate, linked, window) : Result(LoginLifecycleStatus.Unavailable);
        }

        // Genuinely unlinked, confirmed consumed issuance only. Preserve any
        // previously committed ID; an uncertain candidate or link is never retried here.
        token.ThrowIfCancellationRequested();
        if (window.RemainingAt(clock.GetUtcNow()) is null)
            return Result(LoginLifecycleStatus.Denied);
        Guid candidate = newUserCandidate();
        DateTimeOffset candidateCreatedAt = clock.GetUtcNow().ToUniversalTime();
        token.ThrowIfCancellationRequested();
        if (candidate == Guid.Empty || candidateCreatedAt == default || window.RemainingAt(candidateCreatedAt) is null ||
            await store.CreateUserAsync(login, candidate, null, candidateCreatedAt, token) != LoginLifecycleWriteOutcome.Confirmed)
            return Result(LoginLifecycleStatus.Unavailable);
        token.ThrowIfCancellationRequested();
        var createdUser = await store.ReadUserAsync(candidate, token);
        token.ThrowIfCancellationRequested();
        if (!ActiveUser(createdUser, candidate) || createdUser.Registration.State != LegacyGuidFieldState.Missing ||
            !ExactCreation(createdUser.ObservedCreatedAt, candidateCreatedAt) || window.RemainingAt(clock.GetUtcNow()) is null ||
            await store.LinkUserAsync(login, candidate, null, token) != LoginLifecycleWriteOutcome.Confirmed)
            return Result(LoginLifecycleStatus.Unavailable);
        token.ThrowIfCancellationRequested();
        var linkedRead = await ReadConsumedAsync(login.Key, consumed, LegacyGuidField.Present(candidate), login.Pending, login.Registration, login.ObservedCreatedAt, token);
        if (linkedRead is null || linkedRead.Version == login.Version || window.RemainingAt(clock.GetUtcNow()) is null)
            return Result(LoginLifecycleStatus.Unavailable);
        var linkedUser = await store.ReadUserAsync(candidate, token);
        token.ThrowIfCancellationRequested();
        if (!ActiveUser(linkedUser, candidate) || linkedUser.Registration.State != LegacyGuidFieldState.Missing ||
            !ExactCreation(linkedUser.ObservedCreatedAt, candidateCreatedAt) || window.RemainingAt(clock.GetUtcNow()) is null)
            return Result(LoginLifecycleStatus.Unavailable);
        return Result(LoginLifecycleStatus.VerifiedUserCandidate, candidate, window);
    }

    // The already established window is carried only on the exact winning
    // internal candidate, never a public result or a renewed issuance.
    internal bool IsCurrentCandidate(AppLoginLifecycleResult candidate) =>
        candidate.Status == LoginLifecycleStatus.VerifiedUserCandidate && candidate.User is Guid user && user != Guid.Empty &&
        candidate.EstablishedWindow is { } window && window.RemainingAt(clock.GetUtcNow()) is not null;

    private LoginLifecycleStatus? ScopeFailure(Guid application) => proofs.ObserveExistingScope(application) switch
    {
        LoginLifecycleScope.Admitted => null,
        LoginLifecycleScope.Denied => LoginLifecycleStatus.Denied,
        _ => LoginLifecycleStatus.Unavailable,
    };

    private static bool TryNewRepresentation(SuppliedDeliveredProof proof, DateTimeOffset now, DateTimeOffset window, int count,
        out DeliveredCredentialRepresentation? record)
    {
        record = null;
        try
        {
            record = DeliveredCredentialRepresentation.FromEstablished(proof.OperationId, now, window, count,
                now.Add(Cooldown), proof.ProtectedVerifier);
            return record.ProtectedVerifier is not null;
        }
        catch (ArgumentException) { return false; }
    }

    private static bool TryWindow(DeliveredCredentialRepresentation record, [NotNullWhen(true)] out EstablishedNotificationDeliveryWindow? window)
    {
        window = null;
        try
        {
            window = EstablishedNotificationDeliveryWindow.FromEstablished(record.OperationId, record.OriginalIssuedAt, Validity);
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    private static bool ExactCooldown(DeliveredCredentialRepresentation record)
    {
        try { return record.ResendNotBefore is null ? record.ProtectedVerifier is null
            : record.ResendNotBefore == record.OriginalIssuedAt.Add(Cooldown); }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    // Null is unobserved, not a claim of physical absence. Any positive observation must be UTC;
    // once positively observed, neither loss nor change can qualify a later same-row readback.
    private static bool ValidObservedCreation(DateTimeOffset? observed) =>
        observed is null || (observed.Value != default && observed.Value.Offset == TimeSpan.Zero);
    private static bool ExactCreation(DateTimeOffset? observed, DateTimeOffset expected) =>
        expected != default && expected.Offset == TimeSpan.Zero && observed is DateTimeOffset actual && actual.EqualsExact(expected);
    private static bool PreservesCreation(DateTimeOffset? prior, DateTimeOffset? observed) =>
        ValidObservedCreation(observed) && (prior is null || ExactCreation(observed, prior.Value));
    private static bool IsCode(string? code) => code is { Length: 6 } && code.All(char.IsAsciiDigit);
    private static bool HasVersion(string? version) => !string.IsNullOrWhiteSpace(version) &&
        !version.Contains('*') && version.AsSpan().Trim().SequenceEqual(version);
    private static bool ValidMarker(LegacyGuidField marker) => marker.State == LegacyGuidFieldState.Missing ||
        marker.State == LegacyGuidFieldState.Present && marker.Value != Guid.Empty;
    private static bool KnownMissingUser(DeliveredUserRead? read, Guid id) => id != Guid.Empty && read is not null && read.Requested == id &&
        read.Outcome == LoginLifecycleReadOutcome.Missing && read.UserId is null && read.Disabled is null &&
        read.Registration.State == LegacyGuidFieldState.Unobserved && read.ObservedCreatedAt is null;
    private static bool KnownDisabledUser(DeliveredUserRead? read, Guid id) => id != Guid.Empty && read is not null && read.Requested == id &&
        read.Outcome == LoginLifecycleReadOutcome.Present && read.UserId == id && read.Disabled == true &&
        ValidMarker(read.Registration) && ValidObservedCreation(read.ObservedCreatedAt);
    private static bool ActiveUser(DeliveredUserRead? read, Guid id) => id != Guid.Empty && read is not null && read.Requested == id &&
        read.Outcome == LoginLifecycleReadOutcome.Present && read.UserId == id && read.Disabled == false &&
        ValidMarker(read.Registration) && ValidObservedCreation(read.ObservedCreatedAt);
    private static AppLoginLifecycleResult Result(LoginLifecycleStatus status, Guid? user = null,
        EstablishedNotificationDeliveryWindow? window = null) => new(status, user, window);
}

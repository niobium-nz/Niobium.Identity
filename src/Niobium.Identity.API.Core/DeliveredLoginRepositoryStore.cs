namespace Niobium.Identity.API;

/// <summary>
/// Unregistered, single-operation composition of the persistence facets.
/// The owning lifecycle supplies proof/authority separately. This store
/// associates observations and persistence outcomes, never verifies proof,
/// creates eligibility, grants authority or selects another identity.
/// </summary>
internal sealed class DeliveredLoginRepositoryStore(
    DeliveredLoginRepositoryOutcomeAdapter adapter,
    CancellationToken operationToken,
    LegacyIssuancePreparation? suppliedPreparation = null) : IDeliveredLoginLifecycleStore
{
    private enum Phase
    {
        Initial, AwaitCreateRead, AwaitCredentialRead, CredentialObserved,
        AwaitReservationRead, ReservationObserved, AwaitLinkedRead, LinkedObserved,
        Finished, Refused,
    }

    // No static/shared state, operation registry, logging or durable
    // evidence. The caller must construct one store for one operation and
    // discard it on every owning exit, including an early negative result.
    private Phase phase = Phase.Initial;
    private LegacyIssuancePreparation? preparation = suppliedPreparation;
    private int busy;
    private bool alternateRead;
    private DeliveredLoginRead? initial;
    private DeliveredLoginKey? selected;
    private DeliveredLoginSnapshot? original;
    private DeliveredLoginSnapshot? retained;
    private DeliveredLoginRead? retainedObservation;
    private DeliveredLoginRead? confirmedMutationRead;
    private string? writtenOpaque;
    private int writtenAttempts;
    private DateTimeOffset loginCreated;
    private Guid reference;
    private LegacyPendingField linkedPending;
    private DeliveredUserRead? userObservation;
    private CandidateCreation? creation;

    private sealed record CandidateCreation(DeliveredLoginSnapshot Original, Guid User,
        Guid? Marker, DateTimeOffset Created)
    {
        public override string ToString() => nameof(CandidateCreation);
    }

    public async Task<DeliveredLoginRead> ReadLoginAsync(DeliveredLoginKey key, CancellationToken token)
    {
        if (!Enter(token)) return UnknownLogin(key);
        try
        {
            if (phase == Phase.Initial)
            {
                // Existing lifecycle may choose its one historical spelling
                // fallback after positive absence. The store never chooses it.
                if (initial is not null)
                {
                    if (alternateRead || initial.Outcome != LoginLifecycleReadOutcome.Missing ||
                        initial.Requested == key || initial.Requested.Partition != key.Partition ||
                        Login.NormalizeEmail(initial.Requested.Row) is not string mailbox ||
                        Login.BuildRowKey(mailbox) != key.Row ||
                        Login.OriginalEmailRowKey(initial.Requested.Row, key.Row) != initial.Requested.Row)
                        return RefuseLogin(key);
                    alternateRead = true;
                }
                var read = await adapter.ReadLoginAsync(key, token);
                token.ThrowIfCancellationRequested();
                if (read.Requested == key && read.Outcome == LoginLifecycleReadOutcome.Missing && read.Snapshot is null)
                {
                    // A supplied qualification for a row contradicted by
                    // positive current absence cannot become fresh creation.
                    if (preparation?.Key == key) return RefuseLogin(key);
                    initial = read;
                    return read;
                }
                if (!ObservedLogin(read, key)) return RefuseLogin(key);
                if (preparation is not null)
                {
                    // Only attach the separately supplied positive preserved
                    // observation to its exact earlier version. No budget is
                    // derived or reset and omitted Credentials remains unknown.
                    var snapshot = read.Snapshot!;
                    if (!MatchesSuppliedPreparation(read, preparation))
                        return RefuseLogin(key);
                    read = read with { Snapshot = snapshot with { LegacyPreparation = preparation } };
                }
                initial = read;
                return read;
            }

            if (selected != key || phase is not (Phase.AwaitCreateRead or Phase.AwaitCredentialRead or
                Phase.AwaitReservationRead or Phase.AwaitLinkedRead or Phase.CredentialObserved))
                return RefuseLogin(key);
            if (phase == Phase.CredentialObserved &&
                (retained is null || retained.Pending == LegacyPendingField.True ||
                 retained.User.Value == Guid.Empty || creation is not null ||
                 !PositiveUser(userObservation, retained.User.Value)))
                return RefuseLogin(key);

            var current = await adapter.ReadLoginAsync(key, token);
            token.ThrowIfCancellationRequested();
            if (!ObservedLogin(current, key) || current.Snapshot!.LegacyPreparation is not null)
                return RefuseLogin(key);
            if (phase != Phase.CredentialObserved)
            {
                // The adapter already read the exact positive post-write
                // version. A second point read cannot replace that witness
                // with a later version, even when mapped fields still match.
                if (confirmedMutationRead is null ||
                    !SameLoginObservation(confirmedMutationRead, current))
                    return RefuseLogin(key);
                confirmedMutationRead = null;
            }
            var snapshotNow = current.Snapshot!;
            switch (phase)
            {
                case Phase.AwaitCreateRead:
                    if (snapshotNow.User != LegacyGuidField.Present(Guid.Empty) || snapshotNow.Pending != LegacyPendingField.Missing ||
                        snapshotNow.Registration != LegacyGuidField.Missing || snapshotNow.Credentials != writtenOpaque ||
                        snapshotNow.AttemptsLeft != writtenAttempts || !ExactDate(snapshotNow.ObservedCreatedAt, loginCreated) ||
                        current.LegacySendObservation != default)
                        return RefuseLogin(key);
                    phase = Phase.Finished;
                    break;
                case Phase.AwaitCredentialRead:
                    if (!ChangedAndPreserved(original!, snapshotNow, original!.User, original.Pending,
                        writtenOpaque, writtenAttempts))
                        return RefuseLogin(key);
                    // Nonzero attempts cannot lead to a consumed-state
                    // persistence transition. Zero alone does not prove a
                    // successful verification; the owning caller still
                    // carries that independent authority boundary.
                    retained = snapshotNow;
                    retainedObservation = current;
                    phase = writtenAttempts == 0 ? Phase.CredentialObserved : Phase.Finished;
                    break;
                case Phase.AwaitReservationRead:
                    if (!ChangedAndPreserved(original!, snapshotNow, LegacyGuidField.Present(reference),
                        original!.Pending, original.Credentials, original.AttemptsLeft))
                        return RefuseLogin(key);
                    retained = snapshotNow;
                    retainedObservation = current;
                    phase = Phase.ReservationObserved;
                    break;
                case Phase.AwaitLinkedRead:
                    if (!ChangedAndPreserved(original!, snapshotNow, LegacyGuidField.Present(reference),
                        linkedPending, original!.Credentials, original.AttemptsLeft))
                        return RefuseLogin(key);
                    retained = snapshotNow;
                    retainedObservation = current;
                    phase = Phase.LinkedObserved;
                    break;
                case Phase.CredentialObserved:
                    // Returning link: never replace the initial positive
                    // post-write observation with a later version.
                    if (retainedObservation is null || !SameLoginObservation(retainedObservation, current))
                        return RefuseLogin(key);
                    phase = Phase.Finished;
                    break;
            }
            return current;
        }
        catch { phase = Phase.Refused; throw; }
        finally { Exit(); }
    }

    public async Task<DeliveredUserRead> ReadUserAsync(Guid user, CancellationToken token)
    {
        if (!Enter(token)) return UnknownUser(user);
        try
        {
            if (phase == Phase.LinkedObserved)
            {
                if (retained?.User != LegacyGuidField.Present(user) || userObservation is null)
                    return RefuseUser(user);
                var final = await adapter.ReadUserAsync(user, token);
                token.ThrowIfCancellationRequested();
                if (!PositiveUser(final, user) || final.Registration != userObservation.Registration ||
                    !PreservesDate(userObservation.ObservedCreatedAt, final.ObservedCreatedAt))
                    return RefuseUser(user);
                phase = Phase.Finished;
                return final;
            }
            if (!AfterCredentialOrReservation() || user == Guid.Empty || retained is null || userObservation is not null)
                return RefuseUser(user);
            // The only possible identity is the retained link/reservation,
            // or the same new candidate whose create was confirmed here.
            if (creation is not null ? creation.User != user : retained.User != LegacyGuidField.Present(user))
                return RefuseUser(user);
            var observed = await adapter.ReadUserAsync(user, token);
            token.ThrowIfCancellationRequested();
            if (observed.Requested != user || observed.Outcome == LoginLifecycleReadOutcome.Unknown)
                return RefuseUser(user);
            if (observed.Outcome == LoginLifecycleReadOutcome.Missing)
            {
                if (!KnownMissingUser(observed, user)) return RefuseUser(user);
                // Only an already-reserved legacy identity may be created
                // after a positive missing User read. Existing linked users
                // cannot be replaced; caller sees the exact missing outcome.
                if (creation is not null || retained.Pending != LegacyPendingField.True)
                    phase = Phase.Refused;
                else
                    userObservation = observed;
                return observed;
            }
            if (!PositiveUser(observed, user))
            {
                phase = Phase.Refused;
                return observed;
            }
            if (creation is not null &&
                (observed.Registration != ExpectedMarker(creation.Marker) ||
                 !ExactDate(observed.ObservedCreatedAt, creation.Created)) ||
                retained.Pending == LegacyPendingField.True && observed.Registration != retained.Registration)
                return RefuseUser(user);
            userObservation = observed;
            return observed;
        }
        catch { phase = Phase.Refused; throw; }
        finally { Exit(); }
    }

    public async Task<LoginLifecycleWriteOutcome> CreateLoginAsync(DeliveredLoginKey key, string credentials,
        int attemptsLeft, DateTimeOffset createdAt, CancellationToken token)
    {
        if (!Enter(token)) return LoginLifecycleWriteOutcome.Unknown;
        try
        {
            if (phase != Phase.Initial || preparation is not null || initial is null || initial.Requested != key ||
                initial.Outcome != LoginLifecycleReadOutcome.Missing)
                return RefuseWrite();
            selected = key;
            phase = Phase.Refused; // No repeat after any attempted outcome.
            var mutation = await adapter.CreateLoginObservedAsync(key, initial, credentials, attemptsLeft, createdAt, token);
            token.ThrowIfCancellationRequested();
            var outcome = RetainMutationObservation(mutation, key);
            if (outcome == LoginLifecycleWriteOutcome.Confirmed)
            {
                writtenOpaque = credentials; writtenAttempts = attemptsLeft; loginCreated = createdAt;
                phase = Phase.AwaitCreateRead;
            }
            return outcome;
        }
        catch { phase = Phase.Refused; throw; }
        finally { Exit(); }
    }

    public async Task<LoginLifecycleWriteOutcome> WriteCredentialAsync(DeliveredLoginKey key, string version,
        string credentials, int attemptsLeft, CancellationToken token)
    {
        if (!Enter(token)) return LoginLifecycleWriteOutcome.Unknown;
        try
        {
            if (phase != Phase.Initial || initial is null || !ObservedLogin(initial, key) ||
                initial.Snapshot!.Version != version)
                return RefuseWrite();
            selected = key;
            original = initial.Snapshot;
            phase = Phase.Refused;
            var mutation = await adapter.WriteCredentialObservedAsync(key, version, credentials, attemptsLeft, token);
            token.ThrowIfCancellationRequested();
            var outcome = RetainMutationObservation(mutation, key);
            if (outcome == LoginLifecycleWriteOutcome.Confirmed)
            {
                writtenOpaque = credentials; writtenAttempts = attemptsLeft;
                phase = Phase.AwaitCredentialRead;
            }
            return outcome;
        }
        catch { phase = Phase.Refused; throw; }
        finally { Exit(); }
    }

    public async Task<LoginLifecycleWriteOutcome> ReserveLegacyAsync(DeliveredLoginSnapshot expected,
        Guid user, Guid registration, CancellationToken token)
    {
        if (!Enter(token)) return LoginLifecycleWriteOutcome.Unknown;
        try
        {
            if (phase != Phase.CredentialObserved || retained is null || !SameSnapshot(retained, expected) ||
                creation is not null || userObservation is not null)
                return RefuseWrite();
            original = retained;
            phase = Phase.Refused;
            var mutation = await adapter.ReserveLegacyObservedAsync(original, user, registration, token);
            token.ThrowIfCancellationRequested();
            var outcome = RetainMutationObservation(mutation, original.Key);
            if (outcome == LoginLifecycleWriteOutcome.Confirmed)
            {
                reference = user;
                phase = Phase.AwaitReservationRead;
            }
            return outcome;
        }
        catch { phase = Phase.Refused; throw; }
        finally { Exit(); }
    }

    public async Task<LoginLifecycleWriteOutcome> CreateUserAsync(DeliveredLoginSnapshot expected,
        Guid user, Guid? legacyRegistration, DateTimeOffset createdAt, CancellationToken token)
    {
        if (!Enter(token)) return LoginLifecycleWriteOutcome.Unknown;
        try
        {
            if (!AfterCredentialOrReservation() || retained is null || !SameSnapshot(retained, expected) ||
                creation is not null || (legacyRegistration is null ? userObservation is not null :
                    !KnownMissingUser(userObservation, user)))
                return RefuseWrite();
            var previous = phase;
            phase = Phase.Refused;
            var outcome = legacyRegistration is Guid marker
                ? await adapter.CreateLegacyUserAsync(retained, user, marker, userObservation, createdAt, token)
                : await adapter.CreateUserAsync(retained, user, null, createdAt, token);
            token.ThrowIfCancellationRequested();
            if (outcome == LoginLifecycleWriteOutcome.Confirmed)
            {
                creation = new(retained, user, legacyRegistration, createdAt);
                userObservation = null; // Require separate new observation.
                phase = previous;
            }
            return outcome;
        }
        catch { phase = Phase.Refused; throw; }
        finally { Exit(); }
    }

    public async Task<LoginLifecycleWriteOutcome> LinkUserAsync(DeliveredLoginSnapshot expected,
        Guid user, Guid? legacyRegistration, CancellationToken token)
    {
        if (!Enter(token)) return LoginLifecycleWriteOutcome.Unknown;
        try
        {
            if (!AfterCredentialOrReservation() || retained is null || !SameSnapshot(retained, expected) ||
                !PositiveUser(userObservation, user) ||
                (creation is not null && (creation.User != user || creation.Marker != legacyRegistration ||
                    !SameSnapshot(creation.Original, retained))) ||
                (legacyRegistration is null && creation is null))
                return RefuseWrite();
            original = retained;
            phase = Phase.Refused; // A link attempt never gets reused.
            var mutation = legacyRegistration is Guid marker
                ? await adapter.LinkLegacyUserObservedAsync(original, user, marker,
                    creation is null ? null : LoginLifecycleWriteOutcome.Confirmed, userObservation, creation?.Created, token)
                : await adapter.LinkUserObservedAsync(original, user, null, LoginLifecycleWriteOutcome.Confirmed,
                    userObservation, creation!.Created, token);
            token.ThrowIfCancellationRequested();
            var outcome = RetainMutationObservation(mutation, original.Key);
            if (outcome == LoginLifecycleWriteOutcome.Confirmed)
            {
                reference = user;
                linkedPending = legacyRegistration is null ? original.Pending : LegacyPendingField.False;
                phase = Phase.AwaitLinkedRead;
            }
            return outcome;
        }
        catch { phase = Phase.Refused; throw; }
        finally { Exit(); }
    }

    private LoginLifecycleWriteOutcome RetainMutationObservation(DeliveredLoginMutationObservation mutation,
        DeliveredLoginKey key)
    {
        if (mutation.Outcome != LoginLifecycleWriteOutcome.Confirmed) return mutation.Outcome;
        if (confirmedMutationRead is not null || mutation.Readback is not { } read ||
            !ObservedLogin(read, key) || read.Snapshot!.LegacyPreparation is not null)
            return LoginLifecycleWriteOutcome.Unknown;
        confirmedMutationRead = read;
        return LoginLifecycleWriteOutcome.Confirmed;
    }

    private bool Enter(CancellationToken token)
    {
        if (token != operationToken) return false;
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
        {
            // Never clear the evidence held by an in-flight owner.
            token.ThrowIfCancellationRequested();
            return false;
        }
        if (token.IsCancellationRequested)
        {
            // This canceled entry owns the gate and can safely retire the
            // otherwise idle operation before propagating its cancellation.
            phase = Phase.Refused;
            Exit();
            token.ThrowIfCancellationRequested();
        }
        return true;
    }

    private void Exit()
    {
        // Only the gate owner retires and releases its references.
        if (operationToken.IsCancellationRequested) phase = Phase.Refused;
        if (phase is Phase.Finished or Phase.Refused)
        {
            initial = null; selected = null; original = null; retained = null; preparation = null;
            writtenOpaque = null; userObservation = null; creation = null;
            retainedObservation = null; confirmedMutationRead = null;
        }
        Volatile.Write(ref busy, 0);
    }
    private bool AfterCredentialOrReservation() => phase is Phase.CredentialObserved or Phase.ReservationObserved;

    private DeliveredLoginRead RefuseLogin(DeliveredLoginKey key)
    {
        phase = Phase.Refused;
        return UnknownLogin(key);
    }

    private DeliveredUserRead RefuseUser(Guid user)
    {
        phase = Phase.Refused;
        return UnknownUser(user);
    }

    private LoginLifecycleWriteOutcome RefuseWrite()
    {
        phase = Phase.Refused;
        return LoginLifecycleWriteOutcome.Unknown;
    }

    private static DeliveredLoginRead UnknownLogin(DeliveredLoginKey key) => new(key, LoginLifecycleReadOutcome.Unknown, null);
    private static DeliveredUserRead UnknownUser(Guid user) => new(user, LoginLifecycleReadOutcome.Unknown, null, null, default);

    private static bool ObservedLogin(DeliveredLoginRead read, DeliveredLoginKey key) =>
        read.Requested == key && read.Outcome == LoginLifecycleReadOutcome.Present && read.Snapshot is { } s &&
        s.Key == key && s.User.State == LegacyGuidFieldState.Present && s.CredentialsObserved &&
        s.Pending is LegacyPendingField.Missing or LegacyPendingField.False or LegacyPendingField.True &&
        ValidMarker(s.Registration) &&
        (s.Pending != LegacyPendingField.True || s.Registration.State == LegacyGuidFieldState.Present) &&
        (s.Pending != LegacyPendingField.Missing || s.Registration == LegacyGuidField.Missing) &&
        (s.Pending == LegacyPendingField.True || s.User.Value != Guid.Empty || s.Registration == LegacyGuidField.Missing);

    private static bool MatchesSuppliedPreparation(DeliveredLoginRead read, LegacyIssuancePreparation preparation) =>
        read.Snapshot is { } s && s.CredentialsObserved && s.Key == preparation.Key && s.Version == preparation.Version &&
        preparation.Budget == LegacyBudgetEvidence.PreservedWindow &&
        read.LegacySendObservation is { Shape: LegacySendMetadataShape.ObservedHistoricalWindowShape, Metadata: { } metadata } &&
        metadata.Key == s.Key && metadata.Version == s.Version && ExactDate(preparation.WindowStart, metadata.WindowStart) &&
        preparation.SendCount == metadata.Sends &&
        // Check the externally supplied historical cooldown evidence, never
        // construct it or treat the recorded flag as a current proof. A
        // known prior send without recorded consumption may not lose its
        // original cooldown observation.
        (preparation.ResendNotBefore is DateTimeOffset cooldown
            ? ValidDate(cooldown) && cooldown - metadata.SentAt == TimeSpan.FromMinutes(1)
            : metadata.RecordedConsumedFlag);

    private static bool ChangedAndPreserved(DeliveredLoginSnapshot before, DeliveredLoginSnapshot after,
        LegacyGuidField user, LegacyPendingField pending, string? opaque, int? attempts) =>
        before.Key == after.Key && before.Version != after.Version && after.User == user && after.Pending == pending &&
        before.Registration == after.Registration && after.CredentialsObserved && after.Credentials == opaque &&
        after.AttemptsLeft == attempts && after.LegacyPreparation is null &&
        PreservesDate(before.ObservedCreatedAt, after.ObservedCreatedAt);

    private static bool SameLoginObservation(DeliveredLoginRead first, DeliveredLoginRead next) =>
        first.Requested == next.Requested && first.Outcome == LoginLifecycleReadOutcome.Present &&
        next.Outcome == LoginLifecycleReadOutcome.Present && first.Snapshot is { } prior &&
        SameSnapshot(prior, next.Snapshot) && SameLegacyObservation(first.LegacySendObservation, next.LegacySendObservation);

    private static bool SameLegacyObservation(LegacySendMetadataObservation first, LegacySendMetadataObservation next) =>
        first.Shape == next.Shape && (first.Metadata is null ? next.Metadata is null :
            next.Metadata is { } metadata && first.Metadata.Key == metadata.Key && first.Metadata.Version == metadata.Version &&
            first.Metadata.WindowStart.EqualsExact(metadata.WindowStart) && first.Metadata.SentAt.EqualsExact(metadata.SentAt) &&
            first.Metadata.Sends == metadata.Sends && first.Metadata.RecordedConsumedFlag == metadata.RecordedConsumedFlag &&
            first.Metadata.AttemptsLeft == metadata.AttemptsLeft);

    // After a qualified mutation, compare the exact mapped snapshot; default
    // DateTimeOffset record equality compares instants, not the supplied UTC
    // representation. Earlier preparation is never reused on this version.
    private static bool SameSnapshot(DeliveredLoginSnapshot prior, DeliveredLoginSnapshot? supplied) =>
        supplied is not null && prior.Key == supplied.Key && prior.Version == supplied.Version && prior.User == supplied.User &&
        prior.Pending == supplied.Pending && prior.Registration == supplied.Registration &&
        prior.CredentialsObserved == supplied.CredentialsObserved && prior.Credentials == supplied.Credentials &&
        prior.AttemptsLeft == supplied.AttemptsLeft && prior.LegacyPreparation is null && supplied.LegacyPreparation is null &&
        ExactDate(prior.ObservedCreatedAt, supplied.ObservedCreatedAt);

    private static bool ValidDate(DateTimeOffset value) => value != default && value.Offset == TimeSpan.Zero;
    private static bool ExactDate(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b is null : b is DateTimeOffset value && ValidDate(a.Value) && a.Value.EqualsExact(value);
    private static bool PreservesDate(DateTimeOffset? prior, DateTimeOffset? observed) =>
        (observed is null || ValidDate(observed.Value)) && (prior is null || ExactDate(prior, observed));
    private static bool ValidMarker(LegacyGuidField marker) => marker == LegacyGuidField.Missing ||
        marker.State == LegacyGuidFieldState.Present && marker.Value != Guid.Empty;
    private static LegacyGuidField ExpectedMarker(Guid? marker) =>
        marker is Guid value ? LegacyGuidField.Present(value) : LegacyGuidField.Missing;
    private static bool PositiveUser(DeliveredUserRead? read, Guid user) =>
        user != Guid.Empty && read is not null && read.Requested == user && read.Outcome == LoginLifecycleReadOutcome.Present &&
        read.UserId == user && read.Disabled == false && ValidMarker(read.Registration) &&
        (read.ObservedCreatedAt is null || ValidDate(read.ObservedCreatedAt.Value));
    private static bool KnownMissingUser(DeliveredUserRead? read, Guid user) =>
        user != Guid.Empty && read is not null && read.Requested == user && read.Outcome == LoginLifecycleReadOutcome.Missing &&
        read.UserId is null && read.Disabled is null && read.Registration.State == LegacyGuidFieldState.Unobserved &&
        read.ObservedCreatedAt is null;
}

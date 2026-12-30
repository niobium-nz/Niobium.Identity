namespace Niobium.Identity.API;

/// <summary>Review one exact email Login after retiring incompatible writers. Never registered as a login path.</summary>
internal sealed class LegacyEmailMigration(DeliveredLoginRepositoryOutcomeAdapter repository, TimeProvider clock)
{
    internal readonly record struct Inspection(LegacyEmailMigration? Owner, DeliveredLoginKey Key,
        LegacyRegistrationEvidenceShape Shape, string? Version, bool RecognizedOriginalCredential, bool Eligible)
    {
        public override string ToString() => nameof(Inspection);
    }

    internal async Task<Inspection> InspectAsync(DeliveredLoginKey key, CancellationToken token) =>
        (await ReadAsync(key, token)).Review;

    // Require the exact reviewed key and ETag, even if another legacy issuance
    // has since expired. A stale review can never apply to a replacement.
    internal async Task<LoginLifecycleWriteOutcome> PrepareAsync(DeliveredLoginKey key, Inspection reviewed,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!reviewed.Eligible || reviewed.Owner != this || reviewed.Key != key || reviewed.Version is not string version ||
            !DeliveredLoginRepositoryOutcomeAdapter.HasVersion(version))
            return LoginLifecycleWriteOutcome.Unknown;
        var (review, before, inert) = await ReadAsync(key, token);
        token.ThrowIfCancellationRequested();
        if (reviewed != review || before is null || inert is null)
            return LoginLifecycleWriteOutcome.Unknown;

        // The adapter performs one sparse conditional merge and a distinct
        // readback. Preserve reservations, completed links and unrelated fields.
        var result = await repository.WriteCredentialObservedAsync(key, version, inert, 0, token);
        token.ThrowIfCancellationRequested();
        if (result.Outcome != LoginLifecycleWriteOutcome.Confirmed) return result.Outcome;
        return result.Readback?.Snapshot is { } after && after.Key == before.Key &&
            after.User == before.User && after.Pending == before.Pending && after.Registration == before.Registration &&
            after.ObservedCreatedAt == before.ObservedCreatedAt
            ? LoginLifecycleWriteOutcome.Confirmed : LoginLifecycleWriteOutcome.Unknown;
    }

    private async Task<(Inspection Review, DeliveredLoginSnapshot? Row, string? Inert)> ReadAsync(
        DeliveredLoginKey key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Login.TryReadPartitionKey(key.Partition, out var kind, out _) || kind != AuthenticationKind.Email ||
            Login.NormalizeEmail(key.Row) is null)
            return default;

        var (read, prior) = await repository.ReadLoginPointAsync(key, forMigration: true, token);
        token.ThrowIfCancellationRequested();
        if (read.Outcome != LoginLifecycleReadOutcome.Present || read.Snapshot is not { } row ||
            row.User.State != LegacyGuidFieldState.Present)
            return default;

        var user = LegacyUserObservation.NotObserved;
        bool disabledOrUnknown = false;
        if (row.User.Value != Guid.Empty)
        {
            var observed = await repository.ReadUserAsync(row.User.Value, token);
            token.ThrowIfCancellationRequested();
            if (observed.Outcome == LoginLifecycleReadOutcome.Missing)
                user = LegacyUserObservation.ConfirmedAbsent(observed.Requested);
            else if (observed.Outcome == LoginLifecycleReadOutcome.Present && observed.UserId is Guid actual)
            {
                user = LegacyUserObservation.ConfirmedPresent(observed.Requested, LegacyGuidField.Present(actual), observed.Registration);
                disabledOrUnknown = observed.Disabled != false;
            }
            else return default;
        }

        var shape = LegacyRegistrationEvidenceClassifier.Inspect(row.Pending, row.Registration, row.User, user);
        var original = Login.OriginalEmailIssuance(row.Credentials);
        Inspection review = new(this, key, shape, row.Version, original.HasValue, false);
        if (disabledOrUnknown || shape is LegacyRegistrationEvidenceShape.Unresolved or
                LegacyRegistrationEvidenceShape.NonPendingLinkMarkerDifferenceShape or
                LegacyRegistrationEvidenceShape.UnlinkedNoMarkerShape ||
            prior is not Guid id ||
            read.LegacySendObservation is not { Shape: LegacySendMetadataShape.ObservedHistoricalWindowShape, Metadata: { } send } ||
            (send.Sends == 1 && send.WindowStart != send.SentAt) ||
            (shape == LegacyRegistrationEvidenceShape.PendingWithoutReservationShape && send.RecordedConsumedFlag) ||
            clock.GetUtcNow() - send.SentAt < TOTPLoginLifecycle.Validity)
            return (review, row, null);

        // Only a completed original link could have retained this string through
        // the later typed writer. Its newer, independent send history must be intact.
        if (row.CredentialsObserved && (original is null || original >= send.WindowStart ||
            shape != LegacyRegistrationEvidenceShape.NonPendingLinkMatchingUserShape ||
            row.Registration != LegacyGuidField.Missing || user.RegistrationId != LegacyGuidField.Missing))
            return (review, row, null);

        // Only the old operation identity and rate limits survive. No old
        // credential is converted and a recorded consumed flag is never proof.
        var inert = DeliveredCredentialRepresentation.FromEstablished(id.ToString("N"), send.SentAt,
            send.WindowStart, send.Sends, send.SentAt.Add(TOTPLoginLifecycle.Cooldown), protectedVerifier: null);
        return (review with { Eligible = true }, row, inert.Serialize());
    }
}

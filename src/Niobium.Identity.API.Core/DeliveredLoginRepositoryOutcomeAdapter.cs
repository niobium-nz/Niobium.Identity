using System.Net.Http.Headers;
using Microsoft.Extensions.Logging.Abstractions;
using Niobium.Database.StorageTable;

namespace Niobium.Identity.API;

// Immutable persistence outcome and actual first qualified Login point
// observation after the write. Not proof, authentication or authority.
// Unknown/rejected outcomes never supply a positive observation.
internal readonly record struct DeliveredLoginMutationObservation(
    LoginLifecycleWriteOutcome Outcome, DeliveredLoginRead? Readback = null)
{
    public override string ToString() => nameof(DeliveredLoginMutationObservation);
}

/// <summary>
/// Held, unregistered observation facet for the existing Login and User tables.
/// Exact persistence facets. External legacy preparation, runtime
/// registration and the owning authority boundary remain separate.
/// </summary>
internal sealed class DeliveredLoginRepositoryOutcomeAdapter
{
    private readonly IAzureTableClientFactory factory;
    private readonly CloudTableRepository<Dictionary<string, object>> logins;
    private readonly CloudTableRepository<Dictionary<string, object>> users;

    private static readonly string[] LoginFields =
        ["PartitionKey", "RowKey", Niobium.Database.StorageTable.Constants.AzureTableETagKey, "User", "RegistrationPending", "RegistrationID", "Credentials", "AttemptsLeft", "Created"];
    private static readonly string[] LegacySendFields = ["WindowStart", "SentAt", "Sends", "EmailChallengeConsumed"];
    private static readonly string[] UserFields =
        ["PartitionKey", "RowKey", Niobium.Database.StorageTable.Constants.AzureTableETagKey, "Disabled", "RegistrationID", "Created"];

    internal DeliveredLoginRepositoryOutcomeAdapter(IAzureTableClientFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        this.factory = factory;
        logins = Repository(nameof(Login));
        users = Repository(nameof(User));
    }

    // Both repositories use this exact existing factory and their existing table
    // names. Constructing the facet creates no provider client or registration.
    private CloudTableRepository<Dictionary<string, object>> Repository(string table) =>
        new(factory, NullLogger<CloudTableRepository<Dictionary<string, object>>>.Instance) { TableName = table };

    private bool Qualified() => factory.ReportSemanticFailures && factory.GuaranteesSingleAttemptWrites;

    internal async Task<DeliveredLoginRead> ReadLoginAsync(DeliveredLoginKey key, CancellationToken token) =>
        (await ReadLoginPointAsync(key, forMigration: false, token)).Read;

    // Only the offline inventory reads an old issuance identifier. The public
    // path cannot derive a proof or fresh budget from a missing column.
    internal async Task<(DeliveredLoginRead Read, Guid? PriorIssuance)> ReadLoginPointAsync(
        DeliveredLoginKey key, bool forMigration, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ValidKey(key) || !Qualified())
            return (UnknownLogin(key), null);

        Dictionary<string, object>? row;
        try
        {
            row = await logins.RetrieveAsync(key.Partition, key.Row, cancellationToken: token);
        }
        catch (RepositoryFailureException)
        {
            token.ThrowIfCancellationRequested();
            return (UnknownLogin(key), null);
        }
        catch (HttpRequestException)
        {
            // Legacy failure is not a semantic observation.
            token.ThrowIfCancellationRequested();
            return (UnknownLogin(key), null);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            // An SDK timeout is unknown. Preserve caller cancellation.
            return (UnknownLogin(key), null);
        }
        token.ThrowIfCancellationRequested();
        if (!Qualified())
            return (UnknownLogin(key), null);
        var read = ObserveLogin(key, row);
        // A typed merge may retain an earlier string. The offline domain checks
        // that representation separately. A malformed column is never absence.
        Guid? prior = forMigration && read.Outcome == LoginLifecycleReadOutcome.Present &&
            row is not null && (!row.TryGetValue(nameof(Login.Credentials), out var stored) || stored is string) &&
            CanonicalFields(row, [nameof(Login.Challenge)]) &&
            row.TryGetValue(nameof(Login.Challenge), out var value) && value is Guid id && id != Guid.Empty
            ? id : null;
        return (read, prior);
    }

    internal async Task<DeliveredUserRead> ReadUserAsync(Guid user, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (user == Guid.Empty || !Qualified())
            return UnknownUser(user);
        DeliveredLoginKey key = new(User.BuildPartitionKey(user), User.BuildRowKey(user));
        Dictionary<string, object>? row;
        try
        {
            row = await users.RetrieveAsync(key.Partition, key.Row, cancellationToken: token);
        }
        catch (RepositoryFailureException)
        {
            token.ThrowIfCancellationRequested();
            return UnknownUser(user);
        }
        catch (HttpRequestException)
        {
            token.ThrowIfCancellationRequested();
            return UnknownUser(user);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            // An SDK timeout is unknown. Preserve caller cancellation.
            return UnknownUser(user);
        }
        token.ThrowIfCancellationRequested();
        if (!Qualified())
            return UnknownUser(user);
        return ObserveUser(user, key, row);
    }

    // Only a qualified complete point read is passed here. Present describes
    // row evidence, not eligibility. No row/proof/budget admission is inferred.
    private static DeliveredLoginRead ObserveLogin(DeliveredLoginKey key, Dictionary<string, object>? row)
    {
        if (row is null)
            return new(key, LoginLifecycleReadOutcome.Missing, null);
        if (!CanonicalFields(row, LoginFields) || !ExactRow(row, key, out string? version) ||
            !TryObserveCreated(row, out DateTimeOffset? created))
            return UnknownLogin(key);
        if (row.TryGetValue("AttemptsLeft", out object? attempts) && attempts is not int)
            return UnknownLogin(key);
        bool credentialObserved = row.TryGetValue("Credentials", out object? opaque) && opaque is null or string;
        return new(key, LoginLifecycleReadOutcome.Present,
            new(key, version!, GuidField(row, "User"), PendingField(row), GuidField(row, "RegistrationID"),
                credentialObserved, opaque as string, attempts as int?, ObservedCreatedAt: created),
            ObserveLegacySendMetadata(row, key, version!));
    }

    // Observe only the legacy rate-limit columns of the same already-qualified
    // point-read row and version. The old model starts a new one-hour window
    // before incrementing Sends; it sets SentAt on each issuance, and sets its
    // consumed flag only on a matched proof while zeroing attempts. Preserve
    // the recorded flag as metadata, not a successful proof or current budget.
    // Never inspect old Proof, Challenge or TestEmailCode, and never infer a
    // no-prior-send budget or prepare a legacy credential from this observation.
    private static LegacySendMetadataObservation ObserveLegacySendMetadata(
        Dictionary<string, object> row, DeliveredLoginKey key, string version)
    {
        if (!CanonicalFields(row, LegacySendFields))
            return new(LegacySendMetadataShape.Unresolved);
        if (!LegacySendFields.Any(row.ContainsKey))
            return default; // no supplied legacy send-field observation
        if (!row.TryGetValue("WindowStart", out object? rawWindow) || rawWindow is not DateTimeOffset window ||
            window == default || window.Offset != TimeSpan.Zero ||
            !row.TryGetValue("SentAt", out object? rawSent) || rawSent is not DateTimeOffset sent ||
            sent == default || sent.Offset != TimeSpan.Zero || sent < window || sent - window >= TimeSpan.FromHours(1) ||
            !row.TryGetValue("Sends", out object? rawSends) || rawSends is not int sends || sends is < 1 or > 5 ||
            !row.TryGetValue("EmailChallengeConsumed", out object? rawConsumed) || rawConsumed is not bool consumed ||
            !row.TryGetValue("AttemptsLeft", out object? rawAttempts) || rawAttempts is not int attempts || attempts is < 0 or > 5 ||
            (consumed && attempts != 0))
            return new(LegacySendMetadataShape.Unresolved);
        return new(LegacySendMetadataShape.ObservedHistoricalWindowShape,
            new(key, version, window, sent, sends, consumed, attempts));
    }

    private static DeliveredUserRead ObserveUser(Guid user, DeliveredLoginKey key, Dictionary<string, object>? row)
    {
        if (row is null)
            return new(user, LoginLifecycleReadOutcome.Missing, null, null, default);
        if (!CanonicalFields(row, UserFields) || !ExactRow(row, key, out _) ||
            !TryObserveCreated(row, out DateTimeOffset? created))
            return UnknownUser(user);
        return new(user, LoginLifecycleReadOutcome.Present, user,
            row.TryGetValue("Disabled", out object? disabled) && disabled is bool value ? value : null,
            GuidField(row, "RegistrationID"), created);
    }

    // Only the existing provider's positively supplied Created value is an
    // observation. Do not derive creation from Table Timestamp or a clock,
    // convert a malformed value into absence, or claim physical omission.
    private static bool TryObserveCreated(Dictionary<string, object> row, out DateTimeOffset? created)
    {
        created = null;
        if (!row.TryGetValue("Created", out object? raw) || raw is null)
            return true;
        if (raw is not DateTimeOffset value || value.Offset != TimeSpan.Zero || value == default)
            return false;
        created = value;
        return true;
    }

    // Ordinary delivery row only. The caller supplies its positively
    // observed missing result for exactly the already-selected key. Neither
    // this observation nor an insert acknowledgement is account authority.
    // The operation store checks this acknowledgement against its independent read.
    internal async Task<LoginLifecycleWriteOutcome> CreateLoginAsync(DeliveredLoginKey key,
        DeliveredLoginRead? absence, string opaque, int attemptsLeft, DateTimeOffset createdAt, CancellationToken token) =>
        (await CreateLoginObservedAsync(key, absence, opaque, attemptsLeft, createdAt, token)).Outcome;

    internal async Task<DeliveredLoginMutationObservation> CreateLoginObservedAsync(DeliveredLoginKey key,
        DeliveredLoginRead? absence, string opaque, int attemptsLeft, DateTimeOffset createdAt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ValidKey(key) || absence is null || absence.Requested != key ||
            absence.Outcome != LoginLifecycleReadOutcome.Missing || absence.Snapshot is not null ||
            absence.LegacySendObservation != default || string.IsNullOrWhiteSpace(opaque) ||
            attemptsLeft != 5 || createdAt == default || createdAt.Offset != TimeSpan.Zero || !Qualified())
            return new(LoginLifecycleWriteOutcome.Unknown);

        Dictionary<string, object> supplied = new(StringComparer.Ordinal)
        {
            ["PartitionKey"] = key.Partition,
            ["RowKey"] = key.Row,
            ["User"] = Guid.Empty,
            ["Created"] = createdAt,
            ["Credentials"] = opaque,
            ["AttemptsLeft"] = attemptsLeft,
        };
        try
        {
            Dictionary<string, object>[] response = [.. await logins.CreateAsync([supplied],
                replaceIfExist: false, cancellationToken: token)];
            token.ThrowIfCancellationRequested();
            if (!Qualified() || response.Length != 1 || response[0].Count != 6 ||
                !CanonicalFields(response[0], LoginFields) || !ExactKey(response[0], key) ||
                GuidField(response[0], "User") != LegacyGuidField.Present(Guid.Empty) ||
                !TryObserveCreated(response[0], out DateTimeOffset? acknowledgementCreated) ||
                acknowledgementCreated is not { } observedCreated || !observedCreated.EqualsExact(createdAt) ||
                !response[0].TryGetValue("Credentials", out object? returnedOpaque) || returnedOpaque as string != opaque ||
                !response[0].TryGetValue("AttemptsLeft", out object? returnedAttempts) ||
                returnedAttempts is not int count || count != attemptsLeft)
                return new(LoginLifecycleWriteOutcome.Unknown);

            // The generic create result returns mapped fields, not the
            // observed ETag. Confirm a separate exact-key positive point
            // read, never retry or adopt a row after a duplicate/uncertain
            // create. Marker absence here is mapped observation only.
            DeliveredLoginRead observed = await ReadLoginAsync(key, token);
            token.ThrowIfCancellationRequested();
            return Qualified() && observed.Outcome == LoginLifecycleReadOutcome.Present &&
                observed.Snapshot is { } snapshot && snapshot.User == LegacyGuidField.Present(Guid.Empty) &&
                snapshot.Pending == LegacyPendingField.Missing && snapshot.Registration == LegacyGuidField.Missing &&
                snapshot.CredentialsObserved && snapshot.Credentials == opaque && snapshot.AttemptsLeft == attemptsLeft &&
                snapshot.ObservedCreatedAt is { } retainedCreated && retainedCreated.EqualsExact(createdAt) &&
                snapshot.LegacyPreparation is null && observed.LegacySendObservation == default
                ? new(LoginLifecycleWriteOutcome.Confirmed, observed) : new(LoginLifecycleWriteOutcome.Unknown);
        }
        catch (RepositoryFailureException failure)
        {
            token.ThrowIfCancellationRequested();
            return Qualified() && failure is { Kind: RepositoryFailureKind.AlreadyExists, WriteOutcome: RepositoryWriteOutcome.NotCommitted }
                ? new(LoginLifecycleWriteOutcome.Rejected) : new(LoginLifecycleWriteOutcome.Unknown);
        }
        catch (HttpRequestException)
        {
            token.ThrowIfCancellationRequested();
            return new(LoginLifecycleWriteOutcome.Unknown);
        }
        catch (OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return new(LoginLifecycleWriteOutcome.Unknown);
        }
    }

    // Confirm only the existing scope's single precise conditional merge. It
    // may carry opaque, already supplied representation bytes; it never
    // derives or verifies proof, creates rows or writes registration markers.
    internal async Task<LoginLifecycleWriteOutcome> WriteCredentialAsync(DeliveredLoginKey key, string version,
        string opaque, int attemptsLeft, CancellationToken token) =>
        (await WriteCredentialObservedAsync(key, version, opaque, attemptsLeft, token)).Outcome;

    internal async Task<DeliveredLoginMutationObservation> WriteCredentialObservedAsync(DeliveredLoginKey key, string version,
        string opaque, int attemptsLeft, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ValidKey(key) || !HasVersion(version) || string.IsNullOrWhiteSpace(opaque) ||
            attemptsLeft is < 0 or > 5 || !Qualified())
            return new(LoginLifecycleWriteOutcome.Unknown);

        Dictionary<string, object> sparse = new(StringComparer.Ordinal)
        {
            ["PartitionKey"] = key.Partition,
            ["RowKey"] = key.Row,
            ["ETag"] = version,
            ["Credentials"] = opaque,
            ["AttemptsLeft"] = attemptsLeft,
        };
        try
        {
            Dictionary<string, object>[] response = [.. await logins.UpdateAsync([sparse],
                preconditionCheck: true, mergeIfExists: true, cancellationToken: token)];
            token.ThrowIfCancellationRequested();
            if (!Qualified() || response.Length != 1 ||
                !CanonicalFields(response[0], LoginFields) || !ExactKey(response[0], key) ||
                !response[0].TryGetValue("Credentials", out object? returnedOpaque) || returnedOpaque as string != opaque ||
                !response[0].TryGetValue("AttemptsLeft", out object? returnedAttempts) || returnedAttempts is not int count || count != attemptsLeft)
                return new(LoginLifecycleWriteOutcome.Unknown);
            // The signed generic dictionary projection does not include the
            // response ETag: the returned fields are not a provider readback.
            // One same-key point read establishes the current changed version
            // and precise fields, or refuses; never submit the merge again.
            DeliveredLoginRead observed = await ReadLoginAsync(key, token);
            token.ThrowIfCancellationRequested();
            return Qualified() && observed.Outcome == LoginLifecycleReadOutcome.Present &&
                observed.Snapshot is { } snapshot && snapshot.Version != version &&
                snapshot.CredentialsObserved && snapshot.Credentials == opaque && snapshot.AttemptsLeft == attemptsLeft
                ? new(LoginLifecycleWriteOutcome.Confirmed, observed) : new(LoginLifecycleWriteOutcome.Unknown);
        }
        catch (RepositoryFailureException failure)
        {
            token.ThrowIfCancellationRequested();
            return Qualified() && failure is { Kind: RepositoryFailureKind.StaleVersion, WriteOutcome: RepositoryWriteOutcome.NotCommitted }
                ? new(LoginLifecycleWriteOutcome.Rejected) : new(LoginLifecycleWriteOutcome.Unknown);
        }
        catch (HttpRequestException)
        {
            token.ThrowIfCancellationRequested();
            return new(LoginLifecycleWriteOutcome.Unknown);
        }
    }

    // Ordinary persistence only. The owning caller must already have a
    // positively qualified consumed observation; these structural checks
    // neither verify a proof nor grant permission. In particular zero
    // attempts and a nonempty opaque field do not establish consumption.
    // Existing-key authority, expiry and the confirmed winner remain with
    // the owning lifecycle. The facet is unregistered.
    internal async Task<LoginLifecycleWriteOutcome> CreateUserAsync(DeliveredLoginSnapshot? expected,
        Guid user, Guid? legacyRegistration, DateTimeOffset createdAt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OrdinaryUnlinkedShape(expected) || user == Guid.Empty || legacyRegistration is not null ||
            !ValidCreation(createdAt) || !Qualified())
            return LoginLifecycleWriteOutcome.Unknown;

        return await CreateUserRowAsync(user, null, createdAt, token);
    }

    // Legacy candidate creation is only for the already-qualified fresh
    // consumed reservation and an independently positive exact missing
    // User observation. Copy the existing marker; never invent one or
    // adopt a row after a conflict. No legacy proof/budget is interpreted.
    internal async Task<LoginLifecycleWriteOutcome> CreateLegacyUserAsync(DeliveredLoginSnapshot? expected,
        Guid user, Guid registration, DeliveredUserRead? absence, DateTimeOffset createdAt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!LegacyReservedShape(expected, user, registration) ||
            !KnownMissingUser(absence, user) || !ValidCreation(createdAt) || !Qualified())
            return LoginLifecycleWriteOutcome.Unknown;

        return await CreateUserRowAsync(user, registration, createdAt, token);
    }

    private async Task<LoginLifecycleWriteOutcome> CreateUserRowAsync(Guid user, Guid? registration,
        DateTimeOffset createdAt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        DeliveredLoginKey key = new(User.BuildPartitionKey(user), User.BuildRowKey(user));
        Dictionary<string, object> supplied = new(StringComparer.Ordinal)
        {
            ["PartitionKey"] = key.Partition,
            ["RowKey"] = key.Row,
            ["Disabled"] = false,
            ["Created"] = createdAt,
        };
        if (registration is Guid marker)
            supplied["RegistrationID"] = marker;
        var expectedMarker = registration is Guid recorded ? LegacyGuidField.Present(recorded) : LegacyGuidField.Missing;
        try
        {
            Dictionary<string, object>[] response = [.. await users.CreateAsync([supplied],
                replaceIfExist: false, cancellationToken: token)];
            token.ThrowIfCancellationRequested();
            if (!Qualified() || response.Length != 1 || response[0].Count != supplied.Count ||
                !CanonicalFields(response[0], UserFields) || !ExactKey(response[0], key) ||
                !response[0].TryGetValue("Disabled", out object? disabled) || disabled is not false ||
                GuidField(response[0], "RegistrationID") != expectedMarker ||
                !TryObserveCreated(response[0], out DateTimeOffset? acknowledgedCreated) ||
                acknowledgedCreated is not { } created || !created.EqualsExact(createdAt))
                return LoginLifecycleWriteOutcome.Unknown;

            DeliveredUserRead observed = await ReadUserAsync(user, token);
            token.ThrowIfCancellationRequested();
            return Qualified() && MatchesUser(observed, user, expectedMarker, createdAt)
                ? LoginLifecycleWriteOutcome.Confirmed : LoginLifecycleWriteOutcome.Unknown;
        }
        catch (RepositoryFailureException failure)
        {
            token.ThrowIfCancellationRequested();
            return Qualified() && failure is { Kind: RepositoryFailureKind.AlreadyExists, WriteOutcome: RepositoryWriteOutcome.NotCommitted }
                ? LoginLifecycleWriteOutcome.Rejected : LoginLifecycleWriteOutcome.Unknown;
        }
        catch (HttpRequestException)
        {
            token.ThrowIfCancellationRequested();
            return LoginLifecycleWriteOutcome.Unknown;
        }
        catch (OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return LoginLifecycleWriteOutcome.Unknown;
        }
    }

    // Ordinary link only, from the original confirmed consumed snapshot and
    // separate exact User observation. The owning caller retains the
    // confirmed create outcome and the creation observation for the same
    // candidate; none is an assertion or an authorization decision.
    // The original version is the only conditional precondition.
    internal async Task<LoginLifecycleWriteOutcome> LinkUserAsync(DeliveredLoginSnapshot? expected,
        Guid user, Guid? legacyRegistration, LoginLifecycleWriteOutcome creationOutcome,
        DeliveredUserRead? createdUser, DateTimeOffset userCreatedAt, CancellationToken token) =>
        (await LinkUserObservedAsync(expected, user, legacyRegistration, creationOutcome, createdUser, userCreatedAt, token)).Outcome;

    internal async Task<DeliveredLoginMutationObservation> LinkUserObservedAsync(DeliveredLoginSnapshot? expected,
        Guid user, Guid? legacyRegistration, LoginLifecycleWriteOutcome creationOutcome,
        DeliveredUserRead? createdUser, DateTimeOffset userCreatedAt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OrdinaryUnlinkedShape(expected) || user == Guid.Empty || legacyRegistration is not null ||
            creationOutcome != LoginLifecycleWriteOutcome.Confirmed ||
            !MatchesOrdinaryUser(createdUser, user, userCreatedAt) || !Qualified())
            return new(LoginLifecycleWriteOutcome.Unknown);

        return await WriteUserReferenceAsync(expected!, user, token);
    }

    // A legacy reservation consumes only the owning caller's separately
    // prequalified fresh consumed snapshot, not the old preparation or its
    // earlier ETag. The original nonempty pending marker is retained; this
    // is a User-only reservation, not a completed link or authority.
    // No legacy fields, old proof or send budget are interpreted here.
    internal async Task<LoginLifecycleWriteOutcome> ReserveLegacyAsync(DeliveredLoginSnapshot? expected,
        Guid user, Guid registration, CancellationToken token) =>
        (await ReserveLegacyObservedAsync(expected, user, registration, token)).Outcome;

    internal async Task<DeliveredLoginMutationObservation> ReserveLegacyObservedAsync(DeliveredLoginSnapshot? expected,
        Guid user, Guid registration, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (expected is null || !ValidKey(expected.Key) || !HasVersion(expected.Version) ||
            user == Guid.Empty || registration == Guid.Empty ||
            expected.User != LegacyGuidField.Present(Guid.Empty) || expected.Pending != LegacyPendingField.True ||
            expected.Registration != LegacyGuidField.Present(registration) || !expected.CredentialsObserved ||
            string.IsNullOrWhiteSpace(expected.Credentials) || expected.AttemptsLeft != 0 ||
            expected.LegacyPreparation is not null ||
            (expected.ObservedCreatedAt is not null && !ValidCreation(expected.ObservedCreatedAt.Value)) || !Qualified())
            return new(LoginLifecycleWriteOutcome.Unknown);

        return await WriteUserReferenceAsync(expected, user, token);
    }

    // Complete only an already-qualified fresh consumed legacy
    // reservation, with the independently observed exact reserved User and
    // original matching marker. A same-attempt create requires its confirmed
    // association and exact creation; an already present matching reserved
    // User is a distinct supplied observation. Neither is authority.
    internal async Task<LoginLifecycleWriteOutcome> LinkLegacyUserAsync(DeliveredLoginSnapshot? expected,
        Guid user, Guid registration, LoginLifecycleWriteOutcome? creationOutcome,
        DeliveredUserRead? candidate, DateTimeOffset? createdAt, CancellationToken token) =>
        (await LinkLegacyUserObservedAsync(expected, user, registration, creationOutcome, candidate, createdAt, token)).Outcome;

    internal async Task<DeliveredLoginMutationObservation> LinkLegacyUserObservedAsync(DeliveredLoginSnapshot? expected,
        Guid user, Guid registration, LoginLifecycleWriteOutcome? creationOutcome,
        DeliveredUserRead? candidate, DateTimeOffset? createdAt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!LegacyReservedShape(expected, user, registration) || !Qualified() ||
            (creationOutcome.HasValue != createdAt.HasValue) ||
            (creationOutcome.HasValue && creationOutcome != LoginLifecycleWriteOutcome.Confirmed) ||
            !MatchesUser(candidate, user, LegacyGuidField.Present(registration), createdAt))
            return new(LoginLifecycleWriteOutcome.Unknown);

        var original = expected!;
        Dictionary<string, object> sparse = new(StringComparer.Ordinal)
        {
            ["PartitionKey"] = original.Key.Partition,
            ["RowKey"] = original.Key.Row,
            ["ETag"] = original.Version,
            ["RegistrationPending"] = false,
        };
        try
        {
            Dictionary<string, object>[] response = [.. await logins.UpdateAsync([sparse],
                preconditionCheck: true, mergeIfExists: true, cancellationToken: token)];
            token.ThrowIfCancellationRequested();
            if (!Qualified() || response.Length != 1 || response[0].Count != 3 ||
                !CanonicalFields(response[0], LoginFields) || !ExactKey(response[0], original.Key) ||
                PendingField(response[0]) != LegacyPendingField.False)
                return new(LoginLifecycleWriteOutcome.Unknown);

            DeliveredLoginRead observed = await ReadLoginAsync(original.Key, token);
            token.ThrowIfCancellationRequested();
            return Qualified() && observed.Outcome == LoginLifecycleReadOutcome.Present &&
                observed.Snapshot is { } snapshot && snapshot.Version != original.Version &&
                snapshot.User == original.User && snapshot.Pending == LegacyPendingField.False &&
                snapshot.Registration == original.Registration && snapshot.CredentialsObserved &&
                snapshot.Credentials == original.Credentials && snapshot.AttemptsLeft == original.AttemptsLeft &&
                snapshot.LegacyPreparation is null &&
                (original.ObservedCreatedAt is null || snapshot.ObservedCreatedAt is { } retained &&
                    retained.EqualsExact(original.ObservedCreatedAt.Value))
                ? new(LoginLifecycleWriteOutcome.Confirmed, observed) : new(LoginLifecycleWriteOutcome.Unknown);
        }
        catch (RepositoryFailureException failure)
        {
            token.ThrowIfCancellationRequested();
            return Qualified() && failure is { Kind: RepositoryFailureKind.StaleVersion, WriteOutcome: RepositoryWriteOutcome.NotCommitted }
                ? new(LoginLifecycleWriteOutcome.Rejected) : new(LoginLifecycleWriteOutcome.Unknown);
        }
        catch (HttpRequestException)
        {
            token.ThrowIfCancellationRequested();
            return new(LoginLifecycleWriteOutcome.Unknown);
        }
        catch (OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return new(LoginLifecycleWriteOutcome.Unknown);
        }
    }

    // Both distinct, explicitly guarded persistence transitions use the
    // identical original-version singleton merge. Neither this helper
    // nor its readback confers account or login authority.
    private async Task<DeliveredLoginMutationObservation> WriteUserReferenceAsync(DeliveredLoginSnapshot original,
        Guid user, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Dictionary<string, object> sparse = new(StringComparer.Ordinal)
        {
            ["PartitionKey"] = original.Key.Partition,
            ["RowKey"] = original.Key.Row,
            ["ETag"] = original.Version,
            ["User"] = user,
        };
        try
        {
            Dictionary<string, object>[] response = [.. await logins.UpdateAsync([sparse],
                preconditionCheck: true, mergeIfExists: true, cancellationToken: token)];
            token.ThrowIfCancellationRequested();
            if (!Qualified() || response.Length != 1 || response[0].Count != 3 ||
                !CanonicalFields(response[0], LoginFields) || !ExactKey(response[0], original.Key) ||
                GuidField(response[0], "User") != LegacyGuidField.Present(user))
                return new(LoginLifecycleWriteOutcome.Unknown);

            // The response does not establish the current observed ETag.
            // Never fetch a later version to force this earlier write.
            DeliveredLoginRead observed = await ReadLoginAsync(original.Key, token);
            token.ThrowIfCancellationRequested();
            return Qualified() && observed.Outcome == LoginLifecycleReadOutcome.Present &&
                observed.Snapshot is { } snapshot && snapshot.Version != original.Version &&
                snapshot.User == LegacyGuidField.Present(user) &&
                snapshot.Pending == original.Pending && snapshot.Registration == original.Registration &&
                snapshot.CredentialsObserved && snapshot.Credentials == original.Credentials &&
                snapshot.AttemptsLeft == original.AttemptsLeft && snapshot.LegacyPreparation is null &&
                (original.ObservedCreatedAt is null || snapshot.ObservedCreatedAt is { } retained &&
                    retained.EqualsExact(original.ObservedCreatedAt.Value))
                ? new(LoginLifecycleWriteOutcome.Confirmed, observed) : new(LoginLifecycleWriteOutcome.Unknown);
        }
        catch (RepositoryFailureException failure)
        {
            token.ThrowIfCancellationRequested();
            return Qualified() && failure is { Kind: RepositoryFailureKind.StaleVersion, WriteOutcome: RepositoryWriteOutcome.NotCommitted }
                ? new(LoginLifecycleWriteOutcome.Rejected) : new(LoginLifecycleWriteOutcome.Unknown);
        }
        catch (HttpRequestException)
        {
            token.ThrowIfCancellationRequested();
            return new(LoginLifecycleWriteOutcome.Unknown);
        }
        catch (OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return new(LoginLifecycleWriteOutcome.Unknown);
        }
    }

    // This is a shape constraint on an externally prequalified ordinary
    // observation, not evidence of a verified or consumed credential.
    private static bool OrdinaryUnlinkedShape(DeliveredLoginSnapshot? expected) =>
        expected is not null && ValidKey(expected.Key) && HasVersion(expected.Version) &&
        expected.User == LegacyGuidField.Present(Guid.Empty) &&
        expected.Pending is LegacyPendingField.Missing or LegacyPendingField.False &&
        expected.Registration == LegacyGuidField.Missing && expected.CredentialsObserved &&
        !string.IsNullOrWhiteSpace(expected.Credentials) && expected.AttemptsLeft == 0 &&
        expected.LegacyPreparation is null &&
        (expected.ObservedCreatedAt is null || ValidCreation(expected.ObservedCreatedAt.Value));

    private static bool ValidCreation(DateTimeOffset created) =>
        created != default && created.Offset == TimeSpan.Zero;

    private static bool MatchesOrdinaryUser(DeliveredUserRead? observed, Guid user, DateTimeOffset created) =>
        MatchesUser(observed, user, LegacyGuidField.Missing, created);

    private static bool LegacyReservedShape(DeliveredLoginSnapshot? expected, Guid user, Guid registration) =>
        expected is not null && ValidKey(expected.Key) && HasVersion(expected.Version) &&
        user != Guid.Empty && registration != Guid.Empty &&
        expected.User == LegacyGuidField.Present(user) && expected.Pending == LegacyPendingField.True &&
        expected.Registration == LegacyGuidField.Present(registration) && expected.CredentialsObserved &&
        !string.IsNullOrWhiteSpace(expected.Credentials) && expected.AttemptsLeft == 0 &&
        expected.LegacyPreparation is null &&
        (expected.ObservedCreatedAt is null || ValidCreation(expected.ObservedCreatedAt.Value));

    private static bool KnownMissingUser(DeliveredUserRead? observed, Guid user) =>
        observed is not null && observed.Requested == user && observed.Outcome == LoginLifecycleReadOutcome.Missing &&
        observed.UserId is null && observed.Disabled is null &&
        observed.Registration.State == LegacyGuidFieldState.Unobserved && observed.ObservedCreatedAt is null;

    private static bool MatchesUser(DeliveredUserRead? observed, Guid user, LegacyGuidField marker, DateTimeOffset? created) =>
        observed is not null && observed.Requested == user &&
        observed.Outcome == LoginLifecycleReadOutcome.Present && observed.UserId == user &&
        observed.Disabled == false && observed.Registration == marker &&
        (observed.ObservedCreatedAt is null || ValidCreation(observed.ObservedCreatedAt.Value)) &&
        (created is null || ValidCreation(created.Value) &&
            observed.ObservedCreatedAt is { } retained && retained.EqualsExact(created.Value));

    private static LegacyGuidField GuidField(Dictionary<string, object> row, string field) =>
        !row.TryGetValue(field, out object? raw) ? LegacyGuidField.Missing :
        raw is Guid value ? LegacyGuidField.Present(value) : LegacyGuidField.Invalid;

    private static LegacyPendingField PendingField(Dictionary<string, object> row) =>
        !row.TryGetValue("RegistrationPending", out object? raw) ? LegacyPendingField.Missing :
        raw is bool value ? (value ? LegacyPendingField.True : LegacyPendingField.False) : LegacyPendingField.Invalid;

    private static bool CanonicalFields(Dictionary<string, object> row, string[] fields) =>
        row.Keys.All(key => !string.Equals(key, "ETag", StringComparison.OrdinalIgnoreCase) && !fields.Any(field =>
            string.Equals(key, field, StringComparison.OrdinalIgnoreCase) && key != field));

    private static bool ExactRow(Dictionary<string, object> row, DeliveredLoginKey key, out string? version)
    {
        version = row.TryGetValue(Niobium.Database.StorageTable.Constants.AzureTableETagKey, out object? tag) ? tag as string : null;
        return ExactKey(row, key) && HasVersion(version);
    }

    private static bool ExactKey(Dictionary<string, object> row, DeliveredLoginKey key) =>
        row.TryGetValue("PartitionKey", out object? partition) && partition as string == key.Partition &&
        row.TryGetValue("RowKey", out object? rowKey) && rowKey as string == key.Row;

    // A positive point read or conditional request must identify exactly
    // one canonical quoted entity tag, not a list or wildcard. Current
    // Table versions use ordinary ASCII opaque tags; do not normalize
    // a supplied conditional version or let the SDK interpret ambiguity.
    internal static bool HasVersion(string? version)
    {
        if (version is null || !EntityTagHeaderValue.TryParse(version, out var parsed) ||
            parsed.ToString() != version || parsed.Tag.Length <= 2 || parsed.Tag == "\"*\"")
            return false;
        foreach (char c in parsed.Tag.AsSpan(1, parsed.Tag.Length - 2))
            if (c != '!' && (c < '#' || c > '~'))
                return false;
        return true;
    }

    private static bool ValidKey(DeliveredLoginKey key) =>
        !string.IsNullOrWhiteSpace(key.Partition) && key.Partition == key.Partition.Trim() &&
        !string.IsNullOrWhiteSpace(key.Row) && key.Row == key.Row.Trim();

    private static DeliveredLoginRead UnknownLogin(DeliveredLoginKey key) =>
        new(key, LoginLifecycleReadOutcome.Unknown, null);

    private static DeliveredUserRead UnknownUser(Guid user) =>
        new(user, LoginLifecycleReadOutcome.Unknown, null, null, default);
}

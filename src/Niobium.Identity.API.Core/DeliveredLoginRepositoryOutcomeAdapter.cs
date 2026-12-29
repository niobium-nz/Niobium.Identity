using System.Net.Http.Headers;
using Microsoft.Extensions.Logging.Abstractions;
using Niobium.Database.StorageTable;

namespace Niobium.Identity.API;

/// <summary>
/// Held, unregistered observation facet for the existing Login and User tables.
/// This is not the full lifecycle store: create, reserve, link and legacy-budget
/// preparation remain separately qualified owning dependencies.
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

    internal async Task<DeliveredLoginRead> ReadLoginAsync(DeliveredLoginKey key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ValidKey(key) || !Qualified())
            return UnknownLogin(key);

        Dictionary<string, object>? row;
        try
        {
            row = await logins.RetrieveAsync(key.Partition, key.Row, cancellationToken: token);
        }
        catch (RepositoryFailureException)
        {
            token.ThrowIfCancellationRequested();
            return UnknownLogin(key);
        }
        catch (HttpRequestException)
        {
            // Legacy failure is not a semantic observation.
            token.ThrowIfCancellationRequested();
            return UnknownLogin(key);
        }
        token.ThrowIfCancellationRequested();
        if (!Qualified())
            return UnknownLogin(key);
        return ObserveLogin(key, row);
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

    // Confirm only the existing scope's single precise conditional merge. It
    // may carry opaque, already supplied representation bytes; it never
    // derives or verifies proof, creates rows or writes registration markers.
    internal async Task<LoginLifecycleWriteOutcome> WriteCredentialAsync(DeliveredLoginKey key, string version,
        string opaque, int attemptsLeft, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ValidKey(key) || !HasVersion(version) || string.IsNullOrWhiteSpace(opaque) ||
            attemptsLeft is < 0 or > 5 || !Qualified())
            return LoginLifecycleWriteOutcome.Unknown;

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
                return LoginLifecycleWriteOutcome.Unknown;
            // The signed generic dictionary projection does not include the
            // response ETag: the returned fields are not a provider readback.
            // One same-key point read establishes the current changed version
            // and precise fields, or refuses; never submit the merge again.
            DeliveredLoginRead observed = await ReadLoginAsync(key, token);
            token.ThrowIfCancellationRequested();
            return Qualified() && observed.Outcome == LoginLifecycleReadOutcome.Present &&
                observed.Snapshot is { } snapshot && snapshot.Version != version &&
                snapshot.CredentialsObserved && snapshot.Credentials == opaque && snapshot.AttemptsLeft == attemptsLeft
                ? LoginLifecycleWriteOutcome.Confirmed : LoginLifecycleWriteOutcome.Unknown;
        }
        catch (RepositoryFailureException failure)
        {
            token.ThrowIfCancellationRequested();
            return Qualified() && failure is { Kind: RepositoryFailureKind.StaleVersion, WriteOutcome: RepositoryWriteOutcome.NotCommitted }
                ? LoginLifecycleWriteOutcome.Rejected : LoginLifecycleWriteOutcome.Unknown;
        }
        catch (HttpRequestException)
        {
            token.ThrowIfCancellationRequested();
            return LoginLifecycleWriteOutcome.Unknown;
        }
    }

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
    private static bool HasVersion(string? version)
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

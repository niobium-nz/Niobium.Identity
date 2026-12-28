using System.Net;
using System.Threading.RateLimiting;
using Azure;
using Microsoft.Extensions.Options;

namespace Niobium.Identity.API;

public enum EmailChallengeStatus { Unavailable, Disabled, Invalid, Limited, Accepted }

public readonly record struct EmailChallengeResult(EmailChallengeStatus Status, Guid Challenge = default);

public interface IEmailCodeSender
{
    Task SendAsync(Guid application, string mailbox, Guid challenge, string code, CancellationToken cancellationToken);
}

// Storage ownership and legacy synthetic-key compatibility are independent of delivery.
internal sealed record EmailChallengeStoragePolicy(bool Inspect);

public interface IEmailRegistration
{
    Task<EmailChallengeResult> RequestAsync(Guid application, string? email, CancellationToken cancellationToken);
    Task<Guid?> VerifyAsync(Guid application, string email, Guid challenge, string code, CancellationToken cancellationToken);
}

internal sealed class EmailRegistrationPolicy(IOptions<IdentityAPIOptions> configuration) : IDisposable
{
    private readonly FixedWindowRateLimiter? limiter = configuration.Value.SelfRegistrationLimitPerMinute is > 0 and <= 1000
        ? new(new FixedWindowRateLimiterOptions
        {
            PermitLimit = configuration.Value.SelfRegistrationLimitPerMinute,
            QueueLimit = 0,
            Window = TimeSpan.FromMinutes(1),
            AutoReplenishment = true,
        }) : null;

    public byte[]? KeyFor(Guid app)
    {
        // Email challenges are independent of Profile workloads. The app scopes
        // the Login key and the verification code even for the first sign-up.
        byte[] key = new byte[32];
        return limiter != null && app != Guid.Empty
            && configuration.Value.EmailCodeKey is { Length: 44 } value
            && Convert.TryFromBase64String(value, key, out int size) && size == key.Length
            && key.Distinct().Count() > 1 ? key : null;
    }

    public RateLimitLease? Acquire() => limiter?.AttemptAcquire();
    public void Dispose() => limiter?.Dispose();
}

/// <summary>Consume a verification attempt with an exact ETag before creating or returning a user.</summary>
internal sealed class EmailRegistration(
    Lazy<IRepository<Login>> logins,
    Lazy<IRepository<User>> users,
    IEmailCodeSender sender,
    EmailChallengeStoragePolicy storage,
    EmailRegistrationPolicy policy,
    TimeProvider clock) : IEmailRegistration
{
    public async Task<EmailChallengeResult> RequestAsync(Guid application, string? email, CancellationToken cancellationToken)
    {
        byte[]? key = policy.KeyFor(application);
        if (key == null)
            return new(EmailChallengeStatus.Disabled);
        string? mailbox = Login.NormalizeEmail(email);
        if (mailbox == null)
            return new(EmailChallengeStatus.Invalid);
        using RateLimitLease? lease = policy.Acquire();
        if (lease?.IsAcquired != true)
            return new(EmailChallengeStatus.Limited);

        string row = Login.BuildEmailRowKey(mailbox, storage.Inspect);
        string partition = Login.BuildPartitionKey(AuthenticationKind.Email, application.ToKey());
        try
        {
            Login? stored = await FindLoginAsync(partition, email, row, cancellationToken);
            Login pending = stored ?? new()
            {
                PartitionKey = partition, RowKey = row, RegistrationID = Guid.NewGuid(), RegistrationPending = true,
            };
            string? code = pending.Issue(key, clock.GetUtcNow(), storage.Inspect);
            if (code == null)
                return new(EmailChallengeStatus.Limited);
            if (stored == null)
            {
                try
                {
                    await logins.Value.CreateAsync(pending, replaceIfExist: false, cancellationToken: cancellationToken);
                }
                catch (RepositoryFailureException failure) when (failure is
                    { Kind: RepositoryFailureKind.AlreadyExists, WriteOutcome: RepositoryWriteOutcome.NotCommitted })
                {
                    return new(EmailChallengeStatus.Limited);
                }
            }
            else if (HasVersion(pending.ETag))
            {
                try
                {
                    await logins.Value.UpdateAsync(pending, preconditionCheck: true, mergeIfExists: true, cancellationToken: cancellationToken);
                }
                catch (RepositoryFailureException failure) when (failure is
                    { Kind: RepositoryFailureKind.StaleVersion, WriteOutcome: RepositoryWriteOutcome.NotCommitted })
                {
                    return new(EmailChallengeStatus.Limited);
                }
            }
            else
                return new(EmailChallengeStatus.Unavailable);
            await sender.SendAsync(application, mailbox, pending.Challenge, code, cancellationToken);
            return new(EmailChallengeStatus.Accepted, pending.Challenge);
        }
        catch (Exception error) when (Conflict(error))
        {
            return new(EmailChallengeStatus.Limited);
        }
        catch (Exception error) when (DependencyFailure(error, cancellationToken))
        {
            return new(EmailChallengeStatus.Unavailable);
        }
    }

    public async Task<Guid?> VerifyAsync(Guid application, string email, Guid challenge, string code, CancellationToken cancellationToken)
    {
        byte[]? key = policy.KeyFor(application);
        string? mailbox = Login.NormalizeEmail(email);
        if (key == null || mailbox == null || challenge == Guid.Empty || code is not { Length: 8 } || !code.All(Char.IsAsciiDigit))
            return null;

        string row = Login.BuildEmailRowKey(mailbox, storage.Inspect);
        try
        {
            string partition = Login.BuildPartitionKey(AuthenticationKind.Email, application.ToKey());
            Login? stored = await FindLoginAsync(partition, email, row, cancellationToken);
            if (stored == null || !HasVersion(stored.ETag) || !stored.IsActive(challenge, clock.GetUtcNow()))
                return null;
            bool valid = stored.TryConsume(key, code);
            try
            {
                await logins.Value.UpdateAsync(stored, preconditionCheck: true, mergeIfExists: true, cancellationToken: cancellationToken);
            }
            catch (RepositoryFailureException failure) when (failure is
                { Kind: RepositoryFailureKind.StaleVersion, WriteOutcome: RepositoryWriteOutcome.NotCommitted })
            {
                return null;
            }
            if (!valid || stored.SentAt <= clock.GetUtcNow().AddMinutes(-10))
                return null;
            return await ResolveUserAsync(stored, cancellationToken);
        }
        catch (Exception error) when (Conflict(error) || DependencyFailure(error, cancellationToken))
        {
            return null;
        }
    }

    private async Task<Login?> FindLoginAsync(string partition, string? submitted, string normalizedRow, CancellationToken token)
    {
        // Both operations must select the same row. An exact match wins even if
        // disabled or expired. Never try a second account after a failed proof.
        string? original = Login.OriginalEmailRowKey(submitted, normalizedRow);
        if (original != null)
        {
            Login? existing = await logins.Value.RetrieveAsync(partition, original, cancellationToken: token);
            if (existing != null)
                return existing;
        }
        return await logins.Value.RetrieveAsync(partition, normalizedRow, cancellationToken: token);
    }

    private async Task<Guid?> ResolveUserAsync(Login verified, CancellationToken cancellationToken)
    {
        Login? login = await logins.Value.RetrieveAsync(verified.PartitionKey, verified.RowKey, cancellationToken: cancellationToken);
        if (login == null || login.User == Guid.Empty || login.User != verified.User
            || login.RegistrationID != verified.RegistrationID || login.Challenge != verified.Challenge
            || !login.EmailChallengeConsumed || login.AttemptsLeft != 0)
            return null;
        string prefix = User.BuildPartitionKey(login.User);
        if (login.RegistrationPending)
        {
            if (!HasVersion(login.ETag) || login.RegistrationID is not Guid registration || registration == Guid.Empty)
                return null;
            try
            {
                await users.Value.CreateAsync(new User { Prefix = prefix, ID = login.User, RegistrationID = registration },
                    replaceIfExist: false, cancellationToken: cancellationToken);
            }
            catch (Exception error) when (Conflict(error) || error is RepositoryFailureException
                { Kind: RepositoryFailureKind.AlreadyExists, WriteOutcome: RepositoryWriteOutcome.NotCommitted })
            {
                // A prior attempt can commit User before the Login update. Never claim a different user.
            }
        }
        User? user = await users.Value.RetrieveAsync(prefix, User.BuildRowKey(login.User), cancellationToken: cancellationToken);
        if (user == null || user.Disabled || user.ID != login.User
            || (login.RegistrationPending && user.RegistrationID != login.RegistrationID))
            return null;
        if (login.RegistrationPending)
        {
            login.RegistrationPending = false;
            try
            {
                await logins.Value.UpdateAsync(login, preconditionCheck: true, mergeIfExists: true, cancellationToken: cancellationToken);
            }
            catch (RepositoryFailureException failure) when (failure is
                { Kind: RepositoryFailureKind.StaleVersion, WriteOutcome: RepositoryWriteOutcome.NotCommitted })
            {
                return null;
            }
        }
        return user.ID;
    }

    private static bool HasVersion(string? value) => !String.IsNullOrWhiteSpace(value) && value != "*";
    private static bool Conflict(Exception error) => error is RequestFailedException { Status: 409 or 412 }
        or HttpRequestException { StatusCode: HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed };

    private static bool DependencyFailure(Exception error, CancellationToken token) =>
        error is RequestFailedException or HttpRequestException or IOException or TimeoutException
        || (error is OperationCanceledException && !token.IsCancellationRequested);
}

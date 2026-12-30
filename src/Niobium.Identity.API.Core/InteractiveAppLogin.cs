using System.Security.Claims;
using System.Text.Json;
using Niobium.Platform.Identity;

namespace Niobium.Identity.API;

internal readonly record struct InteractiveAppLoginResult(AppLoginCandidateOutcome Outcome, string? Assertion = null)
{
    public override string ToString() => nameof(InteractiveAppLoginResult);
}

/// <summary>Owns final account, audit and assertion checks for one app-scoped login.</summary>
internal sealed class InteractiveAppLogin(PasswordLoginRequestHandler passwords,
    Lazy<IDomainRepository<AuthenticationDomain, User>> users, PrincipalParser parser)
{
    internal async Task<InteractiveAppLoginResult> AuthenticateAsync(Guid application, JsonElement body,
        TOTPLoginLifecycle email, string? clientIP, CancellationToken cancellationToken)
    {
        // The request context and selected domain never escape this operation.
        // There is no entry point accepting an externally supplied candidate.
        RequestChecks checks = new(this, passwords, application, clientIP);
        var candidate = await new AppLoginCoordinator(email, checks)
            .EvaluateInteractiveAsync(application, body, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (candidate.Outcome != AppLoginCandidateOutcome.InteractiveCandidate)
            return new(candidate.Outcome);
        if (candidate.Application != application || candidate.User is not Guid user || user == Guid.Empty ||
            checks.AuditedDomain is not { } domain || domain.PartitionKey != User.BuildPartitionKey(user) ||
            domain.RowKey != User.BuildRowKey(user))
            return new(AppLoginCandidateOutcome.Unavailable);

        string assertion = await domain.IssueTokenAsync(application, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (await AssertionUserAsync(application, assertion, cancellationToken) != user)
            return new(AppLoginCandidateOutcome.Unavailable);
        cancellationToken.ThrowIfCancellationRequested();
        if (candidate.EmailCandidate is { } verified && !email.IsCurrentCandidate(verified))
            return new(AppLoginCandidateOutcome.Rejected);
        return new(AppLoginCandidateOutcome.AssertionIssued, assertion);
    }

    internal async Task<AppLoginCheckOutcome> ValidateBearerAsync(Guid application, string assertion, CancellationToken cancellationToken)
    {
        if (await AssertionUserAsync(application, assertion, cancellationToken) is not Guid user)
            return AppLoginCheckOutcome.Rejected;
        var (outcome, _) = await ActiveDomainAsync(user, cancellationToken);
        return outcome;
    }

    private async Task<Guid?> AssertionUserAsync(Guid application, string assertion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (application == Guid.Empty || string.IsNullOrWhiteSpace(assertion))
            return null;
        try
        {
            ClaimsPrincipal principal = await parser.ParseIdentityAssertionAsync(assertion, application.ToString("D"), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return principal.TryGetClaim<Guid>(ClaimTypes.Sid, out Guid subject) && subject != Guid.Empty ? subject : null;
        }
        catch (ApplicationException failure) when (failure.ErrorCode == InternalError.AuthenticationRequired)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private async Task<(AppLoginCheckOutcome Outcome, AuthenticationDomain? Domain)> ActiveDomainAsync(
        Guid user, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (user == Guid.Empty) return (AppLoginCheckOutcome.Rejected, null);
        string partition = User.BuildPartitionKey(user), row = User.BuildRowKey(user);
        AuthenticationDomain domain = await users.Value.GetAsync(partition, row, forceLoad: true, cancellationToken: cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (domain.PartitionKey != partition || domain.RowKey != row)
            return (AppLoginCheckOutcome.Unknown, null);
        User? account = await domain.TryGetEntityAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (account is null || account.Disabled) return (AppLoginCheckOutcome.Rejected, null);
        if (account.ID != user || account.Prefix != partition || !account.HasDisabledValue)
            return (AppLoginCheckOutcome.Unknown, null);
        return (AppLoginCheckOutcome.Confirmed, domain);
    }

    private sealed class RequestChecks(InteractiveAppLogin owner, PasswordLoginRequestHandler passwords,
        Guid selectedApp, string? clientIP) : IExistingAppLoginChecks
    {
        private AuthenticationDomain? active;
        internal AuthenticationDomain? AuditedDomain { get; private set; }

        public Task<AppLoginScopeObservation> ObserveAppAsync(Guid application, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new AppLoginScopeObservation(application, application != Guid.Empty && application == selectedApp
                ? AppLoginCheckOutcome.Confirmed : AppLoginCheckOutcome.Rejected));
        }

        public async Task<AppLoginPrimaryObservation> CheckUsernameAsync(Guid application, string identity, string credential,
            CancellationToken cancellationToken)
        {
            Login? login = await passwords.MatchAsync(application, identity, credential, cancellationToken);
            if (login is null || login.User == Guid.Empty || login.RegistrationPending)
                return new(application, AppLoginCheckOutcome.Rejected, null);
            if (login.PartitionKey != Login.BuildPartitionKey(AuthenticationKind.Username, application.ToKey()) ||
                login.RowKey != Login.BuildRowKey(identity))
                return new(application, AppLoginCheckOutcome.Unknown, null);
            return new(application, AppLoginCheckOutcome.Confirmed, login.User);
        }

        public async Task<AppLoginSubjectObservation> ObserveActiveUserAsync(Guid application, Guid user,
            CancellationToken cancellationToken)
        {
            var (outcome, domain) = await owner.ActiveDomainAsync(user, cancellationToken);
            active = domain;
            return new(application, user, outcome);
        }

        // The service currently has no registered authenticator enrollment or
        // verifier. Never accept an extra proof or prompt for an unsupported one.
        public Task<AppLoginPolicyObservation> ObserveCurrentPolicyAsync(Guid application, Guid user,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new AppLoginPolicyObservation(application, user, AppLoginPolicyOutcome.PrimaryPermitted,
                AppLoginEnrollmentEvidence.UnsupportedOrNotEnrolled));
        }

        public Task<AppLoginSubjectObservation> CheckEnrolledAuthenticatorAsync(Guid application, Guid user,
            string credential, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new AppLoginSubjectObservation(application, user, AppLoginCheckOutcome.Rejected));
        }

        public async Task<AppLoginAuditObservation> CompleteExistingAuditAsync(Guid application, Guid user,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (application != selectedApp || active is not { } domain || domain.PartitionKey != User.BuildPartitionKey(user) ||
                domain.RowKey != User.BuildRowKey(user))
                return new(application, user, AppLoginAuditOutcome.Refused);
            active = null;
            if (clientIP is not null)
            {
                // A null ETag would make GenericDomain.SaveAsync insert instead of update.
                User? account = await domain.TryGetEntityAsync(cancellationToken);
                if (account is null || !DeliveredLoginRepositoryOutcomeAdapter.HasVersion(account.ETag) ||
                    !await domain.AuditAsync(clientIP, cancellationToken))
                    return new(application, user, AppLoginAuditOutcome.Refused);
            }
            cancellationToken.ThrowIfCancellationRequested();
            AuditedDomain = domain;
            return new(application, user, clientIP is null ? AppLoginAuditOutcome.NoWriteRequiredByExistingContext
                : AppLoginAuditOutcome.RequiredWriteConfirmed);
        }
    }
}

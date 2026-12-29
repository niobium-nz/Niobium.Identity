using System.Text.Json;

namespace Niobium.Identity.API;

internal enum AppLoginCheckOutcome { Unknown = 0, Confirmed, Rejected }
internal enum AppLoginPolicyOutcome { Unknown = 0, PrimaryPermitted, AuthenticatorRequired, Denied }
internal enum AppLoginEnrollmentEvidence { Unknown = 0, SupportedEnrolled, UnsupportedOrNotEnrolled, Unavailable }
internal enum AppLoginAuditOutcome { Unknown = 0, RequiredWriteConfirmed, NoWriteRequiredByExistingContext, Refused }
internal enum AppLoginCandidateOutcome
{
    Unknown = 0, Malformed, Rejected, Throttled, Unavailable, EmailDeliveryAccepted, AuthenticatorRequested, InteractiveCandidate,
}

internal readonly record struct AppLoginScopeObservation(Guid Application, AppLoginCheckOutcome Outcome)
{
    public override string ToString() => nameof(AppLoginScopeObservation);
}
internal readonly record struct AppLoginPrimaryObservation(Guid Application, AppLoginCheckOutcome Outcome, Guid? User)
{
    public override string ToString() => nameof(AppLoginPrimaryObservation);
}
internal readonly record struct AppLoginSubjectObservation(Guid Application, Guid User, AppLoginCheckOutcome Outcome)
{
    public override string ToString() => nameof(AppLoginSubjectObservation);
}
internal readonly record struct AppLoginPolicyObservation(Guid Application, Guid User, AppLoginPolicyOutcome Outcome,
    AppLoginEnrollmentEvidence Enrollment)
{
    public override string ToString() => nameof(AppLoginPolicyObservation);
}
internal readonly record struct AppLoginAuditObservation(Guid Application, Guid User, AppLoginAuditOutcome Outcome)
{
    public override string ToString() => nameof(AppLoginAuditObservation);
}
internal readonly record struct AppLoginCandidateResult(AppLoginCandidateOutcome Outcome, Guid? Application = null, Guid? User = null)
{
    public override string ToString() => nameof(AppLoginCandidateResult);
}

/// <summary>Held boundary for existing owning checks, not another credential, authority, registration or token mechanism.</summary>
/// <remarks>The future owning integration must preserve the existing app admission, password verifier, active User,
/// trusted policy and final audit semantics. An enrolled additional factor is available here only through a qualified
/// existing implementation; no enrollment or verifier is provided by this source. The current active handlers remain unchanged.</remarks>
internal interface IExistingAppLoginChecks
{
    Task<AppLoginScopeObservation> ObserveAppAsync(Guid application, CancellationToken cancellationToken);
    Task<AppLoginPrimaryObservation> CheckUsernameAsync(Guid application, string identity, string credential, CancellationToken cancellationToken);
    Task<AppLoginSubjectObservation> ObserveActiveUserAsync(Guid application, Guid user, CancellationToken cancellationToken);
    Task<AppLoginPolicyObservation> ObserveCurrentPolicyAsync(Guid application, Guid user, CancellationToken cancellationToken);
    Task<AppLoginSubjectObservation> CheckEnrolledAuthenticatorAsync(Guid application, Guid user, string credential, CancellationToken cancellationToken);
    Task<AppLoginAuditObservation> CompleteExistingAuditAsync(Guid application, Guid user, CancellationToken cancellationToken);
}

/// <summary>Nonregistered interactive owning coordination, ending in a candidate only.</summary>
/// <remarks>The caller must separately admit the request mode, configured app, bounded JSON and transport contract.
/// This source does not support bearer input, issue or attach an assertion, return an HTTP response, or retain a partial
/// request. The existing bodyless bearer-validation boundary, actual policy/proof/authority adapters and route remain separate.</remarks>
internal sealed class AppLoginCoordinator(TOTPLoginLifecycle email, IExistingAppLoginChecks checks)
{
    internal async Task<AppLoginCandidateResult> EvaluateInteractiveAsync(Guid application, JsonElement body, CancellationToken cancellationToken)
    {
        if (application == Guid.Empty || !InteractiveLoginRequestShapeValidator.TryClassify(body, out var shape))
            return Result(AppLoginCandidateOutcome.Malformed);
        cancellationToken.ThrowIfCancellationRequested();
        AppLoginScopeObservation app = await checks.ObserveAppAsync(application, cancellationToken);
        if (app.Application != application || app.Outcome != AppLoginCheckOutcome.Confirmed)
            return Result(app.Application == application && app.Outcome == AppLoginCheckOutcome.Rejected
                ? AppLoginCandidateOutcome.Rejected : AppLoginCandidateOutcome.Unavailable);
        cancellationToken.ThrowIfCancellationRequested();

        Guid user;
        AppLoginLifecycleResult? emailCandidate = null;
        string? additionalCredential = null;
        if (shape is InteractiveLoginRequestShape.EmailDelivery or InteractiveLoginRequestShape.EmailVerification)
        {
            // Extraction occurs only after the complete immutable parsed shape
            // is accepted; no caller-supplied scope, policy or continuation.
            JsonElement item = body.GetProperty("logins")[0];
            string identity = item.GetProperty("identity").GetString()!;
            AppLoginLifecycleResult outcome = shape == InteractiveLoginRequestShape.EmailDelivery
                ? await email.RequestEmailAsync(application, identity, cancellationToken)
                : await email.VerifyEmailAsync(application, identity, item.GetProperty("credential").GetString()!, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (shape == InteractiveLoginRequestShape.EmailDelivery || outcome.Status != LoginLifecycleStatus.VerifiedUserCandidate)
                return MapEmailOutcome(shape, outcome);
            if (outcome.User is not Guid subject || subject == Guid.Empty || outcome.EstablishedWindow is null)
                return Result(AppLoginCandidateOutcome.Unavailable);
            if (!email.IsCurrentCandidate(outcome))
                return Result(AppLoginCandidateOutcome.Rejected);
            user = subject;
            emailCandidate = outcome;
        }
        else if (shape is InteractiveLoginRequestShape.UsernamePassword or InteractiveLoginRequestShape.UsernameWithAuthenticator)
        {
            string? identity = null;
            string? primaryCredential = null;
            foreach (JsonElement item in body.GetProperty("logins").EnumerateArray())
            {
                if (item.GetProperty("loginKind").ValueEquals("username"))
                {
                    identity = item.GetProperty("identity").GetString();
                    primaryCredential = item.GetProperty("credential").GetString();
                }
                else
                    additionalCredential = item.GetProperty("credential").GetString();
            }
            if (identity is null || primaryCredential is null ||
                (shape == InteractiveLoginRequestShape.UsernameWithAuthenticator) != (additionalCredential is not null))
                return Result(AppLoginCandidateOutcome.Malformed);
            // Preserve the exact password string for the existing check. No
            // legacy Basic wrapper, conversion, new verifier or lookup fallback.
            AppLoginPrimaryObservation primary = await checks.CheckUsernameAsync(application, identity, primaryCredential, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (primary.Application != application || primary.Outcome != AppLoginCheckOutcome.Confirmed ||
                primary.User is not Guid subject || subject == Guid.Empty)
                return Result(primary.Application == application && primary.Outcome == AppLoginCheckOutcome.Rejected && primary.User is null
                    ? AppLoginCandidateOutcome.Rejected : AppLoginCandidateOutcome.Unavailable);
            user = subject;
        }
        else
            return Result(AppLoginCandidateOutcome.Malformed);

        AppLoginSubjectObservation active = await checks.ObserveActiveUserAsync(application, user, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (SubjectFailure(application, user, active) is AppLoginCandidateOutcome activeFailure)
            return Result(activeFailure);
        if (emailCandidate is AppLoginLifecycleResult afterActive && !email.IsCurrentCandidate(afterActive))
            return Result(AppLoginCandidateOutcome.Rejected);
        AppLoginPolicyObservation policy = await checks.ObserveCurrentPolicyAsync(application, user, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (policy.Application != application || policy.User != user || policy.Outcome is not
            (AppLoginPolicyOutcome.PrimaryPermitted or AppLoginPolicyOutcome.AuthenticatorRequired))
            return Result(policy.Application == application && policy.User == user && policy.Outcome == AppLoginPolicyOutcome.Denied
                ? AppLoginCandidateOutcome.Rejected : AppLoginCandidateOutcome.Unavailable);

        bool requiresAdditional = policy.Outcome == AppLoginPolicyOutcome.AuthenticatorRequired;
        if (requiresAdditional || additionalCredential is not null)
        {
            // Only the approved username+authenticator combination can supply
            // this factor. Unknown/unavailable enrollment is never support.
            if (shape is not (InteractiveLoginRequestShape.UsernamePassword or InteractiveLoginRequestShape.UsernameWithAuthenticator))
                return Result(AppLoginCandidateOutcome.Rejected);
            if (policy.Enrollment != AppLoginEnrollmentEvidence.SupportedEnrolled)
                return Result(policy.Enrollment == AppLoginEnrollmentEvidence.UnsupportedOrNotEnrolled
                    ? AppLoginCandidateOutcome.Rejected : AppLoginCandidateOutcome.Unavailable);
            if (additionalCredential is null)
                return Result(AppLoginCandidateOutcome.AuthenticatorRequested);
            // Always check a supplied additional factor, even when it was
            // optional. Bind to the exact primary User and configured app.
            AppLoginSubjectObservation factor = await checks.CheckEnrolledAuthenticatorAsync(application, user, additionalCredential, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (SubjectFailure(application, user, factor) is AppLoginCandidateOutcome factorFailure)
                return Result(factorFailure);
        }

        if (emailCandidate is AppLoginLifecycleResult beforeAudit && !email.IsCurrentCandidate(beforeAudit))
            return Result(AppLoginCandidateOutcome.Rejected);
        // The existing audit disposition is a distinct required boundary, not
        // implied by proof, candidate, missing data or an exception. The
        // current no-IP path has an explicit no-write disposition only when
        // positively supplied by the established server context.
        cancellationToken.ThrowIfCancellationRequested();
        AppLoginAuditObservation audit = await checks.CompleteExistingAuditAsync(application, user, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (audit.Application != application || audit.User != user || audit.Outcome is not
            (AppLoginAuditOutcome.RequiredWriteConfirmed or AppLoginAuditOutcome.NoWriteRequiredByExistingContext))
            return Result(AppLoginCandidateOutcome.Unavailable);
        if (emailCandidate is AppLoginLifecycleResult afterAudit && !email.IsCurrentCandidate(afterAudit))
            return Result(AppLoginCandidateOutcome.Rejected);
        // Candidate only. No token builder, assertion or header is present.
        return new(AppLoginCandidateOutcome.InteractiveCandidate, application, user);
    }

    private static AppLoginCandidateOutcome? SubjectFailure(Guid application, Guid user, AppLoginSubjectObservation observed)
    {
        if (observed.Application != application || observed.User != user)
            return AppLoginCandidateOutcome.Unavailable;
        return observed.Outcome switch
        {
            AppLoginCheckOutcome.Confirmed => null,
            AppLoginCheckOutcome.Rejected => AppLoginCandidateOutcome.Rejected,
            _ => AppLoginCandidateOutcome.Unavailable,
        };
    }

    private static AppLoginCandidateResult MapEmailOutcome(InteractiveLoginRequestShape shape, AppLoginLifecycleResult result)
    {
        if (result.User is not null || result.EstablishedWindow is not null)
            return Result(AppLoginCandidateOutcome.Unavailable);
        return Result(result.Status switch
        {
            LoginLifecycleStatus.Invalid => AppLoginCandidateOutcome.Malformed,
            LoginLifecycleStatus.Denied => AppLoginCandidateOutcome.Rejected,
            LoginLifecycleStatus.Limited => AppLoginCandidateOutcome.Throttled,
            LoginLifecycleStatus.DeliveryAccepted when shape == InteractiveLoginRequestShape.EmailDelivery => AppLoginCandidateOutcome.EmailDeliveryAccepted,
            _ => AppLoginCandidateOutcome.Unavailable,
        });
    }
    private static AppLoginCandidateResult Result(AppLoginCandidateOutcome outcome) => new(outcome);
}

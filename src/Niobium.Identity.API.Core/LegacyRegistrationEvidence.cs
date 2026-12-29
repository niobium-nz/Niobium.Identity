namespace Niobium.Identity.API;

/// <summary>Explicit presence of the old pending flag; neither absence nor false is the unobserved default.</summary>
internal enum LegacyPendingField
{
    Unobserved = 0,
    Missing,
    False,
    True,
    Invalid,
}

internal enum LegacyGuidFieldState
{
    Unobserved = 0,
    Missing,
    Present,
    Invalid,
}

/// <summary>A supplied marker or identifier observation, preserving unobserved, known missing, malformed and present.</summary>
internal readonly record struct LegacyGuidField
{
    internal LegacyGuidFieldState State { get; }
    internal Guid Value { get; }

    private LegacyGuidField(LegacyGuidFieldState state, Guid value)
    {
        State = state;
        Value = value;
    }

    internal static LegacyGuidField Missing => new(LegacyGuidFieldState.Missing, Guid.Empty);
    internal static LegacyGuidField Present(Guid value) => new(LegacyGuidFieldState.Present, value);
    internal static LegacyGuidField Invalid => new(LegacyGuidFieldState.Invalid, Guid.Empty);

    public override string ToString() => nameof(LegacyGuidField);
}

internal enum LegacyUserObservationState
{
    Unobserved = 0,
    NotObserved,
    ConfirmedAbsent,
    ConfirmedPresent,
    Uncertain,
}

/// <summary>Supplied User read evidence, not an independent read or active-account decision. The default is unobserved.</summary>
internal readonly record struct LegacyUserObservation
{
    internal LegacyUserObservationState State { get; }
    internal Guid RequestedUserId { get; }
    internal LegacyGuidField UserId { get; }
    internal LegacyGuidField RegistrationId { get; }

    private LegacyUserObservation(LegacyUserObservationState state, Guid requestedUserId,
        LegacyGuidField userId, LegacyGuidField registrationId)
    {
        State = state;
        RequestedUserId = requestedUserId;
        UserId = userId;
        RegistrationId = registrationId;
    }

    internal static LegacyUserObservation NotObserved => new(LegacyUserObservationState.NotObserved, default, default, default);
    internal static LegacyUserObservation ConfirmedAbsent(Guid requestedUserId) =>
        new(LegacyUserObservationState.ConfirmedAbsent, requestedUserId, default, default);
    internal static LegacyUserObservation ConfirmedPresent(Guid requestedUserId, LegacyGuidField userId,
        LegacyGuidField registrationId) =>
        new(LegacyUserObservationState.ConfirmedPresent, requestedUserId, userId, registrationId);
    internal static LegacyUserObservation Uncertain => new(LegacyUserObservationState.Uncertain, default, default, default);

    public override string ToString() => nameof(LegacyUserObservation);
}

/// <summary>Metadata compatibility evidence shapes; none establishes authentication, a new link or a migration action.</summary>
internal enum LegacyRegistrationEvidenceShape
{
    Unresolved,
    UnlinkedNoMarkerShape,
    PreMarkerLinkMatchingUserShape,
    NonPendingLinkMatchingUserShape,
    NonPendingLinkMarkerDifferenceShape,
    PendingWithoutReservationShape,
    PendingReservationUserAbsentShape,
    PendingReservationMarkerMatchedUserShape,
}

/// <summary>Classifies already supplied legacy markers for a future migration inventory, without accessing or changing rows.</summary>
/// <remarks>Every shape preserves the original evidence. A pending reserved User is never interpreted as a completed link.
/// A user read can only be supplied after the owning operation verifies its exact identity and read outcome.
/// This helper does not establish snapshot consistency, row provenance, active account, linkage, or migration admission.</remarks>
internal static class LegacyRegistrationEvidenceClassifier
{
    internal static LegacyRegistrationEvidenceShape Inspect(LegacyPendingField pending,
        LegacyGuidField loginRegistrationId, LegacyGuidField loginUser, LegacyUserObservation user)
    {
        if (pending is not (LegacyPendingField.Missing or LegacyPendingField.False or LegacyPendingField.True) ||
            loginUser.State != LegacyGuidFieldState.Present ||
            !IsMissingOrNonemptyMarker(loginRegistrationId))
        {
            return LegacyRegistrationEvidenceShape.Unresolved;
        }

        if (pending == LegacyPendingField.True)
        {
            return InspectPending(loginRegistrationId, loginUser.Value, user);
        }

        // An omitted flag with a present registration marker is ambiguous;
        // materializing a missing Boolean as false must not resolve it.
        if (pending == LegacyPendingField.Missing && loginRegistrationId.State != LegacyGuidFieldState.Missing)
        {
            return LegacyRegistrationEvidenceShape.Unresolved;
        }

        if (loginUser.Value == Guid.Empty)
        {
            return loginRegistrationId.State == LegacyGuidFieldState.Missing &&
                user.State == LegacyUserObservationState.NotObserved
                ? LegacyRegistrationEvidenceShape.UnlinkedNoMarkerShape
                : LegacyRegistrationEvidenceShape.Unresolved;
        }

        // A missing, unavailable or mismatched User does not erase a nonempty
        // Login.User or make that existing reference eligible for replacement.
        if (!MatchesUser(loginUser.Value, user))
        {
            return LegacyRegistrationEvidenceShape.Unresolved;
        }

        if (pending == LegacyPendingField.Missing)
        {
            return LegacyRegistrationEvidenceShape.PreMarkerLinkMatchingUserShape;
        }

        // A completed flag is not a pending reservation. Retain a differing
        // marker as reconciliation evidence without invalidating the existing
        // nonempty reference; several Logins can refer to the same User.
        if (loginRegistrationId.State == LegacyGuidFieldState.Present &&
            (user.RegistrationId.State != LegacyGuidFieldState.Present ||
             loginRegistrationId.Value != user.RegistrationId.Value))
        {
            return LegacyRegistrationEvidenceShape.NonPendingLinkMarkerDifferenceShape;
        }

        return LegacyRegistrationEvidenceShape.NonPendingLinkMatchingUserShape;
    }

    private static LegacyRegistrationEvidenceShape InspectPending(LegacyGuidField registrationId,
        Guid userId, LegacyUserObservation user)
    {
        if (registrationId.State != LegacyGuidFieldState.Present)
        {
            return LegacyRegistrationEvidenceShape.Unresolved;
        }
        if (userId == Guid.Empty)
        {
            return user.State == LegacyUserObservationState.NotObserved
                ? LegacyRegistrationEvidenceShape.PendingWithoutReservationShape
                : LegacyRegistrationEvidenceShape.Unresolved;
        }

        if (user.State == LegacyUserObservationState.ConfirmedAbsent && user.RequestedUserId == userId)
        {
            return LegacyRegistrationEvidenceShape.PendingReservationUserAbsentShape;
        }

        return MatchesUser(userId, user) &&
            user.RegistrationId.State == LegacyGuidFieldState.Present &&
            user.RegistrationId.Value == registrationId.Value
            ? LegacyRegistrationEvidenceShape.PendingReservationMarkerMatchedUserShape
            : LegacyRegistrationEvidenceShape.Unresolved;
    }

    private static bool MatchesUser(Guid expected, LegacyUserObservation user) =>
        user.State == LegacyUserObservationState.ConfirmedPresent && user.RequestedUserId == expected &&
        user.UserId.State == LegacyGuidFieldState.Present && user.UserId.Value == expected &&
        IsMissingOrNonemptyMarker(user.RegistrationId);

    private static bool IsMissingOrNonemptyMarker(LegacyGuidField marker) =>
        marker.State == LegacyGuidFieldState.Missing ||
        (marker.State == LegacyGuidFieldState.Present && marker.Value != Guid.Empty);
}

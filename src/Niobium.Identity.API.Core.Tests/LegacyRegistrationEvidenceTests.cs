namespace Niobium.Identity.API.Core.Tests;

[TestClass]
public sealed class LegacyRegistrationEvidenceTests
{
    private static readonly Guid User = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid OtherUser = new("22222222-2222-4222-8222-222222222222");
    private static readonly Guid Marker = new("33333333-3333-4333-8333-333333333333");
    private static readonly Guid OtherMarker = new("44444444-4444-4444-8444-444444444444");

    private static LegacyGuidField Id(Guid value) => LegacyGuidField.Present(value);
    private static LegacyUserObservation Match(LegacyGuidField registration) =>
        LegacyUserObservation.ConfirmedPresent(User, Id(User), registration);

    private static LegacyRegistrationEvidenceShape Classify(LegacyPendingField pending, LegacyGuidField registration,
        LegacyGuidField loginUser, LegacyUserObservation user) =>
        LegacyRegistrationEvidenceClassifier.Inspect(pending, registration, loginUser, user);

    [TestMethod]
    public void MissingFlagAndExplicitFalseRemainDistinctEvidence()
    {
        Assert.AreEqual(LegacyRegistrationEvidenceShape.PreMarkerLinkMatchingUserShape,
            Classify(LegacyPendingField.Missing, LegacyGuidField.Missing, Id(User), Match(LegacyGuidField.Missing)));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.NonPendingLinkMatchingUserShape,
            Classify(LegacyPendingField.False, LegacyGuidField.Missing, Id(User), Match(LegacyGuidField.Missing)));
        // A User can be shared by several Logins. A marker on the User alone
        // does not prove when this markerless Login was linked.
        Assert.AreEqual(LegacyRegistrationEvidenceShape.PreMarkerLinkMatchingUserShape,
            Classify(LegacyPendingField.Missing, LegacyGuidField.Missing, Id(User), Match(Id(OtherMarker))));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
            Classify(LegacyPendingField.Missing, Id(Marker), Id(User), Match(Id(Marker))));
    }

    [TestMethod]
    public void UnlinkedShapeRequiresExplicitEmptyUserAndNoMarker()
    {
        foreach (LegacyPendingField flag in new[] { LegacyPendingField.Missing, LegacyPendingField.False })
        {
            Assert.AreEqual(LegacyRegistrationEvidenceShape.UnlinkedNoMarkerShape,
                Classify(flag, LegacyGuidField.Missing, Id(Guid.Empty), LegacyUserObservation.NotObserved));
            Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
                Classify(flag, LegacyGuidField.Missing, LegacyGuidField.Missing, LegacyUserObservation.NotObserved));
            Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
                Classify(flag, Id(Marker), Id(Guid.Empty), LegacyUserObservation.NotObserved));
            Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
                Classify(flag, LegacyGuidField.Missing, Id(Guid.Empty), Match(Id(Marker))));
        }
    }

    [TestMethod]
    public void PendingWithoutReservationRequiresTheExistingNonemptyMarker()
    {
        Assert.AreEqual(LegacyRegistrationEvidenceShape.PendingWithoutReservationShape,
            Classify(LegacyPendingField.True, Id(Marker), Id(Guid.Empty), LegacyUserObservation.NotObserved));
        foreach (LegacyGuidField marker in new[] { LegacyGuidField.Missing, LegacyGuidField.Invalid, Id(Guid.Empty) })
            Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
                Classify(LegacyPendingField.True, marker, Id(Guid.Empty), LegacyUserObservation.NotObserved));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
            Classify(LegacyPendingField.True, Id(Marker), Id(Guid.Empty), LegacyUserObservation.ConfirmedAbsent(User)));
    }

    [TestMethod]
    public void PendingReservationAbsentAndExactMatchingCandidateRemainPendingShapes()
    {
        Assert.AreEqual(LegacyRegistrationEvidenceShape.PendingReservationUserAbsentShape,
            Classify(LegacyPendingField.True, Id(Marker), Id(User), LegacyUserObservation.ConfirmedAbsent(User)));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.PendingReservationMarkerMatchedUserShape,
            Classify(LegacyPendingField.True, Id(Marker), Id(User), Match(Id(Marker))));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.NonPendingLinkMatchingUserShape,
            Classify(LegacyPendingField.False, Id(Marker), Id(User), Match(Id(Marker))));
    }

    [TestMethod]
    public void PendingMismatchUnknownAndMalformedUserEvidenceRemainUnresolved()
    {
        foreach (LegacyUserObservation user in new[]
        {
            LegacyUserObservation.NotObserved,
            LegacyUserObservation.Uncertain,
            Match(LegacyGuidField.Missing),
            Match(Id(OtherMarker)),
            Match(LegacyGuidField.Invalid),
            Match(Id(Guid.Empty)),
            LegacyUserObservation.ConfirmedPresent(User, Id(OtherUser), Id(Marker)),
            LegacyUserObservation.ConfirmedPresent(User, LegacyGuidField.Missing, Id(Marker)),
            LegacyUserObservation.ConfirmedPresent(User, LegacyGuidField.Invalid, Id(Marker)),
            LegacyUserObservation.ConfirmedPresent(User, Id(Guid.Empty), Id(Marker)),
        })
            Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
                Classify(LegacyPendingField.True, Id(Marker), Id(User), user));
    }

    [TestMethod]
    public void NonPendingMarkerDifferenceIsPreservedSeparatelyNotAReplacementDecision()
    {
        Assert.AreEqual(LegacyRegistrationEvidenceShape.NonPendingLinkMarkerDifferenceShape,
            Classify(LegacyPendingField.False, Id(Marker), Id(User), Match(Id(OtherMarker))));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.NonPendingLinkMarkerDifferenceShape,
            Classify(LegacyPendingField.False, Id(Marker), Id(User), Match(LegacyGuidField.Missing)));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.NonPendingLinkMatchingUserShape,
            Classify(LegacyPendingField.False, LegacyGuidField.Missing, Id(User), Match(Id(OtherMarker))));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
            Classify(LegacyPendingField.False, Id(Marker), Id(User), Match(LegacyGuidField.Invalid)));
    }

    [TestMethod]
    public void MissingOrUncertainExistingUserNeverMakesANonemptyReferenceUnlinked()
    {
        foreach (LegacyPendingField flag in new[] { LegacyPendingField.Missing, LegacyPendingField.False })
        {
            foreach (LegacyUserObservation user in new[]
            {
                LegacyUserObservation.ConfirmedAbsent(User), LegacyUserObservation.NotObserved, LegacyUserObservation.Uncertain,
                LegacyUserObservation.ConfirmedPresent(User, Id(OtherUser), LegacyGuidField.Missing),
                LegacyUserObservation.ConfirmedPresent(User, Id(Guid.Empty), LegacyGuidField.Missing),
            })
                Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
                    Classify(flag, LegacyGuidField.Missing, Id(User), user));
        }
    }

    [TestMethod]
    public void ReadOutcomeMustBeBoundToTheSameRequestedUser()
    {
        Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
            Classify(LegacyPendingField.True, Id(Marker), Id(User), LegacyUserObservation.ConfirmedAbsent(OtherUser)));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
            Classify(LegacyPendingField.True, Id(Marker), Id(User), LegacyUserObservation.ConfirmedAbsent(Guid.Empty)));
        LegacyUserObservation mismatchedRequest = LegacyUserObservation.ConfirmedPresent(OtherUser, Id(User), Id(Marker));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
            Classify(LegacyPendingField.True, Id(Marker), Id(User), mismatchedRequest));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
            Classify(LegacyPendingField.False, Id(Marker), Id(User), mismatchedRequest));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
            Classify(LegacyPendingField.Missing, LegacyGuidField.Missing, Id(User), mismatchedRequest));
    }

    [TestMethod]
    public void DefaultOrUnobservedRequiredEvidenceNeverBecomesKnownMissing()
    {
        Assert.AreEqual(LegacyGuidFieldState.Unobserved, default(LegacyGuidField).State);
        Assert.AreEqual(LegacyGuidFieldState.Missing, LegacyGuidField.Missing.State);
        Assert.AreEqual(LegacyUserObservationState.Unobserved, default(LegacyUserObservation).State);
        Assert.AreEqual(LegacyUserObservationState.NotObserved, LegacyUserObservation.NotObserved.State);

        // Replace every nonempty combination of the four supplied evidence
        // positions with its uninitialized default. None may establish a
        // known-missing field, known-absent User or intentional no-read shape.
        var complete = new[]
        {
            (LegacyPendingField.Missing, LegacyGuidField.Missing, Id(Guid.Empty), LegacyUserObservation.NotObserved,
                LegacyRegistrationEvidenceShape.UnlinkedNoMarkerShape),
            (LegacyPendingField.Missing, LegacyGuidField.Missing, Id(User), Match(LegacyGuidField.Missing),
                LegacyRegistrationEvidenceShape.PreMarkerLinkMatchingUserShape),
            (LegacyPendingField.False, Id(Marker), Id(User), Match(Id(Marker)),
                LegacyRegistrationEvidenceShape.NonPendingLinkMatchingUserShape),
            (LegacyPendingField.False, Id(Marker), Id(User), Match(Id(OtherMarker)),
                LegacyRegistrationEvidenceShape.NonPendingLinkMarkerDifferenceShape),
            (LegacyPendingField.True, Id(Marker), Id(Guid.Empty), LegacyUserObservation.NotObserved,
                LegacyRegistrationEvidenceShape.PendingWithoutReservationShape),
            (LegacyPendingField.True, Id(Marker), Id(User), LegacyUserObservation.ConfirmedAbsent(User),
                LegacyRegistrationEvidenceShape.PendingReservationUserAbsentShape),
            (LegacyPendingField.True, Id(Marker), Id(User), Match(Id(Marker)),
                LegacyRegistrationEvidenceShape.PendingReservationMarkerMatchedUserShape),
        };
        foreach (var (pending, registration, loginUser, user, expected) in complete)
        {
            Assert.AreEqual(expected, Classify(pending, registration, loginUser, user));
            for (int mask = 1; mask < 16; mask++)
                Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
                    Classify((mask & 1) != 0 ? default : pending,
                        (mask & 2) != 0 ? default : registration,
                        (mask & 4) != 0 ? default : loginUser,
                        (mask & 8) != 0 ? default : user));
        }

        // A positively supplied read still needs its required output fields.
        Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
            Classify(LegacyPendingField.Missing, LegacyGuidField.Missing, Id(User),
                LegacyUserObservation.ConfirmedPresent(User, Id(User), default)));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
            Classify(LegacyPendingField.True, Id(Marker), Id(User),
                LegacyUserObservation.ConfirmedPresent(User, default, Id(Marker))));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
            Classify(LegacyPendingField.False, LegacyGuidField.Missing, Id(User),
                LegacyUserObservation.ConfirmedPresent(User, default, default)));
    }

    [TestMethod]
    public void InvalidFieldEvidenceNeverChoosesAStateAndFormattingDoesNotExposeIds()
    {
        Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
            Classify(LegacyPendingField.Invalid, Id(Marker), Id(User), Match(Id(Marker))));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
            Classify((LegacyPendingField)123, Id(Marker), Id(User), Match(Id(Marker))));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
            Classify(LegacyPendingField.True, Id(Marker), LegacyGuidField.Invalid, Match(Id(Marker))));
        Assert.AreEqual(LegacyRegistrationEvidenceShape.Unresolved,
            Classify(LegacyPendingField.False, Id(Guid.Empty), Id(User), Match(LegacyGuidField.Missing)));
        Assert.AreEqual(nameof(LegacyGuidField), Id(User).ToString());
        Assert.AreEqual(nameof(LegacyUserObservation), Match(Id(Marker)).ToString());
    }
}

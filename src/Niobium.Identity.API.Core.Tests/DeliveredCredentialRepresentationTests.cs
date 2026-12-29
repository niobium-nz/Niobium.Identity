using System.Text.Json;

namespace Niobium.Identity.API.Core.Tests;

[TestClass]
public sealed class DeliveredCredentialRepresentationTests
{
    private const string Operation = "fictional-established-operation";
    private static readonly DateTimeOffset Issued = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
    private static readonly DateTimeOffset Window = Issued.AddMinutes(-20);
    private static readonly DateTimeOffset Resend = Issued.AddMinutes(1);
    private static readonly string Opaque = new('A', 64); // invented encoded placeholder, not an actual verifier

    private static DeliveredCredentialRepresentation Established(string? verifier = null) =>
        DeliveredCredentialRepresentation.FromEstablished(Operation, Issued, Window, 3, Resend, verifier);

    private static DeliveredCredentialRepresentation Read(string supplied, DeliveredCredentialReadShape shape)
    {
        Assert.AreEqual(shape, DeliveredCredentialRepresentation.Read(supplied, out var result));
        Assert.IsNotNull(result);
        return result;
    }

    private static void Refuse(string? supplied, DeliveredCredentialReadShape shape = DeliveredCredentialReadShape.Malformed)
    {
        Assert.AreEqual(shape, DeliveredCredentialRepresentation.Read(supplied, out var result));
        Assert.IsNull(result);
    }

    [TestMethod]
    public void EstablishedMetadataAndOpaqueShapeRoundTripWithoutDeadlineOrPolicyDecision()
    {
        DeliveredCredentialRepresentation original = DeliveredCredentialRepresentation.FromEstablished(
            Operation, Issued.ToOffset(TimeSpan.FromHours(3)), Window.ToOffset(TimeSpan.FromHours(-2)), 3, Resend.ToOffset(TimeSpan.FromHours(1)), Opaque);
        string serialized = original.Serialize();
        using JsonDocument document = JsonDocument.Parse(serialized);
        Assert.AreEqual(8, document.RootElement.EnumerateObject().Count());
        Assert.AreEqual("niobium-delivered-code", document.RootElement.GetProperty("format").GetString());
        Assert.AreEqual(1, document.RootElement.GetProperty("version").GetInt32());
        Assert.IsFalse(document.RootElement.TryGetProperty("attemptsLeft", out _));
        Assert.IsFalse(document.RootElement.TryGetProperty("deadline", out _));
        Assert.IsFalse(document.RootElement.TryGetProperty("consumed", out _));

        DeliveredCredentialRepresentation restored = Read(serialized, DeliveredCredentialReadShape.KnownOpaqueVerifier);
        Assert.AreEqual(Operation, restored.OperationId);
        Assert.AreEqual(Issued, restored.OriginalIssuedAt);
        Assert.AreEqual(TimeSpan.Zero, restored.OriginalIssuedAt.Offset);
        Assert.AreEqual(Window, restored.SendWindowStart);
        Assert.AreEqual(TimeSpan.Zero, restored.SendWindowStart.Offset);
        Assert.AreEqual(3, restored.SendCount);
        Assert.AreEqual(Resend, restored.ResendNotBefore);
        Assert.AreEqual(Opaque, restored.ProtectedVerifier);
        Assert.AreEqual(serialized, restored.Serialize());
        Assert.AreEqual(nameof(DeliveredCredentialRepresentation), restored.ToString());
    }

    [TestMethod]
    public void NoUsableVerifierRetainsEstablishedBudgetAndUsesNonNullOuterValue()
    {
        DeliveredCredentialRepresentation original = Established(Opaque);
        DeliveredCredentialRepresentation without = original.WithoutUsableVerifier();
        string serialized = without.Serialize();
        Assert.IsFalse(string.IsNullOrEmpty(serialized));
        Assert.IsFalse(serialized.Contains(Opaque, StringComparison.Ordinal));
        using JsonDocument document = JsonDocument.Parse(serialized);
        Assert.AreEqual(JsonValueKind.Null, document.RootElement.GetProperty("protectedVerifier").ValueKind);
        DeliveredCredentialRepresentation restored = Read(serialized, DeliveredCredentialReadShape.KnownNoUsableVerifier);
        Assert.AreEqual(Operation, restored.OperationId);
        Assert.AreEqual(Issued, restored.OriginalIssuedAt);
        Assert.AreEqual(Window, restored.SendWindowStart);
        Assert.AreEqual(3, restored.SendCount);
        Assert.AreEqual(Resend, restored.ResendNotBefore);
        Assert.IsNull(restored.ProtectedVerifier);
        Assert.AreEqual(Opaque, original.ProtectedVerifier);
        Assert.AreEqual(serialized, Established().Serialize());
    }

    [TestMethod]
    public void ResendLimitMetadataIsIndependentFromUsableVerifierAndIsNotASuccessFlag()
    {
        var active = Established(Opaque);
        var exhaustedCandidate = active.WithoutUsableVerifier();
        var successfulCandidate = active.SuccessfulProofWriteCandidate();
        Assert.IsNull(exhaustedCandidate.ProtectedVerifier);
        Assert.IsNull(successfulCandidate.ProtectedVerifier);
        Assert.AreEqual(Resend, exhaustedCandidate.ResendNotBefore);
        Assert.IsNull(successfulCandidate.ResendNotBefore);
        Assert.AreEqual(active.OperationId, successfulCandidate.OperationId);
        Assert.AreEqual(active.OriginalIssuedAt, successfulCandidate.OriginalIssuedAt);
        Assert.AreEqual(active.SendWindowStart, successfulCandidate.SendWindowStart);
        Assert.AreEqual(active.SendCount, successfulCandidate.SendCount);
        Assert.AreEqual(Resend, Read(exhaustedCandidate.Serialize(), DeliveredCredentialReadShape.KnownNoUsableVerifier).ResendNotBefore);
        Assert.IsNull(Read(successfulCandidate.Serialize(), DeliveredCredentialReadShape.KnownNoUsableVerifier).ResendNotBefore);
        Assert.ThrowsExactly<ArgumentException>(() =>
            DeliveredCredentialRepresentation.FromEstablished(Operation, Issued, Window, 3, null, Opaque));
        Assert.ThrowsExactly<ArgumentException>(() =>
            DeliveredCredentialRepresentation.FromEstablished(Operation, Issued, Window, 3, Issued.AddTicks(-1), Opaque));
    }

    [TestMethod]
    public void NullEmptyLegacyAndUnsupportedVersionAreNotUsableRepresentations()
    {
        Refuse(null, DeliveredCredentialReadShape.NullSuppliedValue);
        Refuse("", DeliveredCredentialReadShape.EmptySuppliedValue);
        Refuse(" ", DeliveredCredentialReadShape.LegacyOrUnrecognized);
        Refuse("fictional-legacy-value", DeliveredCredentialReadShape.LegacyOrUnrecognized);
        Refuse("""{"legacy":"fictional"}""", DeliveredCredentialReadShape.LegacyOrUnrecognized);
        Refuse("""{"format":"another-format","version":1}""", DeliveredCredentialReadShape.LegacyOrUnrecognized);
        Refuse("""{"format":"niobium-delivered-code","version":2,"future":{"nested":true}}""",
            DeliveredCredentialReadShape.UnsupportedVersion);
        Refuse("""{"format":"niobium-delivered-code","version":2147483647}""",
            DeliveredCredentialReadShape.UnsupportedVersion);
    }

    [TestMethod]
    public void KnownFormatRequiresExactCompleteUniqueFieldsAndVersion()
    {
        string valid = Established().Serialize();
        foreach (string malformed in new[]
        {
            """{"format":"niobium-delivered-code"}""",
            """{"format":"niobium-delivered-code","version":null}""",
            """{"format":"niobium-delivered-code","version":"1"}""",
            """{"format":"niobium-delivered-code","version":0}""",
            """{"format":"niobium-delivered-code","version":-1}""",
            """{"format":"niobium-delivered-code","version":1.5}""",
            """{"format":null,"version":1}""",
            """{"format":"niobium-delivered-code","format":"another-format","version":1}""",
            valid.Replace("\"version\":1", "\"version\":1,\"version\":1", StringComparison.Ordinal),
            valid.Replace("\"sendCount\":3", "\"sendCount\":3,\"sendCount\":3", StringComparison.Ordinal),
            valid.Replace("\"sendCount\":3", "\"sendCount\":3,\"sendC\\u006funt\":3", StringComparison.Ordinal),
            valid.Replace("\"sendCount\":3", "\"otherCount\":3", StringComparison.Ordinal),
            valid.Replace("\"sendCount\":3", "\"SendCount\":3", StringComparison.Ordinal),
            valid.Replace(",\"protectedVerifier\":null", "", StringComparison.Ordinal),
            valid.Insert(valid.Length - 1, ",\"unrecognized\":true"),
            valid[..^1],
        })
            Refuse(malformed);
    }

    [TestMethod]
    public void SuppliedMetadataMustBeEstablishedAndPreserveCurrentBudgetShape()
    {
        foreach (int count in new[] { -1, 0, 6, int.MaxValue })
            Assert.ThrowsExactly<ArgumentException>(() =>
                DeliveredCredentialRepresentation.FromEstablished(Operation, Issued, Window, count, Resend, Opaque));
        foreach (string identity in new[] { "", " ", "\uD800" })
            Assert.ThrowsExactly<ArgumentException>(() =>
                DeliveredCredentialRepresentation.FromEstablished(identity, Issued, Window, 3, Resend, Opaque));
        Assert.ThrowsExactly<ArgumentException>(() =>
            DeliveredCredentialRepresentation.FromEstablished(Operation, default, Window, 3, Resend, Opaque));
        Assert.ThrowsExactly<ArgumentException>(() =>
            DeliveredCredentialRepresentation.FromEstablished(Operation, Issued, default, 3, Resend, Opaque));
        Assert.ThrowsExactly<ArgumentException>(() =>
            DeliveredCredentialRepresentation.FromEstablished(Operation, Issued, Issued.AddTicks(1), 3, Resend, Opaque));
        Assert.ThrowsExactly<ArgumentException>(() =>
            DeliveredCredentialRepresentation.FromEstablished(Operation, Issued, Issued.AddHours(-1), 3, Resend, Opaque));
        var boundary = DeliveredCredentialRepresentation.FromEstablished(Operation, Issued, Issued.AddHours(-1).AddTicks(1), 5, Resend, null);
        Assert.AreEqual(5, boundary.SendCount);
        Refuse(Established().Serialize().Replace("\"sendCount\":3", "\"sendCount\":0", StringComparison.Ordinal));
        Refuse(Established().Serialize().Replace("\"sendCount\":3", "\"sendCount\":6", StringComparison.Ordinal));
        Refuse(Established().Serialize().Replace("\"sendCount\":3", "\"sendCount\":3.5", StringComparison.Ordinal));
    }

    [TestMethod]
    public void OpaqueVerifierEncodingDoesNotAcceptRawOrMalformedValues()
    {
        foreach (string invalid in new[] { "", " ", "001234", "00123456", new string('A', 63), new string('A', 65),
            new string('a', 64), new string('G', 64), new string('Ａ', 64), "\uD800" })
        {
            Assert.ThrowsExactly<ArgumentException>(() => Established(invalid));
            string replacement = JsonSerializer.Serialize(invalid);
            Refuse(Established().Serialize().Replace("\"protectedVerifier\":null",
                "\"protectedVerifier\":" + replacement, StringComparison.Ordinal));
        }
        Refuse(Established().Serialize().Replace("\"protectedVerifier\":null", "\"protectedVerifier\":123456",
            StringComparison.Ordinal));
    }

    [TestMethod]
    public void ExactOriginalInstantAndOperationTextAreRetainedWithoutClockOrRenewal()
    {
        const string exact = " fictional operation α😀 ";
        var representation = DeliveredCredentialRepresentation.FromEstablished(exact, Issued.AddTicks(17), Window, 1, Resend, Opaque);
        var restored = Read(representation.Serialize(), DeliveredCredentialReadShape.KnownOpaqueVerifier);
        Assert.AreEqual(exact, restored.OperationId);
        Assert.AreEqual(Issued.AddTicks(17), restored.OriginalIssuedAt);
        Assert.AreEqual(Window, restored.SendWindowStart);
        string serialized = representation.Serialize();
        Assert.IsTrue(serialized.Contains("+00:00", StringComparison.Ordinal));
        Refuse(serialized.Replace("+00:00", "+01:00", StringComparison.Ordinal));
        Refuse(serialized.Replace("+00:00", "", StringComparison.Ordinal));
        Refuse(serialized.Replace("+00:00", "-00:00", StringComparison.Ordinal));
        Assert.AreEqual(Issued.AddTicks(17), Read(serialized.Replace("+00:00", "Z", StringComparison.Ordinal),
            DeliveredCredentialReadShape.KnownOpaqueVerifier).OriginalIssuedAt);
        // Unsupported sub-tick precision must not silently alter the original instant.
        Refuse(Established().Serialize().Replace("03:04:05+00:00", "03:04:05.123456789+00:00",
            StringComparison.Ordinal));
        Refuse(Established().Serialize().Replace("02:44:05+00:00", "02:44:05.123456789+00:00",
            StringComparison.Ordinal));
    }

    [TestMethod]
    public void MalformedDecodedUnicodeAndInvalidTypedFieldsRefuseWithoutReturningRecord()
    {
        string valid = Established().Serialize();
        Refuse(valid.Replace("\"operationId\":\"fictional-established-operation\"",
            "\"operationId\":\"\\uD800\"", StringComparison.Ordinal));
        Refuse(valid.Replace("\"operationId\":\"fictional-established-operation\"",
            "\"operationId\":null", StringComparison.Ordinal));
        Refuse(valid.Replace("\"operationId\":\"fictional-established-operation\"",
            "\"operationId\":123", StringComparison.Ordinal));
        Refuse(valid.Replace("\"operationId\"", "\"\\uD800\"", StringComparison.Ordinal));
        Refuse(valid.Replace("\"protectedVerifier\":null", "\"protectedVerifier\":\"\\uDC00\"", StringComparison.Ordinal));
        Refuse("""{"format":"\uD800","version":1}""");
    }
}

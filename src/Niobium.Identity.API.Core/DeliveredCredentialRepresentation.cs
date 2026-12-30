using System.Text.Json;

namespace Niobium.Identity.API;

/// <summary>Recognized representation evidence only; none establishes a valid proof or account.</summary>
internal enum DeliveredCredentialReadShape
{
    Unknown = 0,
    NullSuppliedValue,
    EmptySuppliedValue,
    LegacyOrUnrecognized,
    UnsupportedVersion,
    Malformed,
    KnownNoUsableVerifier,
    KnownOpaqueVerifier,
}

/// <summary>Immutable supplied metadata for an already established delivered-code issuance.</summary>
/// <remarks>No property establishes proof validity, delivery, account linkage or successful consumption.
/// The supplied opaque verifier's encoded shape is not evidence of its protection or provenance.</remarks>
internal sealed class DeliveredCredentialRepresentation
{
    internal string OperationId { get; }
    internal DateTimeOffset OriginalIssuedAt { get; }
    internal DateTimeOffset SendWindowStart { get; }
    internal int SendCount { get; }
    internal DateTimeOffset? ResendNotBefore { get; }
    internal string? ProtectedVerifier { get; }

    private DeliveredCredentialRepresentation(string operationId, DateTimeOffset originalIssuedAt,
        DateTimeOffset sendWindowStart, int sendCount, DateTimeOffset? resendNotBefore, string? protectedVerifier)
    {
        OperationId = operationId;
        OriginalIssuedAt = originalIssuedAt;
        SendWindowStart = sendWindowStart;
        SendCount = sendCount;
        ResendNotBefore = resendNotBefore;
        ProtectedVerifier = protectedVerifier;
    }

    internal static DeliveredCredentialRepresentation FromEstablished(string operationId, DateTimeOffset originalIssuedAt,
        DateTimeOffset sendWindowStart, int sendCount, DateTimeOffset? resendNotBefore, string? protectedVerifier)
    {
        DateTimeOffset issuance = originalIssuedAt.ToUniversalTime();
        DateTimeOffset window = sendWindowStart.ToUniversalTime();
        DateTimeOffset? resend = resendNotBefore?.ToUniversalTime();
        if (!HasEstablishedMetadata(operationId, issuance, window, sendCount, resend, protectedVerifier) ||
            !HasOpaqueVerifierShape(protectedVerifier))
        {
            // Do not include any supplied metadata or verifier contents.
            throw new ArgumentException("Invalid established delivered-code representation.");
        }
        return new DeliveredCredentialRepresentation(operationId, issuance, window, sendCount, resend, protectedVerifier);
    }

    /// <summary>Remove the usable verifier while retaining the supplied resend limit and other metadata.</summary>
    internal DeliveredCredentialRepresentation WithoutUsableVerifier() =>
        new(OperationId, OriginalIssuedAt, SendWindowStart, SendCount, ResendNotBefore, null);

    /// <summary>Represent the candidate for a successful-proof conditional write, with no usable verifier or resend delay.</summary>
    /// <remarks>The owning verified workflow must establish successful proof and confirm the exact conditional write.
    /// This value neither establishes success nor writes anything.</remarks>
    internal DeliveredCredentialRepresentation SuccessfulProofWriteCandidate() =>
        new(OperationId, OriginalIssuedAt, SendWindowStart, SendCount, null, null);

    private const string Format = "niobium-delivered-code";
    private const int Version = 1;

    /// <summary>Serialize a non-null outer value; an explicit null inner verifier carries no usable value.</summary>
    /// <remarks>The caller must only supply a value whose protection and record ownership are independently established.
    /// Do not log or expose the serialization.</remarks>
    internal string Serialize() => JsonSerializer.Serialize(new
    {
        format = Format,
        version = Version,
        operationId = OperationId,
        originalIssuedAt = OriginalIssuedAt,
        sendWindowStart = SendWindowStart,
        sendCount = SendCount,
        resendNotBefore = ResendNotBefore,
        protectedVerifier = ProtectedVerifier,
    }, JsonSerializerOptions.Web);

    /// <summary>Classify an already supplied value without reading storage, trying legacy formats or verifying a proof.</summary>
    internal static DeliveredCredentialReadShape Read(string? supplied, out DeliveredCredentialRepresentation? value)
    {
        value = null;
        if (supplied is null)
        {
            return DeliveredCredentialReadShape.NullSuppliedValue;
        }
        if (supplied.Length == 0)
        {
            return DeliveredCredentialReadShape.EmptySuppliedValue;
        }

        // The historical delivered-code representation was not this JSON format.
        // Do not decode or convert any non-object legacy value.
        ReadOnlySpan<char> start = supplied.AsSpan().TrimStart();
        if (start.IsEmpty || start[0] != '{')
        {
            return DeliveredCredentialReadShape.LegacyOrUnrecognized;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(supplied);
            Dictionary<string, JsonElement> fields = new(StringComparer.Ordinal);
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (!fields.TryAdd(property.Name, property.Value))
                {
                    return DeliveredCredentialReadShape.Malformed;
                }
            }

            if (!fields.TryGetValue("format", out JsonElement format))
            {
                return DeliveredCredentialReadShape.LegacyOrUnrecognized;
            }
            if (format.ValueKind != JsonValueKind.String || format.GetString() is not string formatName ||
                !WellFormedUtf16(formatName))
            {
                return DeliveredCredentialReadShape.Malformed;
            }
            if (!string.Equals(formatName, Format, StringComparison.Ordinal))
            {
                return DeliveredCredentialReadShape.LegacyOrUnrecognized;
            }
            if (!fields.TryGetValue("version", out JsonElement version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out int versionNumber) || versionNumber <= 0)
            {
                return DeliveredCredentialReadShape.Malformed;
            }
            if (versionNumber != Version)
            {
                // Preserve an unknown version without interpreting its other values.
                return DeliveredCredentialReadShape.UnsupportedVersion;
            }

            if (fields.Count != 8 ||
                !TryText(fields, "operationId", out string? operationId) || operationId is null ||
                !TryUtcInstant(fields, "originalIssuedAt", out DateTimeOffset issuance) ||
                !TryUtcInstant(fields, "sendWindowStart", out DateTimeOffset window) ||
                !fields.TryGetValue("sendCount", out JsonElement count) || count.ValueKind != JsonValueKind.Number ||
                !count.TryGetInt32(out int sendCount) ||
                !TryNullableUtcInstant(fields, "resendNotBefore", out DateTimeOffset? resend) ||
                !fields.TryGetValue("protectedVerifier", out JsonElement verifier) ||
                verifier.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            {
                return DeliveredCredentialReadShape.Malformed;
            }

            string? protectedVerifier = verifier.GetString();
            if (!HasEstablishedMetadata(operationId, issuance, window, sendCount, resend, protectedVerifier) ||
                !HasOpaqueVerifierShape(protectedVerifier))
            {
                return DeliveredCredentialReadShape.Malformed;
            }
            value = new DeliveredCredentialRepresentation(operationId, issuance, window, sendCount, resend, protectedVerifier);
            return protectedVerifier is null
                ? DeliveredCredentialReadShape.KnownNoUsableVerifier
                : DeliveredCredentialReadShape.KnownOpaqueVerifier;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            // Malformed JSON or delayed Unicode decoding must not disclose
            // the supplied record or produce a usable candidate.
            return DeliveredCredentialReadShape.Malformed;
        }
    }

    private static bool TryText(Dictionary<string, JsonElement> fields, string name, out string? text)
    {
        text = null;
        if (!fields.TryGetValue(name, out JsonElement element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }
        text = element.GetString();
        return true;
    }

    private static bool TryUtcInstant(Dictionary<string, JsonElement> fields, string name, out DateTimeOffset instant)
    {
        instant = default;
        if (!fields.TryGetValue(name, out JsonElement element) || element.ValueKind != JsonValueKind.String ||
            element.GetString() is not string text ||
            (!text.EndsWith('Z') && !text.EndsWith("+00:00", StringComparison.Ordinal)))
        {
            // An unspecified timezone must not accidentally acquire the host's local offset.
            return false;
        }
        int suffixLength = text.EndsWith('Z') ? 1 : 6;
        int decimalPoint = text.IndexOf('.');
        if (decimalPoint >= 0 && text.Length - suffixLength - decimalPoint - 1 > 7)
        {
            // System.Text.Json can parse finer precision by discarding digits.
            // Do not silently change the original established instant.
            return false;
        }
        return element.TryGetDateTimeOffset(out instant) && instant.Offset == TimeSpan.Zero;
    }

    private static bool TryNullableUtcInstant(Dictionary<string, JsonElement> fields, string name, out DateTimeOffset? instant)
    {
        instant = null;
        if (!fields.TryGetValue(name, out JsonElement element))
        {
            return false;
        }
        if (element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }
        if (!TryUtcInstant(fields, name, out DateTimeOffset parsed))
        {
            return false;
        }
        instant = parsed;
        return true;
    }

    private static bool HasEstablishedMetadata(string operationId, DateTimeOffset issuance,
        DateTimeOffset window, int sendCount, DateTimeOffset? resendNotBefore, string? protectedVerifier) =>
        !string.IsNullOrWhiteSpace(operationId) && WellFormedUtf16(operationId) &&
        issuance != default && window != default &&
        window <= issuance && issuance - window < TimeSpan.FromHours(1) &&
        sendCount is >= 1 and <= 5 &&
        (resendNotBefore is DateTimeOffset resend ? resend != default && resend >= issuance : protectedVerifier is null);

    // Version 1 retains the existing canonical opaque 64-hex-digit encoding.
    // This is syntactic validation only, not evidence of cryptographic protection.
    internal static bool HasOpaqueVerifierShape(string? value) =>
        value is null || (value.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F'));

    private static bool WellFormedUtf16(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char current = value[i];
            if (char.IsHighSurrogate(current))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[++i]))
                {
                    return false;
                }
            }
            else if (char.IsLowSurrogate(current))
            {
                return false;
            }
        }
        return true;
    }

    public override string ToString() => nameof(DeliveredCredentialRepresentation);
}

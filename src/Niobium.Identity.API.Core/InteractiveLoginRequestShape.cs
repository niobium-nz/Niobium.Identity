using System.Text.Json;

namespace Niobium.Identity.API;

/// <summary>The structure of an already parsed interactive request, not an authentication or delivery outcome.</summary>
internal enum InteractiveLoginRequestShape
{
    Unknown,
    EmailDelivery,
    EmailVerification,
    UsernamePassword,
    UsernameWithAuthenticator,
}

/// <summary>Pure structural validation of the approved interactive JSON contract.</summary>
/// <remarks>No route, headers, domain identities, proof validity, policy, authorization or subsequent effects are
/// validated here. The caller owns its bounded JSON parsing and must separately validate the complete request.</remarks>
internal static class InteractiveLoginRequestShapeValidator
{
    internal static bool TryClassify(JsonElement body, out InteractiveLoginRequestShape shape)
    {
        try
        {
            return TryClassifyParsed(body, out shape);
        }
        catch (InvalidOperationException)
        {
            // JsonDocument can admit an invalid escaped Unicode string which
            // throws only when a property name or string is decoded. Refuse
            // that input with a fixed result, without surfacing its contents.
            shape = InteractiveLoginRequestShape.Unknown;
            return false;
        }
    }

    private static bool TryClassifyParsed(JsonElement body, out InteractiveLoginRequestShape shape)
    {
        shape = InteractiveLoginRequestShape.Unknown;
        if (body.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        JsonElement logins = default;
        foreach (JsonProperty property in body.EnumerateObject())
        {
            if (!property.NameEquals("logins") || logins.ValueKind != JsonValueKind.Undefined ||
                property.Value.ValueKind != JsonValueKind.Array)
            {
                return false;
            }
            logins = property.Value;
        }

        if (logins.ValueKind != JsonValueKind.Array || logins.GetArrayLength() is < 1 or > 2)
        {
            return false;
        }

        // Inspect the complete array. No entry, including a structurally valid delivery request,
        // produces any work on its own.
        EntryKind first = EntryKind.Unknown;
        EntryKind second = EntryKind.Unknown;
        foreach (JsonElement entry in logins.EnumerateArray())
        {
            EntryKind kind = ClassifyEntry(entry);
            if (kind == EntryKind.Unknown)
            {
                return false;
            }
            if (first == EntryKind.Unknown)
            {
                first = kind;
            }
            else
            {
                second = kind;
            }
        }

        shape = (first, second) switch
        {
            (EntryKind.EmailDelivery, EntryKind.Unknown) => InteractiveLoginRequestShape.EmailDelivery,
            (EntryKind.EmailVerification, EntryKind.Unknown) => InteractiveLoginRequestShape.EmailVerification,
            (EntryKind.Username, EntryKind.Unknown) => InteractiveLoginRequestShape.UsernamePassword,
            (EntryKind.Username, EntryKind.Authenticator) or (EntryKind.Authenticator, EntryKind.Username)
                => InteractiveLoginRequestShape.UsernameWithAuthenticator,
            _ => InteractiveLoginRequestShape.Unknown,
        };
        return shape != InteractiveLoginRequestShape.Unknown;
    }

    private static EntryKind ClassifyEntry(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object)
        {
            return EntryKind.Unknown;
        }

        JsonElement kind = default;
        JsonElement identity = default;
        JsonElement credential = default;
        foreach (JsonProperty property in entry.EnumerateObject())
        {
            if (property.NameEquals("loginKind") && kind.ValueKind == JsonValueKind.Undefined &&
                property.Value.ValueKind == JsonValueKind.String)
            {
                kind = property.Value;
            }
            else if (property.NameEquals("identity") && identity.ValueKind == JsonValueKind.Undefined &&
                IsNonblankString(property.Value))
            {
                identity = property.Value;
            }
            else if (property.NameEquals("credential") && credential.ValueKind == JsonValueKind.Undefined &&
                IsNonblankString(property.Value))
            {
                credential = property.Value;
            }
            else
            {
                // Unknown, repeated or explicitly null properties are not omitted properties.
                return EntryKind.Unknown;
            }
        }

        if (kind.ValueKind != JsonValueKind.String)
        {
            return EntryKind.Unknown;
        }

        bool hasIdentity = identity.ValueKind == JsonValueKind.String;
        bool hasCredential = credential.ValueKind == JsonValueKind.String;
        if (kind.ValueEquals("email") && hasIdentity)
        {
            return !hasCredential ? EntryKind.EmailDelivery
                : IsSixAsciiDigits(credential) ? EntryKind.EmailVerification : EntryKind.Unknown;
        }
        if (kind.ValueEquals("username") && hasIdentity && hasCredential)
        {
            return EntryKind.Username;
        }
        if (kind.ValueEquals("authenticator") && !hasIdentity && hasCredential && IsSixAsciiDigits(credential))
        {
            return EntryKind.Authenticator;
        }
        return EntryKind.Unknown;
    }

    private static bool IsNonblankString(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString());

    private static bool IsSixAsciiDigits(JsonElement value) =>
        value.GetString() is { Length: 6 } text && text.All(char.IsAsciiDigit);

    private enum EntryKind
    {
        Unknown,
        EmailDelivery,
        EmailVerification,
        Username,
        Authenticator,
    }
}

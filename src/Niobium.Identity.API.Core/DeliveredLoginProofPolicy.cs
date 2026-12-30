using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;

namespace Niobium.Identity.API;

// The registered challenge path and the shared lifecycle use the same keyed
// verifier. Keep the exact deployed encoding, including the original row spelling.
internal static class DeliveredCodeVerifier
{
    internal static string Protect(byte[] key, DeliveredLoginKey login, Guid operation, string code) =>
        Convert.ToHexString(HMACSHA256.HashData(key,
            Encoding.UTF8.GetBytes($"verify|{login.Partition}|{login.Row}|{operation:N}|{code}")));

    internal static bool Matches(byte[] key, DeliveredLoginKey login, Guid operation, string code, string verifier) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(verifier), Encoding.ASCII.GetBytes(Protect(key, login, operation, code)));
}

/// <summary>Delivered codes only. The lifecycle owns expiry, attempt limits and conditional consumption.</summary>
internal sealed class DeliveredLoginProofPolicy(EmailRegistrationPolicy policy) : IDeliveredLoginProofPolicy
{
    public LoginLifecycleScope ObserveExistingScope(Guid application)
    {
        if (application == Guid.Empty)
            return LoginLifecycleScope.Denied;
        if (policy.KeyFor(application) is not byte[] key)
            return LoginLifecycleScope.Unknown;
        CryptographicOperations.ZeroMemory(key);
        return LoginLifecycleScope.Admitted;
    }

    public LoginLifecyclePermit AcquireIssuancePermit()
    {
        using RateLimitLease? lease = policy.Acquire();
        return lease?.IsAcquired switch
        {
            true => LoginLifecyclePermit.Granted,
            false => LoginLifecyclePermit.Limited,
            null => LoginLifecyclePermit.Unknown,
        };
    }

    public SuppliedDeliveredProof? Establish(DeliveredLoginKey key, DateTimeOffset originalIssuedAt)
    {
        if (originalIssuedAt == default || originalIssuedAt.Offset != TimeSpan.Zero || KeyFor(key) is not byte[] secret)
            return null;
        try
        {
            Guid operation = Guid.NewGuid();
            string code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
            return new(operation.ToString("N"), code, DeliveredCodeVerifier.Protect(secret, key, operation, code));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    public LoginLifecycleProof Check(DeliveredLoginKey key, string operationId, string suppliedCode, string protectedVerifier)
    {
        if (suppliedCode is not { Length: 6 } || !suppliedCode.All(char.IsAsciiDigit)
            || !Guid.TryParseExact(operationId, "N", out Guid operation) || operation == Guid.Empty || operationId != operation.ToString("N")
            || protectedVerifier is null || !DeliveredCredentialRepresentation.HasOpaqueVerifierShape(protectedVerifier)
            || KeyFor(key) is not byte[] secret)
            return LoginLifecycleProof.Unknown;
        try
        {
            return DeliveredCodeVerifier.Matches(secret, key, operation, suppliedCode, protectedVerifier)
                ? LoginLifecycleProof.Match : LoginLifecycleProof.Mismatch;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    // Resolve the app from this exact key for every operation. Never retain
    // a prior scope observation or share an enrollment or password verifier.
    private byte[]? KeyFor(DeliveredLoginKey key) =>
        Login.TryReadPartitionKey(key.Partition, out AuthenticationKind kind, out Guid app)
        && kind is AuthenticationKind.Email or AuthenticationKind.SMS or AuthenticationKind.PhoneCall
        && !string.IsNullOrWhiteSpace(key.Row) && key.Row == Login.BuildRowKey(key.Row) && key.Row.All(char.IsAscii)
            ? policy.KeyFor(app) : null;
}

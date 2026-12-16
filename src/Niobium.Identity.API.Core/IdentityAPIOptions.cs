namespace Niobium.Identity.API
{
    public class IdentityAPIOptions
    {
        public Guid? TenantID { get; set; }

        public Guid? ApplicationID { get; set; }

        /// <summary>Local limit per worker process. Zero disables sign-up.</summary>
        public int SelfRegistrationLimitPerMinute { get; set; }

        /// <summary>Independent random 256-bit key, held in this environment's Key Vault.</summary>
        public string? EmailCodeKey { get; set; }

        /// <summary>Trusted workload clients have the granted operations across all Profile partitions in this environment.</summary>
        public ProfileWorkloadClient[] TrustedProfileClients { get; set; } = [];

        internal bool HasValidProfilePolicy() => TenantID is { } directory && directory != Guid.Empty
            && ApplicationID is { } resource && resource != Guid.Empty
            && TrustedProfileClients is { Length: > 0 }
            && TrustedProfileClients.All(client => client != null && client.ClientId != Guid.Empty
                && (client.CanRead || client.CanWrite)
                && (client.RequiredRole == null || !String.IsNullOrWhiteSpace(client.RequiredRole)))
            && TrustedProfileClients.Select(client => client.ClientId).Distinct().Count() == TrustedProfileClients.Length;
    }

    /// <summary>Authorizes an authenticated service identity for Profile operations.</summary>
    public sealed class ProfileWorkloadClient
    {
        public Guid ClientId { get; set; }
        public bool CanRead { get; set; }
        public bool CanWrite { get; set; }
        public string? RequiredRole { get; set; }
    }

    public enum ProfileOperation
    {
        Read,
        Write,
    }
}

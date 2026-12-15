namespace Niobium.Identity.API
{
    public class IdentityAPIOptions
    {
        public Guid? TenantID { get; set; }

        public Guid? ApplicationID { get; set; }

        /// <summary>Explicit application registrations for public account creation. Empty disables sign-up.</summary>
        public Guid[] SelfRegistrationApps { get; set; } = [];

        /// <summary>Local limit per worker process. Zero disables sign-up.</summary>
        public int SelfRegistrationLimitPerMinute { get; set; }

        /// <summary>Independent random 256-bit key, held in this environment's Key Vault.</summary>
        public string? EmailCodeKey { get; set; }

        /// <summary>Explicit workload grants. An empty collection denies every workload caller.</summary>
        public ProfileWorkloadClient[] ProfileWorkloadClients { get; set; } = [];

        internal bool HasValidProfilePolicy() => TenantID is { } directory && directory != Guid.Empty
            && ApplicationID is { } resource && resource != Guid.Empty
            && ProfileWorkloadClients is { Length: > 0 }
            && ProfileWorkloadClients.All(client => client != null && client.ClientId != Guid.Empty
                && client.ProfileTenants is { Length: > 0 }
                && client.ProfileTenants.All(tenant => tenant != Guid.Empty)
                && (client.CanRead || client.CanWrite)
                && (client.RequiredRole == null || !String.IsNullOrWhiteSpace(client.RequiredRole)))
            && ProfileWorkloadClients.SelectMany(client => client.ProfileTenants.Select(app => (client.ClientId, app)))
                .GroupBy(pair => pair).All(group => group.Count() == 1);
    }

    /// <summary>Authorizes a service identity for specific Profile partitions and operations.</summary>
    public sealed class ProfileWorkloadClient
    {
        public Guid ClientId { get; set; }
        public Guid[] ProfileTenants { get; set; } = [];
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

namespace Niobium.Identity.API
{
    public class IdentityAPIOptions
    {
        public Guid? TenantID { get; set; }

        public Guid? ApplicationID { get; set; }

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
            && ProfileWorkloadClients.Select(client => client.ClientId).Distinct().Count() == ProfileWorkloadClients.Length;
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

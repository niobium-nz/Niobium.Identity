using System.Diagnostics.CodeAnalysis;

namespace Niobium.Identity.API
{
#pragma warning disable CS8618
    [method: SetsRequiredMembers]
    internal class User() : ITrackable
    {
        [EntityKey(EntityKeyKind.PartitionKey)]
        public required string Prefix { get; set; }

        [EntityKey(EntityKeyKind.RowKey)]
        public required Guid ID { get; set; }

        [EntityKey(EntityKeyKind.Timestamp)]
        public DateTimeOffset? Timestamp { get; set; }

        [EntityKey(EntityKeyKind.ETag)]
        public string? ETag { get; set; }

        public Guid? RegistrationID { get; set; }

        public DateTimeOffset? Created { get; set; }

        // The shared Table mapper assigns only returned properties. Preserve
        // the public Boolean and its write default while distinguishing a
        // missing activation field from an explicit enabled account on read.
        private bool? disabled;
        public bool Disabled { get => disabled.GetValueOrDefault(); set => disabled = value; }
        internal bool HasDisabledValue => disabled.HasValue;

        public string? FirstIP { get; set; }

        public string? LastIP { get; set; }

        public static string BuildPartitionKey(Guid userID) => userID.ToString()[..8];

        public static string BuildRowKey(Guid userID) => userID.ToString();
    }
#pragma warning restore CS8618
}

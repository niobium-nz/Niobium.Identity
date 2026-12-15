using Microsoft.Extensions.Logging;
using Niobium.Database.StorageTable;
using ProfileRow = System.Collections.Generic.Dictionary<string, object>;

namespace Niobium.Identity.API
{
    public sealed class ProfileRepository : CloudTableRepository<ProfileRow>
    {
        public ProfileRepository(IAzureTableClientFactory factory, ILogger<CloudTableRepository<ProfileRow>> logger)
            : base(factory, logger)
        {
            TableName = nameof(Niobium.Platform.Identity.Profile);
        }

        public async Task<ProfileRow?> FindAsync(Guid appId, Guid profileId, CancellationToken cancellationToken)
        {
            // GetEntityIfExists treats both TableNotFound and EntityNotFound as null.
            // Only a successful, empty query for this exact key establishes a missing profile.
            // The 5.0.0 adapter extracts the partition for a scoped credential through the final quote.
            string filter = $"RowKey eq '{profileId:D}' and PartitionKey eq '{appId:D}'";
            await foreach (ProfileRow row in QueryAsync(filter, cancellationToken: cancellationToken))
                return row;
            return null;
        }
    }
}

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
            string filter = $"PartitionKey eq '{appId:D}' and RowKey eq '{profileId:D}'";
            await foreach (ProfileRow row in QueryAsync(filter, cancellationToken: cancellationToken))
                return row;
            return null;
        }
    }
}

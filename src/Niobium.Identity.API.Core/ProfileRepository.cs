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
    }
}

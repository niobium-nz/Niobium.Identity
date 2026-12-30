using Niobium.Platform.Identity;

namespace Niobium.Identity.API
{
    internal class AuthenticationDomain(
        Lazy<IRepository<User>> repository,
        IEnumerable<IDomainEventHandler<IDomain<User>>> eventHandlers,
        Lazy<ITokenBuilder> tokenBuilder)
        : GenericDomain<User>(repository, eventHandlers)
    {
        public async Task<string> IssueTokenAsync(Guid appID, CancellationToken cancellationToken = default)
        {
            User entity = await this.GetEntityAsync(cancellationToken) ?? throw new ApplicationException(Niobium.InternalError.NotFound);
            return entity.Disabled
                ? throw new ApplicationException(Niobium.InternalError.Locked)
                : await tokenBuilder.Value.BuildAsync(appID, entity.ID.ToKey(), audience: appID.ToString());
        }

        public async Task<bool> AuditAsync(string clientIP, CancellationToken cancellationToken = default)
        {
            User entity = await this.GetEntityAsync(cancellationToken);
            entity.LastIP = clientIP;
            // The collection overload exposes the actual mapped acknowledgement
            // while retaining the shared domain's conditional update and events.
            User[] updated = [.. await this.SaveAsync([entity], cancellationToken: cancellationToken)];
            cancellationToken.ThrowIfCancellationRequested();
            return updated is [User saved] && saved.Prefix == PartitionKey && User.BuildRowKey(saved.ID) == RowKey &&
                saved.HasDisabledValue && !saved.Disabled && saved.LastIP == clientIP;
        }
    }
}

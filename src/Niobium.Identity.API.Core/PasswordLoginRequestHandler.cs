using System.Security.Cryptography;
using System.Text;

namespace Niobium.Identity.API
{
    internal class PasswordLoginRequestHandler(Lazy<IRepository<Login>> repository, IConfigurationProvider configuration) : ILoginRequestHandler
    {
        public const string PASSWORD_LOGIN_CREDENTIAL_PREFIX = "PIN:";
        public const string SETTING_PASSWORD_HASH_KEY = "PASSWORD_HASH_KEY";

        public bool CanHandle(string scheme, string identity, string? credential)
            => String.Equals(scheme, AuthenticationScheme.BasicLoginScheme, StringComparison.OrdinalIgnoreCase)
                && TryParseCredential(credential, out _)
                && IdentityHelper.TryParseAppAndUserName(identity, out _, out _);

        public async Task<LoginResult> HandleAsync(string scheme, string identity, string? credential, string? clientIP)
        {
            if (!this.CanHandle(scheme, identity, credential))
            {
                throw new ApplicationException(Niobium.InternalError.BadRequest);
            }

            if (!IdentityHelper.TryParseAppAndUserName(identity, out Guid app, out string? username)
                || !TryParseCredential(credential, out string? password))
            {
                throw new ApplicationException(Niobium.InternalError.BadRequest);
            }

            Login? login = await MatchAsync(app, username, password, CancellationToken.None);
            return login == null
                ? throw new ApplicationException(Niobium.InternalError.AuthenticationRequired)
                : new() { User = login.User, App = app };
        }

        // Both transports supply the password exactly once. Only the legacy
        // Basic parser strips the PIN prefix. The stored verifier stays unchanged.
        internal async Task<Login?> MatchAsync(Guid app, string username, string password, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? key = await configuration.GetSettingAsStringAsync(SETTING_PASSWORD_HASH_KEY);
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(key))
                throw new InvalidOperationException("Password verification is not configured.");
            string hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(password)).ToHex();
            Login? login = await repository.Value.RetrieveAsync(Login.BuildPartitionKey(AuthenticationKind.Username, app.ToKey()),
                Login.BuildRowKey(username), cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return login?.Credentials is string stored && stored.Length == hash.Length &&
                CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(stored), Encoding.UTF8.GetBytes(hash))
                ? login : null;
        }

        private static bool TryParseCredential(string? credential, out string password)
        {
            password = String.Empty;

            if (String.IsNullOrWhiteSpace(credential))
            {
                return false;
            }

            if (!credential.StartsWith(PASSWORD_LOGIN_CREDENTIAL_PREFIX, StringComparison.Ordinal))
            {
                return false;
            }

            password = credential[PASSWORD_LOGIN_CREDENTIAL_PREFIX.Length..];
            return !String.IsNullOrEmpty(password);
        }
    }
}

using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Niobium.Identity.API
{
#pragma warning disable CS8618
    [method: SetsRequiredMembers]
    internal partial class Login() : ITrackable
    {
        [EntityKey(EntityKeyKind.PartitionKey)]
        public required string PartitionKey { get; set; }

        [EntityKey(EntityKeyKind.RowKey)]
        public required string RowKey { get; set; }

        [EntityKey(EntityKeyKind.Timestamp)]
        public DateTimeOffset? Timestamp { get; set; }

        [EntityKey(EntityKeyKind.ETag)]
        public string? ETag { get; set; }

        public bool RegistrationPending { get; set; }

        public Guid? RegistrationID { get; set; }

        public DateTimeOffset? Created { get; set; }

        public string? Credentials { get; set; }

        public Guid User { get; set; }

        public static string BuildPartitionKey(AuthenticationKind kind) => BuildPartitionKey((int)kind);

        public static string BuildPartitionKey(int kind) => BuildPartitionKey(kind, default);

        public static string BuildPartitionKey(AuthenticationKind kind, string app) => BuildPartitionKey((int)kind, app);

        public static string BuildPartitionKey(int kind, string? app)
        {
            app ??= String.Empty;
            return $"{kind}|{app.Trim()}";
        }

        internal static bool TryReadPartitionKey(string? partition, out AuthenticationKind kind, out Guid application)
        {
            kind = AuthenticationKind.Unknown;
            application = default;
            ReadOnlySpan<char> value = partition;
            int separator = value.IndexOf('|');
            if (separator <= 0 || !int.TryParse(value[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                || !Guid.TryParse(value[(separator + 1)..], out Guid app) || app == Guid.Empty
                || partition != BuildPartitionKey(number, app.ToKey()))
                return false;
            kind = (AuthenticationKind)number;
            application = app;
            return true;
        }

        public static string BuildRowKey(string identity) => identity is null ? throw new ArgumentNullException(nameof(identity)) : identity.Trim();

        // Offline inspection only. The original writer appended a round-trip UTC
        // timestamp. Return only that instant, never the old code or a verifier.
        internal static DateTimeOffset? OriginalEmailIssuance(string? stored)
        {
            int separator = IdentityHelper.TOTPCredentialPrefix.Length + IdentityHelper.TOTPCredentialSplit.Length + IdentityHelper.TOTPLength;
            if (stored is null || stored.Length <= separator || stored[separator] != '@' ||
                !IdentityHelper.TryParseTOTP(stored[..separator], out var digits) || !digits.All(char.IsAsciiDigit))
                return null;

            var timestamp = stored.AsSpan(separator + 1);
            return DateTimeOffset.TryParseExact(timestamp, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var issued) &&
                issued != default && issued.Offset == TimeSpan.Zero &&
                timestamp.SequenceEqual(issued.ToString("O", CultureInfo.InvariantCulture)) ? issued : null;
        }

        public string GetIdentity() => this.RowKey.Trim();

        public AuthenticationKind GetKind() => (AuthenticationKind)Int32.Parse(this.PartitionKey.Split('|')[0], CultureInfo.InvariantCulture);

        public bool IsKindOf(AuthenticationKind type) => this.IsKindOf((int)type);

        public bool IsKindOf(int type) => this.GetKind() == (AuthenticationKind)type;
    }
#pragma warning restore CS8618
}

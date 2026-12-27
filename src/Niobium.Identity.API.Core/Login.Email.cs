using System.Globalization;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;

namespace Niobium.Identity.API;

/// <summary>A pending email login holds no authenticated user until the first valid code is consumed.</summary>
internal partial class Login
{
    /// <summary>Populated only by the isolated TEST storage authority for inspection, never used for verification.</summary>
    public string TestEmailCode { get; set; } = String.Empty;
    public Guid Challenge { get; set; }
    public string Proof { get; set; } = String.Empty;
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset? WindowStart { get; set; }
    public int Sends { get; set; }
    public bool EmailChallengeConsumed { get; set; }
    public int AttemptsLeft { get; set; }

    internal static string? NormalizeEmail(string? value)
    {
        // NotifyCommand.Destination supports up to 50 characters. Reject display names,
        // unusable Table keys and delimiters from the existing Basic identity envelope.
        if (value is not { Length: >= 3 and <= 50 }
            || value.Any(c => !Char.IsAscii(c) || Char.IsWhiteSpace(c) || Char.IsControl(c)
                || c is '|' or ':' or '#' or '/' or '\\' or '?' or '"' or '<' or '>')
            || !MailAddress.TryCreate(value, out MailAddress? mail) || mail.Address != value
            || !mail.Host.Contains('.') || mail.Host.EndsWith('.') || mail.User.Contains("..", StringComparison.Ordinal))
            return null;
        return mail.User + "@" + mail.Host.ToLowerInvariant();
    }

    private const string SyntheticPrefix = "synthetic|";

    // The literal separator cannot be present in a normalized email. A reader of
    // this reserved TEST range must never see ordinary emails sharing a prefix.
    internal static string BuildEmailRowKey(string mailbox, bool inspectInTest)
    {
        const string domain = "@test.invalid";
        const int tagLength = 4;
        bool synthetic = inspectInTest && mailbox.Length == tagLength + 32 + domain.Length
            && mailbox.EndsWith(domain, StringComparison.Ordinal)
            && mailbox[..3].All(Char.IsAsciiLetterLower) && mailbox[3] == '-'
            && mailbox.Substring(tagLength, 32).All(Char.IsAsciiHexDigitLower);
        return BuildRowKey(synthetic ? SyntheticPrefix + mailbox : mailbox);
    }

    // Before email registration the key preserved the submitted domain's casing.
    // Reserved TEST addresses must always stay in their isolated key range.
    internal static string? OriginalEmailRowKey(string? submitted, string normalizedRow)
    {
        if (submitted == null || normalizedRow.StartsWith(SyntheticPrefix, StringComparison.Ordinal))
            return null;
        string original = BuildRowKey(submitted);
        return original == normalizedRow ? null : original;
    }

    private static string Digest(byte[] key, string value) =>
        Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(value)));

    internal string? Issue(byte[] key, DateTimeOffset now, bool inspectInTest)
    {
        if (!EmailChallengeConsumed && SentAt > now.AddMinutes(-1))
            return null;
        if (WindowStart == null || WindowStart <= now.AddHours(-1))
        {
            WindowStart = now;
            Sends = 0;
        }
        if (Sends >= 5)
            return null;

        Sends++;
        SentAt = now;
        EmailChallengeConsumed = false;
        Challenge = Guid.NewGuid();
        AttemptsLeft = 5;
        string code = RandomNumberGenerator.GetInt32(100000000).ToString("D8", CultureInfo.InvariantCulture);
        TestEmailCode = inspectInTest ? code : String.Empty;
        Proof = CodeDigest(key, code);
        return code;
    }

    private string CodeDigest(byte[] key, string code) =>
        Digest(key, $"verify|{PartitionKey}|{RowKey}|{Challenge:N}|{code}");

    internal bool IsActive(Guid challenge, DateTimeOffset now) => challenge != Guid.Empty
        && Challenge == challenge && AttemptsLeft is > 0 and <= 5
        && SentAt <= now && SentAt > now.AddMinutes(-10) && Proof.Length == 64;

    internal bool TryConsume(byte[] key, string code)
    {
        bool matches = CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(Proof), Encoding.ASCII.GetBytes(CodeDigest(key, code)));
        EmailChallengeConsumed = matches;
        AttemptsLeft = matches ? 0 : AttemptsLeft - 1;
        if (AttemptsLeft == 0)
        {
            TestEmailCode = String.Empty;
            Proof = String.Empty;
        }
        if (matches && RegistrationPending && RegistrationID.HasValue && User == Guid.Empty)
            User = Guid.NewGuid();
        return matches;
    }
}

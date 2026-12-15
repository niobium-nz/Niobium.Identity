namespace Niobium.Identity.API;

/// <summary>Accept a single verified email challenge through the existing signed assertion endpoint.</summary>
internal sealed class EmailLoginRequestHandler(IEmailRegistration registration) : ILoginRequestHandler
{
    public bool CanHandle(string scheme, string identity, string? credential) =>
        String.Equals(scheme, AuthenticationScheme.BasicLoginScheme, StringComparison.OrdinalIgnoreCase)
        && IdentityHelper.TryParseAppAndUserName(identity, out Guid app, out string? address)
        && app != Guid.Empty && Login.NormalizeEmail(address) != null
        && Parse(credential, out _, out _);

    public async Task<LoginResult> HandleAsync(string scheme, string identity, string? credential, string? clientIP)
    {
        if (!CanHandle(scheme, identity, credential)
            || !IdentityHelper.TryParseAppAndUserName(identity, out Guid app, out string? address)
            || !Parse(credential, out Guid challenge, out string code))
            throw new ApplicationException(Niobium.InternalError.BadRequest);

        Guid? user = await registration.VerifyAsync(app, address, challenge, code, CancellationToken.None);
        return user is Guid id && id != Guid.Empty
            ? new LoginResult { App = app, User = id }
            : throw new ApplicationException(Niobium.InternalError.AuthenticationRequired);
    }

    private static bool Parse(string? value, out Guid id, out string code)
    {
        id = Guid.Empty;
        code = String.Empty;
        if (value is not { Length: 47 } || !value.StartsWith("EMAIL:", StringComparison.Ordinal)
            || value[38] != ':' || !Guid.TryParseExact(value.AsSpan(6, 32), "N", out id) || id == Guid.Empty)
            return false;
        code = value[39..];
        return code.All(Char.IsAsciiDigit);
    }
}

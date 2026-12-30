# Identity-only signing input preflight. Reads the candidate runner's
# configuration in-process and returns silently on success. No provider
# operations, credential files or secret-value output.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory)][string[]]$SettingNames
)
$ErrorActionPreference = 'Stop'
$prefix = 'APPSETTING_KV_'

# The direct signing configuration must be usable before this hook's
# resource lookup or managed vault write. The workflow's Azure login
# precedes invocation of this validation hook.
# TEST supplies an unencrypted PKCS#8 private key and public key through the
# generic writer; PROD supplies an encrypted PKCS#8 private key and passcode
# while its public key remains an ordinary setting.
$publicName = 'IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY'
$privateName = 'IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEY'
$passcodeName = 'IDENTITYSERVICEOPTIONS__IDTOKENPRIVATEKEYPASSCODE'
# The shared builder selects symmetric signing ahead of RSA when that
# setting has a value. The RSA-only deployment intentionally supplies none.
$symmetricName = 'IDENTITYSERVICEOPTIONS__ACCESSTOKENSECRET'
if ($SettingNames -contains "APPSETTING_$symmetricName" -or
    $SettingNames -contains "$prefix$symmetricName") {
    throw 'Invalid Identity signing configuration.'
}
if ($Stage -ceq 'test') {
    $publicInput = "$prefix$publicName"
    $encrypted = $false
    # A second ordinary passcode setting would select incompatible import
    # behavior even if the required unencrypted private key is correct.
    if ($settingNames -contains "APPSETTING_$passcodeName") {
        throw 'Invalid Identity signing configuration.'
    }
}
elseif ($Stage -ceq 'prod') {
    $publicInput = "APPSETTING_$publicName"
    $encrypted = $true
}
else {
    throw 'Invalid Identity signing configuration.'
}
$publicAliases = @($settingNames | Where-Object { $_ -eq $publicInput })
if ($publicAliases.Count -ne 1 -or $publicAliases[0] -cne $publicInput) {
    throw 'Invalid Identity signing configuration.'
}

# Pass strings to built-in .NET APIs in-process. Compile only this fixed
# helper (never values); do not pass credentials to external commands,
# create credential files, or emit exception text or key material.
try {
    # Hosted hooks use fresh PowerShell processes. Do not trust a helper
    # already loaded by a different caller.
    if ('IdentitySigningInputPreflight' -as [type]) {
        throw 'Identity signing configuration validation unavailable.'
    }
    Add-Type -ErrorAction Stop -TypeDefinition @'
using System;
using System.Security.Cryptography;

public static class IdentitySigningInputPreflight
{
    // Require exactly one PEM block of the intended type, allowing only
    // surrounding whitespace. In particular a direct public setting
    // cannot carry a private key.
    private static bool IsSinglePem(string text, string label)
    {
        if (String.IsNullOrWhiteSpace(text))
            return false;
        string trimmed = text.Trim();
        string begin = "-----BEGIN " + label + "-----";
        string end = "-----END " + label + "-----";
        if (trimmed.Length <= begin.Length + end.Length ||
            !trimmed.StartsWith(begin, StringComparison.Ordinal) ||
            !trimmed.EndsWith(end, StringComparison.Ordinal))
            return false;
        // The runtime accepts compact as well as multiline PEM. Check only
        // the exact boundaries and that there is one base64 body, then let
        // its own unmodified .NET PEM import validate the encoding/format.
        // A further PEM delimiter, another object or arbitrary text cannot
        // be hidden in that body.
        bool hasBody = false;
        for (int i = begin.Length; i < trimmed.Length - end.Length; i++)
        {
            char c = trimmed[i];
            if (Char.IsWhiteSpace(c))
                continue;
            if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
                  (c >= '0' && c <= '9') || c == '+' || c == '/' || c == '='))
                return false;
            hasBody = true;
        }
        return hasBody;
    }

    public static bool Match(string publicPem, string privatePem, string passcode, bool encrypted)
    {
        if (!IsSinglePem(publicPem, "PUBLIC KEY") ||
            !IsSinglePem(privatePem, encrypted ? "ENCRYPTED PRIVATE KEY" : "PRIVATE KEY") ||
            (encrypted ? String.IsNullOrWhiteSpace(passcode) : !String.IsNullOrEmpty(passcode)))
            return false;
        try
        {
            using (RSA signer = RSA.Create())
            using (RSA verifier = RSA.Create())
            {
                verifier.ImportFromPem(publicPem);
                if (encrypted)
                    signer.ImportFromEncryptedPem(privatePem, passcode);
                else
                    signer.ImportFromPem(privatePem);
                return MatchingPublicComponents(signer, verifier);
            }
        }
        catch (ArgumentException) { return false; }
        catch (CryptographicException) { return false; }
    }

    // Compare only the canonical public components; never export imported
    // private material. The shared RS256 runtime requires >=2048-bit RSA.
    private static bool MatchingPublicComponents(RSA first, RSA second) =>
        first.KeySize >= 2048 && second.KeySize >= 2048 &&
        CryptographicOperations.FixedTimeEquals(
            first.ExportSubjectPublicKeyInfo(), second.ExportSubjectPublicKeyInfo());

    public static bool MatchPublicKeys(string expectedPem, string observedPem)
    {
        if (!IsSinglePem(expectedPem, "PUBLIC KEY") || !IsSinglePem(observedPem, "PUBLIC KEY"))
            return false;
        try
        {
            using (RSA expected = RSA.Create())
            using (RSA observed = RSA.Create())
            {
                expected.ImportFromPem(expectedPem);
                observed.ImportFromPem(observedPem);
                return MatchingPublicComponents(expected, observed);
            }
        }
        catch (ArgumentException) { return false; }
        catch (CryptographicException) { return false; }
    }
}
'@
    $passcode = if ($encrypted) { [Environment]::GetEnvironmentVariable("$prefix$passcodeName") } else { '' }
    $matchingSigningInputs = [IdentitySigningInputPreflight]::Match(
        [Environment]::GetEnvironmentVariable($publicInput),
        [Environment]::GetEnvironmentVariable("$prefix$privateName"),
        $passcode,
        $encrypted)
}
catch {
    throw 'Identity signing configuration validation unavailable.'
}
finally {
    $passcode = $null
}
if (-not $matchingSigningInputs) {
    throw 'Invalid Identity signing configuration.'
}

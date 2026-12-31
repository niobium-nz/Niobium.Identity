# Identity-only compatibility check of the existing sanitized settings snapshot.
# No provider calls or key output. The sole value-shaped field allowed in the
# public projection is a bounded public-verifier PEM candidate, never a private
# or password setting; compare it in process to the intended direct input.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory)][System.Collections.IDictionary]$Bindings
)
$ErrorActionPreference = 'Stop'
$publicName = 'IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY'
$symmetricName = 'IDENTITYSERVICEOPTIONS__ACCESSTOKENSECRET'
if ($Stage -cnotin 'test', 'prod') {
    throw 'Invalid deployed Identity signing bindings.'
}
foreach ($name in $Bindings.names) {
    if ($name -isnot [string] -or $symmetricName -eq $name.Replace(':', '__')) {
        throw 'Invalid deployed Identity signing bindings.'
    }
}

$aliases = @($Bindings.names | Where-Object { $_.Replace(':', '__') -eq $publicName })
if ($aliases.Count -ne 1 -or $aliases[0] -cne $publicName -or
    $Bindings.identityPublicKeys -isnot [array] -or
    $Bindings.identityPublicKeys.Count -ne 1 -or
    $Bindings.identityPublicKeys[0] -isnot [string] -or
    $Bindings.identityPublicKeys[0].Length -gt 16384) {
    throw 'Invalid deployed Identity signing bindings.'
}
# The input preflight already validated the intended pair and loaded
# this fixed public comparison helper. No raw PEM goes into a query,
# command argument, file or log.
try {
    $matching = [IdentitySigningInputPreflight]::MatchPublicKeys(
        [Environment]::GetEnvironmentVariable("APPSETTING_$publicName"),
        $Bindings.identityPublicKeys[0])
}
catch {
    throw 'Deployed Identity signing binding verification unavailable.'
}
if (-not $matching) {
    throw 'Invalid deployed Identity signing bindings.'
}

[CmdletBinding(DefaultParameterSetName = 'Provisioned')]
param(
    [Parameter(ParameterSetName = 'Validation')][switch]$ValidateOnly,
    [Parameter(ParameterSetName = 'Existing')][switch]$Existing
)

$ErrorActionPreference = 'Stop'
$prefix = 'APPSETTING_KV_'
$map = Get-Content -Raw "$PSScriptRoot/../../config/identity-profile-environments.json" | ConvertFrom-Json -AsHashtable
$row = $map[[string]$env:AZURE_ENV_NAME]
$subscription = $env:AZURE_SUBSCRIPTION_ID
if (-not $row -or $env:AZURE_RESOURCE_GROUP -ne $row.resourceGroup -or
    $env:CUSTOM_DOMAIN_NAME -ne $row.publicHost -or
    $subscription -notmatch '^[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$') {
    throw 'Invalid deployment binding for Key Vault synchronization.'
}

# Validate the entire runner projection before provisioning or any write.
$settingNames = @(Get-ChildItem Env: | Where-Object Name -like 'APPSETTING_*' |
    ForEach-Object { $_.Name.Replace(':', '__') })
$variables = @($settingNames | Where-Object { $_ -like "$prefix*" })
if ($row.vaultSettings -isnot [array] -or $variables.Count -ne $row.vaultSettings.Count) {
    throw 'The projected vault setting set differs from the reviewed deployment.'
}
foreach ($name in $row.vaultSettings) {
    $value = [Environment]::GetEnvironmentVariable("$prefix$name")
    if ($name -cnotmatch '^[A-Z0-9_]+$' -or [string]::IsNullOrWhiteSpace($value) -or
        $value.TrimStart().StartsWith('@Microsoft.KeyVault(', [StringComparison]::OrdinalIgnoreCase) -or
        $settingNames -contains "APPSETTING_$name") {
        throw "Missing, ambiguous or invalid deployment input for '$name'."
    }
}
# Match the existing delivered-code option contract before any resource
# access. Do not log the value or pass it to another process.
$totpName = 'IDENTITYAPIOPTIONS__TOTPKEY'
$previousTotpName = 'IDENTITYAPIOPTIONS__EMAILCODEKEY'
$totp = [Environment]::GetEnvironmentVariable("$prefix$totpName")
if ($row.vaultSettings -cnotcontains $totpName -or $settingNames -contains "APPSETTING_$previousTotpName" -or
    $settingNames -contains "$prefix$previousTotpName" -or $null -eq $totp -or $totp.Length -ne 44) {
    throw 'Invalid delivered-code configuration.'
}
$decoded = $null
try {
    # FromBase64String uses a managed array; no Span interop is needed in PowerShell.
    $decoded = [Convert]::FromBase64String($totp)
    if ($decoded.Length -ne 32 -or [Convert]::ToBase64String($decoded) -cne $totp -or
        @($decoded | Sort-Object -Unique).Count -lt 2) {
        throw 'Invalid delivered-code configuration.'
    }
} catch {
    throw 'Invalid delivered-code configuration.'
} finally {
    if ($null -ne $decoded) { [Array]::Clear($decoded, 0, $decoded.Length) }
    $totp = $null
}
$vault = "https://$($row.keyVault).vault.azure.net/secrets"
function Get-SettingReference($name) {
    return "@Microsoft.KeyVault(SecretUri=$vault/$($name.Replace('_', '-'))/)"
}

# Check existing references through the same path without transferring write ownership.
$requiredNames = $row.vaultSettings + $row.referenceOnlySettings
if ($row.referenceOnlySettings -isnot [array] -or -not $requiredNames.Count -or
    @($requiredNames | Sort-Object -Unique).Count -ne $requiredNames.Count) {
    throw 'Invalid deployment reference set.'
}
foreach ($name in $row.referenceOnlySettings) {
    $aliases = @($settingNames | Where-Object { $_ -eq "APPSETTING_$name" })
    if ($name -cnotmatch '^[A-Z0-9_]+$' -or $aliases.Count -ne 1 -or
        [Environment]::GetEnvironmentVariable("APPSETTING_$name") -cne (Get-SettingReference $name)) {
        throw "Missing, ambiguous or invalid reference for '$name'."
    }
}
# The Identity-specific direct signing inputs must be usable and matching
# before either validation-only success or the generic synchronization.
& "$PSScriptRoot/AssertIdentitySigningInputs.ps1" -Stage $env:AZURE_ENV_NAME -SettingNames $settingNames
if ($ValidateOnly) { return }

# A skipped run has no fresh Bicep outputs. Use only its reviewed tier and
# subscription, and require the actual site and vault to match before writing.
if (-not $Existing -and ($env:functionAppName -ne $row.functionApp -or $env:keyVaultName -ne $row.keyVault)) {
    throw 'The provisioning outputs do not match the selected site and vault.'
}

function Resolve-DeploymentResource($name, $type, $api) {
    $id = az resource show --subscription $subscription --resource-group $row.resourceGroup --name $name `
        --resource-type $type --api-version $api --query id --only-show-errors --output tsv 2>$null
    $expectedId = "/subscriptions/$subscription/resourceGroups/$($row.resourceGroup)/providers/$type/$name"
    if ($LASTEXITCODE -ne 0 -or "$id" -ne $expectedId) {
        throw 'Cannot verify the selected deployment resource.'
    }
    return $expectedId
}

$siteId = Resolve-DeploymentResource $row.functionApp 'Microsoft.Web/sites' '2024-11-01'
$null = Resolve-DeploymentResource $row.keyVault 'Microsoft.KeyVault/vaults' '2023-07-01'
$references = "https://management.azure.com$siteId/config/configreferences/appsettings"

# Match references and detect .NET aliases from the same snapshot, as in the
# Table readback. Names only for all ordinary/managed settings except the
# narrowly filtered, bounded PROD ordinary public verifier. It is captured
# in this process for compatibility; no actual PEM is embedded in the query.
# A numeric total also counts rows whose null/missing names are omitted by
# JMESPath's name projection. The bounded counts must agree before writes.
$conditions = foreach ($name in $requiredNames) {
    $reference = Get-SettingReference $name
    "(name=='$name' && value=='$reference')"
}
$projection = ''
$bindingFields = @('total', 'names', 'matched')
if ($env:AZURE_ENV_NAME -ceq 'prod') {
    $bindingFields += 'identityPublicKeys'
    $projection = @'
, identityPublicKeys:[?name=='IDENTITYSERVICEOPTIONS__IDTOKENPUBLICKEY' && type(value)=='string' && length(value)<=`16384` && contains(value,'-----BEGIN PUBLIC KEY-----') && contains(value,'-----END PUBLIC KEY-----') && !contains(value,'PRIVATE KEY')].value
'@
}
$query = "{total:length(@), names:[].name, matched:[?$($conditions -join ' || ')].name$projection}"
$bindingsJson = az functionapp config appsettings list --subscription $subscription `
    --resource-group $row.resourceGroup --name $row.functionApp --only-show-errors --output json `
    --query $query 2>$null
if ($LASTEXITCODE -ne 0) { throw 'Cannot verify deployed app settings.' }
try {
    $bindings = $bindingsJson | ConvertFrom-Json -AsHashtable -NoEnumerate
}
catch { throw 'Invalid deployed app setting metadata.' }
finally { $bindingsJson = $null }
if ($bindings -isnot [System.Collections.IDictionary] -or
    $bindings.names -isnot [array] -or $bindings.matched -isnot [array] -or
    $bindings.matched.Count -ne $requiredNames.Count -or
    ($bindings.total -isnot [int] -and $bindings.total -isnot [long]) -or
    $bindings.total -lt 1 -or $bindings.total -gt 4096 -or
    $bindings.total -ne $bindings.names.Count) {
    throw 'Invalid or incomplete deployed references. Reconcile before publishing.'
}
$observedBindingFields = @($bindings.GetEnumerator() | ForEach-Object { $_.Key })
if ($observedBindingFields.Count -ne $bindingFields.Count) {
    throw 'Invalid deployed app setting metadata.'
}
foreach ($field in $bindingFields) {
    if ($observedBindingFields -cnotcontains $field) {
        throw 'Invalid deployed app setting metadata.'
    }
}
foreach ($name in ($bindings.names + $bindings.matched)) {
    if ($name -isnot [string] -or [string]::IsNullOrWhiteSpace($name)) {
        throw 'Invalid deployed app setting metadata.'
    }
}
# The compatible deployed readers reject conflicting aliases. Never start
# any write when the old Function binding still exists, even if a current
# name is also present. No old vault value or application record is read.
if (@($bindings.names | Where-Object { $_.Replace(':', '__') -ieq $previousTotpName }).Count -ne 0) {
    throw 'The legacy delivered-code setting is still present. Reconcile before publishing.'
}
foreach ($name in $requiredNames) {
    $aliases = @($bindings.names | Where-Object { $_.Replace(':', '__') -eq $name })
    if ($aliases.Count -ne 1 -or $aliases[0] -cne $name -or $bindings.matched -cnotcontains $name) {
        throw "Missing, ambiguous or incorrect reference for '$name'. Reconcile before publishing."
    }
}

# Validate effective signing-mode bindings before the first managed write
# on both provisioned and existing-resource paths. The same settings snapshot
# is used; this does not establish independently deployed consumer trust.
try {
    & "$PSScriptRoot/AssertIdentitySigningBindings.ps1" -Stage $env:AZURE_ENV_NAME -Bindings $bindings
}
finally {
    if ($env:AZURE_ENV_NAME -ceq 'prod') {
        [void]$bindings.Remove('identityPublicKeys')
    }
}

$versions = @{}
foreach ($name in $row.vaultSettings) {
    $secretUri = "$vault/$($name.Replace('_', '-'))"
    # Pass the JSON body on standard input. A raw CLI --value argument can
    # expose the value to process listings or reinterpret leading @ characters.
    $body = @{value = [Environment]::GetEnvironmentVariable("$prefix$name")} | ConvertTo-Json -Compress
    $id = $body | az rest --method put --uri "${secretUri}?api-version=7.4" --resource https://vault.azure.net `
        --body '@-' --headers 'Content-Type=application/json' --query id --output tsv --only-show-errors 2>$null
    if ($LASTEXITCODE -ne 0 -or "$id" -notmatch "^$([regex]::Escape($secretUri))/([0-9a-f]{32})$") {
        throw "Failed to confirm the vault write for '$name'. Reconcile the entire set before retrying."
    }
    $versions[$name] = $Matches[1]
}

az rest --method post --uri "$references/refresh?api-version=2022-03-01" --only-show-errors --output none 2>$null
if ($LASTEXITCODE -ne 0) {
    throw 'Failed to refresh Function App Key Vault references.'
}

# App Service can resolve a versionless binding without reporting activeVersion.
# Compare the PUT receipt with vault metadata only. CLI list-versions follows
# continuation pages and does not return secret values. Never assume list order.
function Confirm-LatestReceipt($name) {
    $secret = $name.Replace('_', '-')
    $metadata = az keyvault secret list-versions --subscription $subscription --vault-name $row.keyVault `
        --name $secret --query "[].{id:id,created:attributes.created,enabled:attributes.enabled}" `
        --output json --only-show-errors 2>$null
    if ($LASTEXITCODE -ne 0) { throw "Cannot list vault versions for '$name'." }
    try {
        $items = $metadata | ConvertFrom-Json -AsHashtable -NoEnumerate
        if ($items -isnot [array] -or $items.Count -eq 0) { throw }
        $latest = $null
        $pattern = "^$([regex]::Escape("$vault/$secret"))/[0-9a-f]{32}$"
        foreach ($item in $items) {
            if ($item -isnot [System.Collections.IDictionary] -or $item.id -isnot [string] -or
                $item.id -notmatch $pattern -or $item.enabled -isnot [bool] -or
                ($item.created -is [datetime] -and $item.created.Kind -eq [DateTimeKind]::Unspecified) -or
                ($item.created -isnot [datetime] -and ($item.created -isnot [string] -or
                 $item.created -notmatch '^[0-9]{4}-[0-9]{2}-[0-9]{2}T.+(Z|[+-][0-9]{2}:[0-9]{2})$'))) { throw }
            $created = [DateTimeOffset]$item.created
            if ($null -eq $latest -or $created -gt $latest) {
                $latest = $created
                $matchesReceipt = $item.enabled -and $item.id -eq "$vault/$secret/$($versions[$name])"
            }
            elseif ($created -eq $latest) {
                $matchesReceipt = $false
            }
        }
    }
    catch { throw "Invalid vault version metadata for '$name'." }
    if (-not $matchesReceipt) { throw "Cannot confirm a unique latest vault receipt for '$name'." }
}

$reported = 0
$confirmedInVault = 0
foreach ($name in $requiredNames) {
    $observedVersion = $false
    for ($attempt = 0; $attempt -lt 7; $attempt++) {
        $json = az rest --method get --uri "$references/${name}?api-version=2024-11-01" `
            --query "{status:properties.status, version:properties.activeVersion}" --output json --only-show-errors 2>$null
        $reason = 'status request failed'
        if ($LASTEXITCODE -eq 0) {
            $reason = 'invalid status response'
            try { $result = $json | ConvertFrom-Json -AsHashtable -NoEnumerate }
            catch { $result = $null }
            # Once any response supplies a version, require a Resolved exact
            # match. A later omission cannot erase an earlier discrepancy.
            if ($result -is [System.Collections.IDictionary]) {
                $version = $result.version
                if ($null -ne $version -and ($version -isnot [string] -or $version.Length -gt 0)) {
                    $observedVersion = $true
                }
            }
            if ($result -is [System.Collections.IDictionary] -and $result.status -is [string]) {
                $reason = 'reference unresolved'
                if ($result.status -cin 'VaultNotFound', 'SecretNotFound', 'SecretVersionNotFound',
                    'AccessToKeyVaultDenied', 'InvalidSyntax', 'MSINotEnabled', 'FetchTimedOut') {
                    $reason = $result.status
                }
                if ($result.status -ceq 'Resolved') {
                    $known = $version -is [string] -and $version -match '^[0-9a-f]{32}$'
                    if (-not $versions.ContainsKey($name) -or ($known -and $version -eq $versions[$name])) {
                        if ($known) { $reported++ }
                        break
                    }
                    if (-not $observedVersion) {
                        Confirm-LatestReceipt $name
                        $confirmedInVault++
                        break
                    }
                    $reason = if ($known) { 'version mismatch' } else { 'active version unavailable' }
                }
            }
        }
        if ($attempt -eq 6) { throw "Cannot confirm reference for '$name' ($reason)." }
        Start-Sleep -Seconds 5
    }
}
Write-Host "Verified $($requiredNames.Count) Function App Key Vault references after $($versions.Count) writes."
Write-Host "App Service reported $reported comparable active versions."
Write-Host "Verified $confirmedInVault writes by latest vault metadata only. Worker versions remain unconfirmed for those writes."

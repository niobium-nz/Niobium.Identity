param(
    [switch]$ValidateOnly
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
if ($ValidateOnly -or $variables.Count -eq 0) { return }

if ($env:functionAppName -ne $row.functionApp -or $env:keyVaultName -ne $row.keyVault) {
    throw 'The provisioning outputs do not match the selected site and vault.'
}
$vault = "https://$($row.keyVault).vault.azure.net/secrets"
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
}

Write-Host "Confirmed $($variables.Count) Key Vault write(s)."

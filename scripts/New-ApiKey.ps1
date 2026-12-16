<#
.SYNOPSIS
    Creates an API key for one calling system and the hash this service needs to accept it.
.EXAMPLE
    ./scripts/New-ApiKey.ps1 -Client example_app
.NOTES
    Use a separate key for each system and environment. The key is shown once and not saved.
#>
param(
    # Linux App Service setting names don't allow hyphens, so neither does this.
    [Parameter(Mandatory)]
    [ValidatePattern('^[A-Za-z0-9]+(_[A-Za-z0-9]+)*$')]
    [string] $Client,

    # 0 for the first key. Use 1 to add a second key while rotating.
    [ValidateRange(0, 9)]
    [int] $Index = 0
)

$bytes = New-Object byte[] 32
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
$rng.GetBytes($bytes)
$rng.Dispose()
$key = 'pdfk_' + [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')

$sha = [System.Security.Cryptography.SHA256]::Create()
$hash = -join ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($key)) | ForEach-Object { $_.ToString('x2') })
$sha.Dispose()

[pscustomobject]@{
    'Key (caller sends as X-Api-Key)' = $key
    'Setting name (PDF service)'      = "ApiClients__${Client}__KeyHashes__$Index"
    'Setting value (PDF service)'     = $hash
} | Format-List

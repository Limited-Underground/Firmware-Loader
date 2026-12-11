[CmdletBinding()]
param([string]$Root = (Split-Path -Parent $PSScriptRoot))
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Test-LoaderPublicationSafety.ps1') -Root $Root -DefinitionsOnly

# Fixture values are assembled at run time so this file itself stays clean for the scan.
$baseline = Get-LoaderPublicationReport -Root $Root
if ($baseline.Findings.Count) { throw 'Publication-safety fixtures require a passing repository baseline.' }
$passed = 0
function Assert-Refused([string]$Name, [string]$Text, [string]$Label) {
    $found = @(Get-LoaderPublicationFindings 'fixture.cs' $Text)
    if (-not ($found | Where-Object { $_ -like "*: $Label*" })) { throw "Publication-safety fixture did not detect $Name." }
    $script:passed++
}
function Assert-Clean([string]$Name, [string]$Text) {
    $found = @(Get-LoaderPublicationFindings 'fixture.cs' $Text)
    if ($found.Count) { throw "Publication-safety fixture wrongly refused $Name ($($found -join '; '))." }
    $script:passed++
}
$octets = @('DE','AD','BE','EF','10','20')
Assert-Refused 'colon MAC' ('mac = "' + ($octets -join ':') + '"') 'device MAC address'
Assert-Refused 'dash MAC' ('MAC ' + ($octets -join '-')) 'device MAC address'
Assert-Refused 'lower-case MAC' (($octets -join ':').ToLowerInvariant()) 'device MAC address'
Assert-Refused 'MAC on a later line' ("first`nsecond " + ($octets -join ':')) 'device MAC address'
Assert-Refused 'local user path' ('C:' + '\Users\' + 'someone\file.txt') 'local Windows user path'
Assert-Refused 'private key' ('-----BEGIN ' + 'PRIVATE KEY-----') 'private-key material'
Assert-Refused 'GitHub token' ('gh' + 'p_' + ('a' * 30)) 'GitHub access token'
Assert-Refused 'AWS key' ('AK' + 'IA' + ('Q' * 16)) 'AWS access key'
foreach ($allowed in $script:LoaderAllowedTestMacs) {
    Assert-Clean "allowed made-up MAC $allowed" ('mac = "' + $allowed + '"')
    Assert-Clean "allowed made-up MAC $allowed in lower case with dashes" ($allowed.Replace(':', '-').ToLowerInvariant())
}
$fingerprint = ((1..20) | ForEach-Object { 'AB' }) -join ':'
Assert-Clean 'colon-separated fingerprint longer than a MAC' $fingerprint
Assert-Clean 'mixed separators' (($octets[0..2] -join ':') + '-' + ($octets[3..5] -join '-'))
$second = @(Get-LoaderPublicationFindings 'fixture.cs' ("a`nb`nc " + ($octets -join ':')))
if ($second[0] -notlike 'fixture.cs:3:*') { throw 'Publication-safety fixture reported the wrong line.' }
Write-Host "Loader publication-safety fixtures passed: $passed cases; no repository files were changed."

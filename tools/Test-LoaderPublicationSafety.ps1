[CmdletBinding()]
param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot),
    [switch]$DefinitionsOnly
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Publication-safety scan (I-286, D-282; modelled on Trail's tools/Test-PublicationSafety.py).
# Fails closed when a tracked or untracked (not ignored) text file contains private
# operational data: a device MAC address, a local Windows user path, private-key
# material or an access token. Only the exact made-up MAC values below are allowed,
# for host tests. Never add a real board's MAC here: use a new made-up value instead.
$script:LoaderAllowedTestMacs = @(
    '00:11:22:33:44:55', # QualificationInstallTests: "another board" pin
    '02:00:00:00:00:01', # EsptoolHostUpdateAdapterTests: the approved test board
    '02:00:00:00:00:02'  # EsptoolHostUpdateAdapterTests: a different board swapped onto the port (I-285)
)

# Six hex pairs joined by one separator (":" or "-"), not part of a longer hex chain
# such as a colon-separated certificate fingerprint.
$script:LoaderMacPattern = [regex]::new(
    '(?<![0-9A-Fa-f]|[0-9A-Fa-f][:-])(?:[0-9A-Fa-f]{2}([:-]))(?:[0-9A-Fa-f]{2}\1){4}[0-9A-Fa-f]{2}(?![0-9A-Fa-f]|[:-][0-9A-Fa-f])')
$script:LoaderOtherPatterns = @(
    @{ Label='local Windows user path'; Pattern=[regex]::new('[A-Za-z]:\\Users\\[^\\\s]+', 'IgnoreCase') },
    @{ Label='private-key material'; Pattern=[regex]::new('-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----') },
    @{ Label='GitHub access token'; Pattern=[regex]::new('\bgh[pousr]_[A-Za-z0-9]{20,}\b') },
    @{ Label='AWS access key'; Pattern=[regex]::new('\bAKIA[0-9A-Z]{16}\b') }
)

function Get-LoaderPublicationFindings([string]$Path, [string]$Text) {
    $findings = [Collections.Generic.List[string]]::new()
    foreach ($match in $script:LoaderMacPattern.Matches($Text)) {
        $normal = $match.Value.Replace('-', ':').ToUpperInvariant()
        if ($normal -cnotin $script:LoaderAllowedTestMacs) {
            $line = ([regex]::Matches($Text.Substring(0, $match.Index), "`n")).Count + 1
            $findings.Add("${Path}:${line}: device MAC address (not an allowed made-up test value)")
        }
    }
    foreach ($rule in $script:LoaderOtherPatterns) {
        foreach ($match in $rule.Pattern.Matches($Text)) {
            $line = ([regex]::Matches($Text.Substring(0, $match.Index), "`n")).Count + 1
            $findings.Add("${Path}:${line}: $($rule.Label)")
        }
    }
    return @($findings.ToArray())
}

function Get-LoaderPublicationReport([string]$Root) {
    $rootPath = [IO.Path]::GetFullPath($Root)
    $listing = & git -C $rootPath ls-files -z --cached --others --exclude-standard
    if ($LASTEXITCODE -ne 0) { throw 'Publication-safety scan could not list repository files.' }
    $files = @(([string]::Join("`n", @($listing))) -split "`0" | Where-Object { $_ })
    $findings = [Collections.Generic.List[string]]::new()
    $scanned = 0
    foreach ($relative in $files) {
        $full = Join-Path $rootPath $relative
        # A tracked path can be absent during an intentional move; its replacement is listed too.
        if (-not [IO.File]::Exists($full)) { continue }
        $bytes = [IO.File]::ReadAllBytes($full)
        if ([Array]::IndexOf($bytes, [byte]0) -ge 0) { continue }
        $scanned++
        $text = [Text.UTF8Encoding]::new($false, $false).GetString($bytes)
        foreach ($finding in (Get-LoaderPublicationFindings $relative.Replace('\', '/') $text)) { $findings.Add($finding) }
    }
    return [pscustomobject]@{ Scanned=$scanned; Findings=@($findings.ToArray()) }
}

if (-not $DefinitionsOnly) {
    $report = Get-LoaderPublicationReport -Root $Root
    if ($report.Findings.Count) {
        foreach ($finding in $report.Findings) { [Console]::Error.WriteLine("  $finding") }
        throw "Loader publication-safety scan failed ($($report.Findings.Count) findings)."
    }
    Write-Host "Loader publication-safety scan passed: $($report.Scanned) text files, no private device or account data."
}

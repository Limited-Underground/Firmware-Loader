#requires -Version 7.5
[CmdletBinding(DefaultParameterSetName = 'EvidenceRoot', PositionalBinding = $false)]
param(
    [Parameter(ParameterSetName = 'EvidenceRoot')][ValidateNotNullOrEmpty()][string] $EvidenceRoot,
    [Parameter(Mandatory, Position = 0, ParameterSetName = 'OutputDirectory')][string] $OutputDirectory,
    [string] $DryRunInstaller,
    [string] $DryRunInstallerSha256
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$utf8 = [Text.UTF8Encoding]::new($false)
. (Join-Path $PSScriptRoot 'LoaderValidationEvidence.ps1')
if ($PSCmdlet.ParameterSetName -ceq 'OutputDirectory') {
    $root = [IO.Path]::GetFullPath($OutputDirectory)
    if (Test-Path -LiteralPath $root) { throw 'Choose a new fixture output directory.' }
    [IO.Directory]::CreateDirectory($root) | Out-Null
    Write-Host "Loader validation run: $root"
} else {
    $root = New-LoaderValidationRun $EvidenceRoot 'LimitedUnderground.Loader.TesterPackage'
}
$builder = Join-Path $PSScriptRoot 'New-LoaderTesterPackage.ps1'
$fixtureRoot = Join-Path $root 'synthetic-input'
$paths = [ordered]@{}

if ([bool]$DryRunInstaller -ne [bool]$DryRunInstallerSha256) {
    throw 'Supply the unsigned setup executable and its exact SHA-256 together.'
}
if ($DryRunInstaller) {
    if (![IO.Path]::IsPathFullyQualified($DryRunInstaller) -or
        [IO.Path]::GetFileName($DryRunInstaller) -cne 'FirmwareLoaderSetup.exe' -or
        $DryRunInstallerSha256 -cnotmatch '\A[0-9A-F]{64}\z') {
        throw 'Supply the full path and uppercase SHA-256 of FirmwareLoaderSetup.exe.'
    }
    $exe = Get-Item -LiteralPath $DryRunInstaller
    if ($exe.PSIsContainer -or ($exe.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-FileHash -LiteralPath $DryRunInstaller).Hash -cne $DryRunInstallerSha256) {
        throw 'The unsigned setup executable did not match the supplied SHA-256.'
    }
}

function Write-Bytes([string]$Path, [byte[]]$Bytes) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path)) | Out-Null
    [IO.File]::WriteAllBytes($Path, $Bytes)
}
function Write-Text([string]$Path, [string]$Text) { Write-Bytes $Path $utf8.GetBytes($Text) }
function Pin([string]$Path) { @{ size = (Get-Item -LiteralPath $Path).Length; sha256 = (Get-FileHash -LiteralPath $Path).Hash } }
function Fixture([string]$Name, [string]$Content) {
    $file = Join-Path $fixtureRoot $Name
    Write-Text $file $Content
    $paths[$Name] = $file
}
function Refuse([string]$Case, [scriptblock]$Action, [string]$Expected) {
    try { & $Action | Out-Null }
    catch {
        if ($_.Exception.Message -notlike $Expected) { throw }
        "PASS: $Case refused."
        return
    }
    throw "The packager accepted the refused case: $Case."
}
function Assert([bool]$Condition, [string]$Reason) { if (!$Condition) { throw $Reason } }

$loader = 'LimitedUnderground.FirmwareLoader'
foreach ($extension in 'exe','dll','deps.json','runtimeconfig.json') {
    Fixture "app/$loader.$extension" "Synthetic unsigned test-build $extension. Do not run."
}
Fixture 'app/flash-helper/lu_flash_helper.py' '# inert fixture'
$runtime = [ordered]@{}
foreach ($leaf in 'python.exe','python314._pth','python314.zip','python314.dll','packages/esptool/__init__.py','packages/serial/__init__.py') {
    $name = "app/flash-runtime/$leaf"
    Fixture $name "Synthetic runtime file: $leaf"
    $runtime[$leaf] = (Pin $paths[$name]).sha256
}
$emptyRuntimeLeaf = 'packages/serial/tools/__init__.py'
$emptyRuntimeName = "app/flash-runtime/$emptyRuntimeLeaf"
Fixture $emptyRuntimeName ''
$emptyRuntimeSha256 = 'E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855'
$runtime[$emptyRuntimeLeaf] = $emptyRuntimeSha256

Fixture 'metadata/runtime-files.json' (@{ format = 'LU-FLASH-RUNTIME-FILES-V1'; files = $runtime } | ConvertTo-Json -Depth 5)
Fixture 'installer/UNSIGNED-SETUP-FIXTURE.txt' 'Synthetic installer layout marker. There is no installer in this fixture.'
Fixture 'notices/NOTICE.txt' 'Synthetic notices. The approved package needs its exact third-party notices and source obligations.'

foreach ($side in 'install','restore') {
    Fixture "firmware/$side/raw.bin" "Synthetic MeshTrail $side image"
    $raw = [IO.File]::ReadAllBytes($paths["firmware/$side/raw.bin"])
    $padded = [byte[]]::new(4096)
    [Array]::Fill[byte]($padded, 255)
    $raw.CopyTo($padded, 0)
    $path = Join-Path $fixtureRoot "firmware/$side/padded.bin"
    Write-Bytes $path $padded
    $paths["firmware/$side/padded.bin"] = $path
    # The local release-builder folder can contain private originals and engineering files.
    Write-Text (Join-Path $fixtureRoot "firmware/$side/recovery-image.bin") 'Private-source fixture. Must not be copied.'
    Write-Text (Join-Path $fixtureRoot "firmware/$side/SUMMARY.txt") 'Private-source fixture. Must not be copied.'
}
foreach ($side in 'install','restore') {
    $raw = Pin $paths["firmware/$side/raw.bin"]
    $padded = Pin $paths["firmware/$side/padded.bin"]
    $previous = if ($side -ceq 'install') { 'restore' } else { 'install' }
    $generation = if ($side -ceq 'install') { 2 } else { 3 }
    $m = [ordered]@{
        format='PRODUCTION-RELEASE-MANIFEST-V1'; product='opentrail'; target='heltec_v4_bench'
        targetProfile='HTIT-WB32LAF-V4.2/ESP32-S3R2-v0.2/16MiB/2MiB/US915'
        targetDigest='A' * 64; layoutDigest='B' * 64
        sourceBuildId="fixture-$side"; rawImageLength=$raw.size; rawImageSha256=$raw.sha256
        paddedImageLength=$padded.size; paddedImageSha256=$padded.sha256
        destinationOffset=65536; destinationLength=$padded.size; compatibility=1
        requiredBootloader='chip-md5:0x0:32768:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA'
        requiredCurrentFirmware=('chip-md5:0x10000:{0}:{1}' -f
            (Get-Item -LiteralPath $paths["firmware/$previous/raw.bin"]).Length,
            (Get-FileHash -LiteralPath $paths["firmware/$previous/raw.bin"] -Algorithm MD5).Hash)
        minimumCurrentGeneration=$generation-1; maximumCurrentGeneration=$generation-1; generation=$generation
        signerRole='release-approver-and-signing-custodian'; publicKeyFingerprint=''; policyRevision=1
        issuedAtUtcMilliseconds=0; expiresAtUtcMilliseconds=15552000000
        writerProfileDigest='C' * 64; preservationPlanDigest='D' * 64; recoveryRequirementsDigest='E' * 64
        recoveryImageDigest=(Pin $paths["firmware/$previous/padded.bin"]).sha256
    }
    Fixture "firmware/$side/release.json" ($m | ConvertTo-Json -Compress)
}
$lock = Join-Path $root 'fixture-lock.json'
function Save-Lock([string]$Mode = 'fixture') {
    $pins = [ordered]@{}
    foreach ($name in $paths.Keys) { $pins[$name] = Pin $paths[$name] }
    Write-Text $lock (@{ format='LU-LOADER-TESTER-INPUTS-V1'; mode=$Mode; files=$pins } | ConvertTo-Json -Depth 6)
    (Pin $lock).sha256
}
$sourceArgs = @{
    AppDirectory=(Join-Path $fixtureRoot 'app'); InstallRelease=(Join-Path $fixtureRoot 'firmware/install')
    RestoreRelease=(Join-Path $fixtureRoot 'firmware/restore'); Installer=$paths['installer/UNSIGNED-SETUP-FIXTURE.txt']
    RuntimePins=$paths['metadata/runtime-files.json']; NoticesDirectory=(Join-Path $fixtureRoot 'notices'); InputLock=$lock
}
$lockHash = Save-Lock
$out = Join-Path $root 'unsigned-package'
$result = & $builder @sourceArgs -InputLockSha256 $lockHash -OutputDirectory $out
$valid = & $builder -VerifyDirectory $out -ManifestSha256 $result.manifestSha256
Assert ($valid.mode -ceq 'fixture' -and $valid.files -eq $result.files) 'The fixture did not verify.'
$emptyPackaged = Pin (Join-Path $out $emptyRuntimeName)
Assert ($emptyPackaged.size -eq 0 -and $emptyPackaged.sha256 -ceq $emptyRuntimeSha256) 'The pinned empty runtime file changed during packaging.'
'PASS: pinned empty runtime file assembled and verified.'

Assert ((Get-Content -LiteralPath (Join-Path $out 'README.md') -TotalCount 1) -like '*do not install or flash*') 'Fixture warning absent.'
$guide = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'tester-package/README.md'))
$packagedGuide = [IO.File]::ReadAllText((Join-Path $out 'README.md'))
$fixtureWarning = "# Unsigned package fixture — do not install or flash" + [char]10 + [char]10
Assert ($packagedGuide -ceq ($fixtureWarning + $guide)) 'The package did not carry the current tester guide exactly.'
Assert ($guide.Contains('admin@limitedunderground.com')) 'The tester guide must give the support email address.'
foreach ($side in 'install','restore') {
    foreach ($leaf in 'release.sig','recovery-image.bin','SUMMARY.txt') {
        Assert (!(Test-Path -LiteralPath (Join-Path $out "firmware/$side/$leaf"))) 'Unexpected private or signature material in fixture.'
    }
}
'PASS: unsigned fixture assembled, verified, marked and limited to the approved files.'

Refuse 'an incorrect approved-input lock digest' {
    & $builder @sourceArgs -InputLockSha256 ('1' * 64) -OutputDirectory (Join-Path $root 'bad-lock')
} '*expected SHA-256*'
Refuse 'an incorrect package manifest digest' {
    & $builder -VerifyDirectory $out -ManifestSha256 ('1' * 64)
} '*expected SHA-256*'
Refuse 'an existing package output' {
    & $builder @sourceArgs -InputLockSha256 $lockHash -OutputDirectory $out
} '*new package output*'

$runtimeFile = $paths['app/flash-runtime/python.exe']
$original = [IO.File]::ReadAllBytes($runtimeFile)
$modified = [byte[]]$original.Clone()
$modified[0] = $modified[0] -bxor 1
Write-Bytes $runtimeFile $modified
Refuse 'a same-size changed input' {
    & $builder @sourceArgs -InputLockSha256 $lockHash -OutputDirectory (Join-Path $root 'tampered-input')
} '*expected size and SHA-256*'
$changedLock = Save-Lock
Refuse 'a changed runtime input even with an updated package lock' {
    & $builder @sourceArgs -InputLockSha256 $changedLock -OutputDirectory (Join-Path $root 'bad-runtime-pin')
} '*L9 runtime pin does not match*'
Assert (!(Test-Path -LiteralPath (Join-Path $root 'bad-runtime-pin/package-manifest.json'))) 'Rejected stage has a completion record.'
Write-Bytes $runtimeFile $original

$null = Save-Lock
$wrongEmptyLock = Join-Path $root 'wrong-empty-hash-lock.json'
$wrongEmpty = [IO.File]::ReadAllText($lock) | ConvertFrom-Json -AsHashtable
$wrongEmpty['files'][$emptyRuntimeName]['sha256'] = 'A' * 64
Write-Text $wrongEmptyLock ($wrongEmpty | ConvertTo-Json -Depth 6)
$wrongEmptyArgs = $sourceArgs.Clone()
$wrongEmptyArgs.InputLock = $wrongEmptyLock
Refuse 'a zero-byte runtime record with a nonempty digest' {
    & $builder @wrongEmptyArgs -InputLockSha256 (Pin $wrongEmptyLock).sha256 -OutputDirectory (Join-Path $root 'bad-empty-hash')
} '*exact byte count and uppercase SHA-256*'

Write-Bytes $runtimeFile ([byte[]]::new(0))
$emptyRequiredLock = Save-Lock
Refuse 'a zero-byte required Python executable' {
    & $builder @sourceArgs -InputLockSha256 $emptyRequiredLock -OutputDirectory (Join-Path $root 'empty-required-runtime')
} '*exact byte count and uppercase SHA-256*'
Write-Bytes $runtimeFile $original

$restorePath = $paths['firmware/restore/release.json']
$originalRestore = [IO.File]::ReadAllText($restorePath)
$wrong = $originalRestore | ConvertFrom-Json -AsHashtable
$wrong['minimumCurrentGeneration'] = 4
$wrong['maximumCurrentGeneration'] = 4
$wrong['generation'] = 5
Write-Text $restorePath ($wrong | ConvertTo-Json -Compress)
$changedLock = Save-Lock
Refuse 'a restore for the wrong installed generation' {
    & $builder @sourceArgs -InputLockSha256 $changedLock -OutputDirectory (Join-Path $root 'wrong-restore')
} '*does not return the previous image*'
Write-Text $restorePath $originalRestore

$fixtureSetup = $paths['installer/UNSIGNED-SETUP-FIXTURE.txt']
$paths.Remove('installer/UNSIGNED-SETUP-FIXTURE.txt')
$paths['installer/FirmwareLoaderSetup.exe'] = $fixtureSetup
$candidate = Save-Lock 'qualification-candidate'
Refuse 'the unsigned fixture presented as a qualification candidate' {
    & $builder @sourceArgs -InputLockSha256 $candidate -OutputDirectory (Join-Path $root 'unsigned-candidate')
} '*missing firmware/install/release.sig*'
$paths.Remove('installer/FirmwareLoaderSetup.exe')
$paths['installer/UNSIGNED-SETUP-FIXTURE.txt'] = $fixtureSetup

Fixture 'app/../escape.txt' 'Unsafe path fixture'
$unsafe = Save-Lock
Refuse 'a traversal path in the approved list' {
    & $builder @sourceArgs -InputLockSha256 $unsafe -OutputDirectory (Join-Path $root 'unsafe-path')
} '*unsafe, repeated or unexpected path*'

$packed = Join-Path $out 'app/flash-runtime/python.exe'
$held = Join-Path $root 'held-runtime-fixture'
Move-Item -LiteralPath $packed -Destination $held
Refuse 'a missing packaged runtime file' {
    & $builder -VerifyDirectory $out -ManifestSha256 $result.manifestSha256
} '*missing one or more listed files*'
Move-Item -LiteralPath $held -Destination $packed
Write-Bytes $packed $modified
Refuse 'a changed packaged runtime file' {
    & $builder -VerifyDirectory $out -ManifestSha256 $result.manifestSha256
} '*expected size and SHA-256*'
Write-Bytes $packed $original
$unexpected = Join-Path $out 'app/unexpected.txt'
Write-Text $unexpected 'extra fixture'
Refuse 'an unlisted packaged file' {
    & $builder -VerifyDirectory $out -ManifestSha256 $result.manifestSha256
} '*unexpected file*'
Move-Item -LiteralPath $unexpected -Destination (Join-Path $root 'held-extra-fixture')
& $builder -VerifyDirectory $out -ManifestSha256 $result.manifestSha256

if ($DryRunInstaller) {
    # Both candidate release files are inert. This verifies layout and exact file bytes only.
    $paths.Remove('app/../escape.txt')
    $paths.Remove('installer/UNSIGNED-SETUP-FIXTURE.txt')
    $paths['installer/FirmwareLoaderSetup.exe'] = $DryRunInstaller
    $sourceArgs.Installer = $DryRunInstaller
    foreach ($side in 'install','restore') {
        $release = $paths["firmware/$side/release.json"]
        $manifest = [IO.File]::ReadAllText($release) | ConvertFrom-Json -AsHashtable
        $manifest['publicKeyFingerprint'] = 'F' * 64
        Write-Text $release ($manifest | ConvertTo-Json -Compress)
        $signature = Join-Path $fixtureRoot "firmware/$side/release.sig"
        $bytes = [byte[]]::new(384)
        [Array]::Fill[byte]($bytes, 165)
        Write-Bytes $signature $bytes
        $paths["firmware/$side/release.sig"] = $signature
    }
    Write-Text $paths['notices/NOTICE.txt'] 'Qualification layout dry run. Inert app and firmware. Do not install or flash.'
    $candidateLock = Save-Lock 'qualification-candidate'
    $candidatePath = Join-Path $root 'inert-qualification-layout-do-not-install'
    $assembled = & $builder @sourceArgs -InputLockSha256 $candidateLock -OutputDirectory $candidatePath
    $verified = & $builder -VerifyDirectory $candidatePath -ManifestSha256 $assembled.manifestSha256
    Assert ($verified.mode -ceq 'qualification-candidate' -and $verified.files -eq $assembled.files) 'The qualification dry-run layout did not verify.'
    Assert ((Pin (Join-Path $candidatePath 'installer/FirmwareLoaderSetup.exe')).sha256 -ceq $DryRunInstallerSha256) 'Installer bytes changed during staging.'
    [pscustomobject]@{
        layout = $verified.mode
        disposition = 'inert dry run'
        files = $verified.files
        manifestSha256 = $assembled.manifestSha256
        installerSha256 = $DryRunInstallerSha256
        folder = $candidatePath
    }
}

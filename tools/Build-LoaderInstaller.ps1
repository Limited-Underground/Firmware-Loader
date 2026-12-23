#requires -Version 7.5
# Builds the unsigned installer, the Loader app and the packaged flash runtime from this source and
# the pinned upstream files. It never signs, reads a key, installs anything or opens a serial port.
[CmdletBinding()]
param(
    # A new folder. The result is in its "artifact" subfolder.
    [Parameter(Mandatory)][string] $OutputDirectory,
    # A folder that already holds the pinned files. Without it they are downloaded from python.org and PyPI.
    [string] $InputDirectory
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (!$IsWindows) { throw 'Build the Loader installer on Windows.' }

$root = Split-Path -Parent $PSScriptRoot
$out = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $out) { throw 'Choose a new output folder.' }
$manifestPath = Join-Path $PSScriptRoot 'flash-runtime-inputs.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json

$work = Join-Path $out 'work'
$inputs = Join-Path $work 'inputs'
$artifact = Join-Path $out 'artifact'
foreach ($folder in $inputs, $artifact) { [IO.Directory]::CreateDirectory($folder) | Out-Null }

# 1. Collect every pinned file and check it before anything uses it.
$built = @($manifest.archives | Where-Object { $null -eq $_.url })
if ($built.Count -ne 1 -or $built[0].name -cne 'esptool') { throw 'Only the esptool wheel may be built from source.' }
foreach ($pin in @($manifest.archives | Where-Object { $null -ne $_.url }) + $manifest.esptoolSource + $manifest.esptoolBuildBackend) {
    if ($pin.filename -cnotmatch '\A[A-Za-z0-9][A-Za-z0-9_.-]+\z') { throw 'The input manifest contains an unsafe file name.' }
    if ($pin.url -cnotmatch '\Ahttps://(www\.python\.org|files\.pythonhosted\.org)/') { throw "Unexpected download address for $($pin.filename)." }
    $file = Join-Path $inputs $pin.filename
    if ($InputDirectory) { Copy-Item -LiteralPath (Join-Path $InputDirectory $pin.filename) -Destination $file }
    else { Invoke-WebRequest -Uri $pin.url -OutFile $file -MaximumRetryCount 3 -RetryIntervalSec 5 }
    if ((Get-Item -LiteralPath $file).Length -ne $pin.size -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -cne $pin.sha256) {
        throw "$($pin.filename) does not match its pinned size and SHA-256."
    }
}

# 2. PyPI has esptool only as source. Rebuild the pinned wheel with the pinned embeddable Python.
$python = Join-Path $work 'python'
[IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $inputs ($manifest.archives | Where-Object kind -CEQ 'python').filename), $python)
& (Join-Path $python 'python.exe') -I (Join-Path $PSScriptRoot 'build_esptool_wheel.py') `
    (Join-Path $inputs $manifest.esptoolSource.filename) (Join-Path $inputs $manifest.esptoolBuildBackend.filename) `
    (Join-Path $work 'esptool-build') $inputs $manifest.esptoolBuildBackend.sourceDateEpoch *> (Join-Path $work 'esptool-build.log')
if ($LASTEXITCODE -ne 0) { throw "The esptool wheel build failed (exit $LASTEXITCODE)." }

# 3. Stage the runtime. This checks every archive again, including the wheel just built.
$stage = Join-Path $work 'runtime-stage'
& (Join-Path $PSScriptRoot 'Package-LoaderRuntime.ps1') -ArchiveDirectory $inputs -StageDirectory $stage

# 4. Publish the app and the installer.
function Publish-Project([string] $Name, [string] $Project, [string] $Destination, [string[]] $Extra) {
    & dotnet publish (Join-Path $root $Project) --configuration Release --artifacts-path (Join-Path $work "build-$Name") `
        --output $Destination --disable-build-servers -p:NuGetAudit=false -p:UseSharedCompilation=false --warnaserror @Extra *>&1 |
        Tee-Object -FilePath (Join-Path $work "publish-$Name.log") | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "The $Name publish failed (exit $LASTEXITCODE)." }
}
Publish-Project 'app' 'src/LimitedUnderground.FirmwareLoader/LimitedUnderground.FirmwareLoader.csproj' (Join-Path $artifact 'app') `
    @('--self-contained', 'false', "-p:LoaderRuntimeStage=$stage")
Publish-Project 'installer' 'tools/LoaderInstaller/LoaderInstaller.csproj' (Join-Path $artifact 'installer') @()

# 5. Only the files built from this repository may ever be signed as the Loader. They must carry one
#    product name and one version, and leave here unsigned.
$own = 'installer/FirmwareLoaderSetup.exe', 'app/LimitedUnderground.FirmwareLoader.exe', 'app/LimitedUnderground.FirmwareLoader.dll'
$versions = foreach ($name in $own) {
    $file = Get-Item -LiteralPath (Join-Path $artifact $name)
    if ($file.VersionInfo.ProductName -cne 'Limited Underground Firmware Loader') { throw "$name has the wrong product name." }
    if ((Get-AuthenticodeSignature -LiteralPath $file.FullName).Status -ne 'NotSigned') { throw "$name is unexpectedly signed." }
    $file.VersionInfo.ProductVersion
}
if (@($versions | Select-Object -Unique).Count -ne 1) { throw 'The built files do not carry one product version.' }

# 6. Licences and the matching GPL source travel with the binaries.
$notices = Join-Path $artifact 'notices'
[IO.Directory]::CreateDirectory((Join-Path $artifact 'metadata')) | Out-Null
[IO.Directory]::CreateDirectory($notices) | Out-Null
Copy-Item -LiteralPath (Join-Path $stage 'runtime-files.json') -Destination (Join-Path $artifact 'metadata/runtime-files.json')
Copy-Item -LiteralPath (Join-Path $inputs $manifest.esptoolSource.filename) -Destination $notices
Copy-Item -LiteralPath (Join-Path $root 'docs/THIRD_PARTY.md') -Destination $notices
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $artifact
[IO.File]::WriteAllText((Join-Path $notices 'NOTICE.txt'), @'
Limited Underground Firmware Loader - unsigned build output
The Loader is licensed under the Apache License 2.0 (LICENSE).
app/flash-helper is a separate GPL-2.0-or-later program; its source is the shipped .py file.
Espressif esptool (GPL-2.0-or-later) source is included in this folder.
CPython and the other runtime packages keep their own licences in app/flash-runtime.
THIRD_PARTY.md lists every component.
'@)

# 7. Record what was built. Nothing here names the build machine or its folders.
$files = [ordered]@{}
foreach ($file in Get-ChildItem -LiteralPath $artifact -Recurse -File | Sort-Object FullName) {
    $files[[IO.Path]::GetRelativePath($artifact, $file.FullName).Replace('\', '/')] =
        [ordered]@{ size = $file.Length; sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
}
[ordered]@{ format = 'LU-LOADER-BUILD-V1'; productVersion = $versions[0]; signed = $false; signable = $own; files = $files } |
    ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $out 'build-files.json') -Encoding utf8NoBOM
Write-Output "Unsigned Loader build $($versions[0]): $($files.Count) files. Next: signing, then package assembly."

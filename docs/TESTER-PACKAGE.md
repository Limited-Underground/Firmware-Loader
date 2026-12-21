# Firmware Loader tester package (L11 / LUF-0011a)

L11 is “Tester package: installer and instructions.” The existing release plan also requires “clean-machine installation, operator guidance and support/recovery documentation.” The local package assembler supplies the layout, byte checks and a short guide shipped as README.md. The guide covers the explicit board choice, release review, verified result and stop messages. Separate acceptance covers the installer, physical operations, signing and distribution.

## Inputs and layout

| Package path | Approved source |
| --- | --- |
| `installer/FirmwareLoaderSetup.exe` | The reviewed installer for this exact package, signed by the owner for the D-141 test. Record the signed executable's size and SHA-256 in the input lock. |
| `app/` | Exact publish output with the L9 pins embedded, the packaged runtime and the existing helper. Preserve the selected .NET 10 Desktop prerequisite. |
| `metadata/runtime-files.json` | Exact L9 stage receipt used to publish that app. Runtime files must agree with this receipt and the package lock. |
| `firmware/install/` and `firmware/restore/` | Matching local release folders. Only `release.json`, `raw.bin`, `padded.bin` and each original `release.sig` enter a qualification candidate. Board-specific authorization and signature verification remain the Loader’s responsibility. |
| `notices/` | Reviewed notices and applicable source/redistribution materials for the exact app and bundled runtime. Include `NOTICE.txt`. |
| `README.md`, `LICENSE`, `package-manifest.json` | Current [tester guide](../tools/tester-package/README.md), repository license and exact assembled-file inventory. |

A fixture uses `installer/UNSIGNED-SETUP-FIXTURE.txt` in place of the installer and omits both signatures. Its first README line warns against installation or flashing. The assembler excludes private release-builder extras, including original-image and summary files. A restore image enters through a separately approved release folder and is checked against the install release’s recovery digest.

## One-time setup for daily use

D-132 requires the installer to enroll a private assignment supplied by an administrator. Keep this local JSON file outside the tester package and source control, under administrator ownership and writable only by trusted administrators. The file names one Windows user and contains the exact install and restore release pair for each approved board.

| Field | Required value |
| --- | --- |
| `schema` | Integer `1`. |
| `operatorSid` | The stable SID of the one named Windows user. Resolve the account by name before submitting its SID. |
| `boards` | A nonempty array of up to 32 owner-approved assignments. |
| `fingerprint` | The existing D-065 board fingerprint in the Loader’s SHA-256 format. |
| `installManifestSha256` | SHA-256 of the exact signed install release’s original `release.json` bytes. |
| `restoreManifestSha256` | SHA-256 of that board’s separately approved signed restore `release.json` bytes. |

The three digest fields are uppercase, 64-character hexadecimal SHA-256 values. Zero digests, duplicate board fingerprints and reused release digests are refused. A qualification package still carries its matched install and restore pair. An assignment can authorize multiple packages for their own boards. The worker checks the connected board and the supplied manifest against the same assignment before proceeding through the existing signature, state, confirmation and verification checks.

The installer passes its fixed installed executable to `-InstalledLoader` and the private input to `-AssignmentFile`. The setup entrypoint enrolls or verifies the protected recovery store and registers the fixed on-demand task `LimitedUnderground.FirmwareLoader.DailyWorker`. The named operator receives permission to read and run that task. Trusted Windows principals own the task configuration and protected state. The provisioning entrypoint is [Install-LoaderDailyWorker.ps1](../tools/Install-LoaderDailyWorker.ps1).

The setup code refuses missing, malformed or conflicting assignments. Resume an interrupted provisioning run with the exact staged assignment. The retained recovery journal, board bindings and admission clock remain under the existing D-132 protection.

Existing legacy board A assignment data stops daily setup. Agree on a migration that preserves the prior board pin, journal and admission clock before moving that PC to daily operation.

Clean-Windows acceptance must exercise first-day use by the assigned account, another launch after reboot, refusal of a second account, same-input setup, explicit board-list replacement and task removal. Install and restore on a connected board require separately authorized device sessions.

## Run the reviewed installer

Use the reviewed qualification package on the designated clean Windows 11 x64 test computer. The installer and Loader use the x64 .NET 10 Windows Desktop Runtime. The one-time setup uses PowerShell 7.5 or later from its protected Program Files location. Check these prerequisites before the acceptance session.

D-141 uses an owner-created test certificate trusted only on the clean test computer. The build produces an unsigned `FirmwareLoaderSetup.exe`. The owner signs a separate reviewed copy using [Sign-LoaderTestInstaller.ps1](../tools/Sign-LoaderTestInstaller.ps1), pins the **signed** file's SHA-256 and size in the input lock, and reassembles the qualification package. Verify the installer signature and expected certificate thumbprint on the test computer before running it. Obtain the approved package manifest SHA-256 independently of the package.

Run from PowerShell 7 as an administrator. The installer uses the existing D-132 setup entrypoint after verifying the package and installing its app files.

~~~powershell
$setup = Join-Path $package 'installer\FirmwareLoaderSetup.exe'
& $setup --package $package --manifest-sha256 $approvedPackageHash --assignment-file $privateAssignment
if ($LASTEXITCODE -ne 0) { throw 'Firmware Loader setup stopped.' }
~~~

Setup verifies the package manifest digest and staged payload before copying the app to `Program Files\LimitedUnderground.FirmwareLoader`.

**Where to keep the package (I-399).** The tester chooses the `firmware/install` and `firmware/restore` folders in the Loader window, under the assigned Windows account, so that account must be able to read them. Keep the package in a folder the assigned account can read (for example a folder in that account's Documents, or a folder that grants it read access), and keep it unchanged: the Loader and the worker check every release file against its signature, so a readable folder does not weaken the release check. Protect only the private assignment file. Do not put the package in an Administrators- or SYSTEM-only folder: the folder dialog then reports that Windows cannot find the folder. Setup copies only the app into `Program Files`; the release folders stay in the package. It delegates the private assignment, task and recovery-store rules to the existing provisioning scripts. The installer performs PC setup without starting a firmware operation.

Repeat the same command with the same package and assignment to preserve state. For an authorized board-list replacement with the same operator, add `--replace-assignment`. For task removal, invoke the reviewed installer with `--uninstall` from PowerShell as an administrator. Protected records remain for the next setup or an owner-approved retirement.

## Upgrade the Loader and daily worker together

The installed window and the scheduled SYSTEM worker use the same executable and DLL. The worker runs with `--daily-worker`. A window that receives an older or incompatible greeting stops before sending any release files and shows **Firmware Loader versions do not match**.

Close the Loader and let any active attempt finish. Verify the new installer and both independently approved package manifest digests. Keep the previous package intact. For this helper update, every signed install and restore release needs a new signature over its rebuilt record. Reissue the same operator's assignment with the new install and restore manifest digests for every board.

```powershell
& $setup --package $package --manifest-sha256 $approvedPackageHash --assignment-file $privateAssignment --replace-assignment --previous-package $previousPackage --previous-manifest-sha256 $previousApprovedPackageHash
if ($LASTEXITCODE -ne 0) { throw 'Firmware Loader upgrade stopped.' }
```

Setup refuses an overlapping setup run or an unrecognized installation. It checks the previous package, installed files, permissions and embedded provisioning scripts, then stages and checks the complete new app. It disables launches and refuses an active worker before removing the idle task registration. It retains the previous protected directory alongside the installation, moves the complete new directory into the fixed location, and provisions the same task again. The protected journal, admission clock and user binding remain in place.

If interrupted, keep both packages and the approved assignment and repeat the same setup command. The worker can remain disabled or absent until setup completes. Resolve any pending recovery review first. Open the installed Loader again after setup succeeds.

## Assemble and verify

Use [New-LoaderTesterPackage.ps1](../tools/New-LoaderTesterPackage.ps1) with PowerShell 7.5 or later. Prepare an owner-reviewed input lock with `format` set to `LU-LOADER-TESTER-INPUTS-V1`, `mode` set to `fixture` or `qualification-candidate`, and a `files` object keyed by the exact forward-slash package paths in the table. Each entry has exactly two keys, `size` for the file’s byte count and `sha256` for its uppercase SHA-256.

```powershell
$inputs = @{
    AppDirectory = $app
    InstallRelease = $install
    RestoreRelease = $restore
    Installer = $installer
    RuntimePins = $runtimePins
    NoticesDirectory = $notices
    InputLock = $lock
    InputLockSha256 = $approvedLockHash
    OutputDirectory = $newOutput
}
./tools/New-LoaderTesterPackage.ps1 @inputs
```

Only files named by the approved lock are copied. The assembler supplies the README and license, verifies input bytes, rejects unsafe entries, and checks that the two release records bind the supplied images and expected restore generation. It writes the package manifest last. An interrupted or refused partial staging folder has no valid completion manifest.

The result reports the package mode, file count and manifest SHA-256. Store that digest with the immutable release identity outside the package. Verify the package before use with the separately supplied digest.

```powershell
./tools/New-LoaderTesterPackage.ps1 -VerifyDirectory $package -ManifestSha256 $approvedPackageHash
```

The verifier refuses an incorrect manifest digest, a missing, changed or unlisted file and inconsistent runtime or firmware records. It checks package integrity. Signer and board admission remain separate. Preserve publisher verification and exact signed artifact evidence with the release handoff.

Run [Test-LoaderTesterPackage.ps1](../tools/Test-LoaderTesterPackage.ps1) with `-OutputDirectory` pointing at a new local scratch directory. It creates inert files and exercises assembly, verification and refusals without starting an installer, runtime or device.

## Resolving an unresolved attempt

If an install stops with "Outcome unknown – recovery review required", the PC keeps an unresolved record, and the tester path refuses every later install until it is resolved. An administrator resolves it from evidence, never by editing the record:

1. Connect only the approved board.
2. In an elevated prompt, run the installed Loader with a new report folder and the release folders of the attempt: `LimitedUnderground.FirmwareLoader.exe --resolve-recovery-record <new report folder> <restore release folder> [<install release folder>]`. Start it with `Start-Process -Wait -PassThru` to read its exit code.
3. Exit code 0 means resolved. Any other code means the record was left unchanged.

The command never writes to the board. It works only under the recovery storage's own lock:

- It accepts only releases signed with the owner's key that name the image the record was made for: a release whose image is that original image, or one that replaces it.
- It requires exactly one approved board on this PC (the daily assignment's boards plus any board A pin; it reads the assignment as the elevated administrator, read-only). The record does not name its board, so with two approved boards it cannot tell which one the attempt used, and it refuses. The one connected board must be that board.
- It reads the chip checksum of the whole written area, the padded image including its erased tail. It resolves only when the checksum equals the original image or the complete attempted image. A match with the original image does not show that nothing was written: the original may have been written back (I-409), so the report says only which image the board holds.
- Before it resolves, it keeps an exact copy of the old record and a short report (time, Loader version, which image matched, release generation, image SHA-256; no port, MAC or path) in the report folder, and flushes them to disk.

A board whose firmware area matches neither image may be partly written. Restore it with a signed release first. Exit codes: 20 not an elevated administrator, 21 flash runtime not verified, 22 storage unavailable or any unexpected failure, 29 wrong arguments, 30 storage busy, 31 nothing to resolve, 32 report folder exists, 33 no matching signed release, 34 no board or more than one, 35 board did not respond, 36 board not approved, 37 a different board answered, 38 firmware not recognised, 39 report not saved, 40 storage changed, 41 not exactly one approved board on this PC, 42 this PC's tester assignment could not be read.

# Limited Underground Firmware Loader — MeshTrail tester guide

Use only the package, board and test instructions assigned to you by your Limited Underground test coordinator. Flashing replaces the board's firmware. Ask the coordinator to confirm the package, the board and permission for this test before starting.

Qualification is limited to the boards and signed releases approved for this PC. A package marked **Unsigned package fixture — do not install or flash** is a host test fixture. Stop there.

## Install and open

1. Use the Windows 11 Pro 25H2 x64 PC agreed with your coordinator. Keep the package folders together. Keep the package where your assigned Windows account can read it (for example in that account's Documents); you choose its firmware folders in the Loader window. Only the private assignment file is kept away from your account. Give your administrator the approved package manifest SHA-256 received separately from the package and the approved private assignment file.
2. Ask the administrator to verify the installer SHA-256, Authenticode status and expected signer thumbprint before setup. For the first clean-Windows acceptance, the owner trusts the D-141 public test certificate only on that computer. If verification fails, stop and ask for a verified package.
3. The administrator opens PowerShell 7 as administrator and runs the approved setup command with the package folder, independent manifest SHA-256 and private assignment file. The setup requires the x64 .NET 10 Windows Desktop Runtime and PowerShell 7.5 or later on the test PC. If setup reports a missing prerequisite or refuses the package or assignment, give the message to your coordinator.
   ```powershell
   & '<package>\installer\FirmwareLoaderSetup.exe' --package '<package folder>' --manifest-sha256 '<approved manifest SHA-256>' --assignment-file '<private assignment file>'
   ```
4. Sign in to the Windows account your coordinator assigned, then open **Limited Underground Firmware Loader** normally. If you see **Daily qualification unavailable**, email admin@limitedunderground.com with the message and its reference, so this PC's setup and assigned account can be checked.

### What setup changes on the PC

Setup copies the app to `Program Files\LimitedUnderground.FirmwareLoader`, registers the scheduled task `LimitedUnderground.FirmwareLoader.DailyWorker` (it runs as SYSTEM, only when your assigned account starts a firmware operation), and creates a protected records folder, `ProgramData\LimitedUnderground.FirmwareLoader`. To undo this, see **Remove the Loader** at the end.

## Choose the board and firmware

1. Connect only your assigned MeshTrail board with a data-capable USB cable. Close other applications that might use the board. Keep the matching install and restore folders supplied by the coordinator.
2. Choose **Limited Underground MeshTrail**, then **Install signed qualification release**. Choose the package's **firmware/install** folder. Keep release.json, release.sig, raw.bin and padded.bin together.
3. At **Restart and check the board**, choose **No** to leave the board untouched. Choose **Yes** only if it is safe to interrupt the running firmware. The Loader resets the board into download mode and runs a temporary program in RAM. It requests a normal restart after identifying the board and again after checking both firmware regions. Keep the cable connected while Windows redetects the board.
4. At **Choose the board**, verify this is the board your coordinator assigned and select **OK**.
5. Compare the MeshTrail release generation with your assignment. At **Confirm firmware update**, confirm once for this board and signed release.

The board check does not approve a firmware write. If you cancel board selection or decline the update, the Loader shows **Cancelled — nothing was written**. Choose **Install signed qualification release** to start a fresh attempt. Under every message the Loader shows a bold line saying what to do now.

## Wait for the result

Leave the board and cable connected until the Loader reports the result.

| Step | What the Loader does |
| --- | --- |
| Check the board | Checks the release and the board state it requires. |
| Write the firmware | Replaces the app firmware. |
| Verify the written bytes | Checks the written app and protected regions. |
| Check that it starts | Waits for the expected firmware and startup checks. |

Success requires **Update verified**. The summary says **Installed Limited Underground MeshTrail, release generation …**, identifying the release now running after verification and startup checks. Compare that generation with the assignment and record the result. You may unplug after the Loader reports verified success.

## If something stops

| Message or problem | What to do |
| --- | --- |
| **Daily qualification unavailable** or **Windows account not approved** | Email admin@limitedunderground.com with the message shown, so the Loader setup and your assigned Windows account can be checked. |
| **Firmware Loader versions do not match** | Close the Loader. Ask your administrator to install the Loader and background worker together from the same approved package, then reopen the installed Loader. |
| **Flash tool unavailable** or **Recovery storage unavailable** | Email admin@limitedunderground.com with the message shown, so the package or installation can be checked. |
| **No board found** | Check the assigned board's data cable, then choose the signed release again. Email admin@limitedunderground.com if it is still missing. |
| **More than one board connected** | Keep only the assigned board connected, then choose the signed release again. |
| **Board not supported** | The connected device is not a supported Heltec V4 board (for example another Espressif board, or the Heltec V4 version with 8 MB PSRAM). Connect only your assigned MeshTrail board, then choose the signed release again. |
| **Board did not return after restart** | Windows could not confirm the same board on the original USB port. Check the cable and wait for your assigned board to reappear. If it stays missing, email admin@limitedunderground.com. |
| **Board did not respond** | Check the data cable, close other programs that might use the board, then choose the signed release again. Email admin@limitedunderground.com if it happens again. |
| **Board not approved**, a release refusal, or unexpected board details | Stop and email the visible message to admin@limitedunderground.com. Keep the assigned files together. |
| Cable drop, failed verification, **Outcome unknown**, or **Recovery review required** | Stop. Do not retry, reset, unplug further or try a restore. Save a support file and email it to admin@limitedunderground.com first. |
| **Stop here** after a stopped attempt | Save a support file and email it to admin@limitedunderground.com before another attempt. |

Choose **Save a support file**. It appears whenever an attempt ends, including a refusal before anything was written. Review it (it contains no ports, serial numbers or MAC addresses), then email it to admin@limitedunderground.com with a short description of what happened and when. Keep firmware files and board details private.

## Restore only when instructed

A restore uses its own approved, signed **firmware/restore** folder and the board state that release expects. Wait for the coordinator's instruction for that restore session. Use **Install signed qualification release** again with the restore folder and review its generation before confirming. A restore can have a higher release generation while putting back earlier firmware.

Wait for **Update verified** and the installed generation assigned for the restore. An uncertain attempt first needs the coordinator's recovery assessment.

## Remove the Loader

1. Close the Loader and let any firmware operation finish. If an attempt ended uncertain, stop and email admin@limitedunderground.com first.
2. The administrator opens PowerShell 7 as administrator and runs `& '<package>\installer\FirmwareLoaderSetup.exe' --uninstall`. This removes the scheduled task and keeps the app files and records.
3. The administrator deletes the `LimitedUnderground.FirmwareLoader` folder in Program Files, and any folder beside it whose name starts with `LimitedUnderground.FirmwareLoader.previous-`.
4. Leave `ProgramData\LimitedUnderground.FirmwareLoader` in place unless your coordinator says it can go. It holds the recovery records.

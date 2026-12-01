# L9 tester flow walkthrough (2026-12-01)

V1 checklist item L9 is "Simple tester flow: pick device, flash, confirm". This walks the flow a tester sees, as the code implements it, from install to the result. It was assessed from the code and the host tests only: no board, no signing key, no clean-PC run. "Fixed" means fixed in this change and covered by a host test or a source check.

Tester path: a standard Windows account named in the D-132 assignment. The board A administrator path (L7, L8) is the owner's bench path and is not repeated here. Line numbers are for this change.

| # | Step the tester sees | What L9 asks | What the code does | Gap and result |
|---|---|---|---|---|
| 1 | An administrator installs the package | One-time setup before the tester starts | `FirmwareLoaderSetup.exe` verifies the package and registers the worker task ([TESTER-PACKAGE.md](../TESTER-PACKAGE.md)) | None for L9. Clean-PC setup passed on the VM (run 9). Publicly trusted signing is open (L11). |
| 2 | Opens the Loader, sees two systems | Plain choice | `MainWindow.xaml:36`, `:40`, `:48` | Intro said "board A qualification test"; Display said "Provider not implemented". **Fixed**: plain wording. |
| 3 | Chooses MeshTrail | Plain next step | `MainWindow.xaml.cs:160` | Said "Administrator rights are required for legacy board A sessions" (wrong for a tester). **Fixed**. |
| 4 | Window footer | Must be true | `MainWindow.xaml:101` | Said "Firmware installation and recovery are not available" next to the install button. **Fixed**: "Nothing is written to a board until you confirm…". |
| 5 | Install signed qualification release | Route standard users to the worker | `MainWindow.xaml.cs:173` then `:231` | A PC without setup only said so after the folder dialog. **Fixed**: checked first (`DailyLoaderClient.TaskAccess`), with a reference code. |
| 6 | Chooses the release folder | Clear refusal of a wrong folder | `MainWindow.xaml.cs:238`, `:243` | Now names the folder and the four files, and says nothing was written. |
| 7 | "Checking the release and board" | Pick device: only the assigned board | Worker: `DailyLoaderWorker.cs:54` (caller), `QualificationInstall.cs:230-248` (setup and recovery store), `:264-267` (record, key), `:278-280` (none, more than one), `:290-292` (assignment), `:318` (signature and board state) | Every refusal now says "Nothing was written" and names admin@limitedunderground.com where the tester cannot fix it. **Fixed** (`RefusalsNameSupport`). |
| 8 | No board connected | Plain message | `QualificationInstall.cs:278` | Already plain ("No board found"). Host test passes. |
| 9 | Wrong board: another Espressif chip on the same USB ID | Plain message | `QualificationInstall.cs:283`, `:358` | Showed "Preparation stopped. Ask support to check this PC and release." **Fixed**: "Board not supported" (`BoardProblemsArePlain`). |
| 10 | Wrong board: another Heltec V4 | Refuse before writing | `QualificationInstall.cs:290` | Already "Board not approved". Host test passes. |
| 11 | Cable pulled, port busy or board hangs during the check | Plain message, nothing written | `QualificationInstall.cs:284`, `:311`, `:361` | A refused read showed "Preparation stopped"; a read past its time limit ended the worker and showed "Daily qualification unavailable". **Fixed**: "Board did not respond" with what to check (`BoardProblemsArePlain`). |
| 12 | "Choose the board" (OK / Cancel) | Pick device explicitly | `MainWindow.xaml.cs:274` | Cancel left "Assigned board ready" on screen. **Fixed**: "Cancelled — nothing was written". |
| 13 | "Confirm firmware update" (Yes / No) | One explicit confirmation | `MainWindow.xaml.cs:289` | Same as 12. **Fixed**. |
| 14 | Writing, verifying, startup check | Flash | Worker: `DailyLoaderWorker.cs` Confirm case; engine `LoaderUpdateWorkflow.cs` | Unchanged. The tester window shows one "Updating" message (no step list) until the result. |
| 15 | "Update verified" | Confirm | `LoaderUpdateWorkflow.cs:244`, `:126`, `:311` | The "what to do now" line ("Done… you can unplug it") stayed in the worker. **Fixed**: every worker reply now carries it (`QualificationOperationSession.cs:27`). |
| 16 | Failure or cable pulled during the write | Recovery path | `LoaderUpdateWorkflow.cs:318` | The tester saw engineering text ("Review the original and recovery requirements") and no support email or support file. **Fixed**: the next step ("Do not unplug, retry or reset… email…") and a support file reach the window (`StatusCarriesNextStepAndSupportFile`). |
| 17 | Lost contact with the worker | Recovery path | `MainWindow.xaml.cs:305`, `:310` | After confirming: now says the result is unconfirmed, what not to do, and the support email. Before confirming: now says nothing was written. |
| 18 | Save a support file | Support file for every stop | `MainWindow.xaml.cs:327`, `:371`; `LoaderUpdateWorkflow.cs:22`, `:328` | Was only on the administrator panel; testers had none. **Fixed**: shown whenever a tester attempt ends. Fixed labelled fields only, no ports, serial numbers, MAC addresses or paths (host test). |
| 19 | Restore | Separate signed release | Same path with `firmware\restore` | Unchanged; host test `DailyBoardAndOperator` covers install then restore. |

## Still open

| Item | Needs |
|---|---|
| Run the tester flow on a real Heltec V4: no board, wrong board, cable pulled before and during the write, verified install, restore | A board session with the owner present |
| Clean-PC run of this build | Rebuilt app and package. The installer is unchanged, so the D-171 test-signed copy still applies; the D-141 test certificate expires 2026-12-21 |
| Installer Windows trusts without a test certificate | The owner's choice of tester signing route (L11) |
| A step list in the tester window during the write | Optional; the worker would need to send progress |

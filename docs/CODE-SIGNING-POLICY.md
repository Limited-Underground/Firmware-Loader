# Code signing policy

**Draft.** The Firmware Loader has no publicly trusted signature and no public release yet. This page says how signing will work and will name the certificate provider once one is in place. Until then, treat any file presented as a signed public release of the Firmware Loader as not ours, and report it to admin@limitedunderground.com.

## What gets signed

Only the files built from this repository's own source:

- `installer/FirmwareLoaderSetup.exe`
- `app/LimitedUnderground.FirmwareLoader.exe`
- `app/LimitedUnderground.FirmwareLoader.dll`

Python, esptool and the other upstream components are included as their projects published them, or built unmodified from the pinned upstream source. They are never signed as ours. [Third-party records](THIRD_PARTY.md) list each one.

All three files carry the product name **Limited Underground Firmware Loader** and the same product version, which includes the source commit.

## How a signed release is made

1. The change is reviewed in a pull request and merged to `main` with its checks passing.
2. The [installer build](../.github/workflows/loader-installer-build.yml) runs on a GitHub-hosted runner. It uses only this source, the .NET SDK and upstream files pinned by size and SHA-256, with no cache from earlier builds. Its output is unsigned.
3. An approver checks the commit and version and approves that one signing request by hand. Every release needs its own approval.
4. The tester or release package is assembled from the signed files, and its manifest records their SHA-256 values.

A signature on the installer says who published it and that it has not changed. It does not approve a board or a firmware image: the Loader checks the firmware release signature, the board and the confirmation separately.

## Roles

| Role | Who |
| --- | --- |
| Authors and reviewers | Maintainers of the [Limited Underground](https://github.com/Limited-Underground) GitHub organization with write access to this repository. They review every change from anyone else. |
| Approvers | Owners of the same organization. |

Everyone in these roles must use multi-factor authentication on GitHub and on the signing service.

## Privacy policy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

The Loader and its setup have no network features. A support file is written only when you choose **Save a support file**, and only to the place you pick; sending it is up to you.

## Changes setup makes to the PC

Setup is started by an administrator and makes these changes. It asks for no others:

- It copies the app to `Program Files\LimitedUnderground.FirmwareLoader`. An upgrade keeps the earlier copy beside it, in a folder whose name starts with `LimitedUnderground.FirmwareLoader.previous-`.
- It registers the scheduled task `LimitedUnderground.FirmwareLoader.DailyWorker`. The task runs as SYSTEM, has no schedule, and runs only when the assigned Windows user opens a firmware operation.
- It creates `ProgramData\LimitedUnderground.FirmwareLoader`, readable by administrators and SYSTEM only, for the board assignment and the recovery records.

## Uninstall

1. Close the Loader and let any firmware operation finish.
2. In PowerShell 7 as administrator, run the installer from the package that was installed: `& '<package>\installer\FirmwareLoaderSetup.exe' --uninstall`. This removes the scheduled task.
3. Delete the `LimitedUnderground.FirmwareLoader` folder in Program Files, and any `LimitedUnderground.FirmwareLoader.previous-` folders beside it.
4. The records in `ProgramData\LimitedUnderground.FirmwareLoader` stay on purpose: they show whether an interrupted firmware update still needs recovery. Delete that folder only when no update is unresolved and the PC will not be used for the Loader again. If you are not sure, email admin@limitedunderground.com first.

## Report a problem

Email admin@limitedunderground.com about a signed file that looks wrong or breaks this policy.

# nRF52840 writer for the Wio Tracker L1 Pro (design)

Workspace issue I-174. This page is a design only. Nothing here is built, no board was touched, and it grants no install authority. The Loader's one writer today is the esptool helper in [FLASH-WRITER.md](FLASH-WRITER.md), which can only write Espressif chips. The Seeed Wio Tracker L1 Pro is an nRF52840, so it needs a second writer before Loader support (device playbook stage 8). The Wio is not part of Trail V1 (D-123), so this is post-V1 work.

## Recommendation

Write with the bootloader's **serial DFU** (Adafruit's `adafruit-nrfutil`, pinned, inside a separate helper program like the esptool helper). Do not write through the UF2 drive. Use the UF2 drive only for read-only evidence (bootloader version, and an app readback if the bootloader offers one). Prove every flash region before and after the write with a read-only **flash digest** command in MeshTrail firmware, the nRF52 counterpart of esptool's chip MD5.

Why serial DFU and not UF2:

| | Serial DFU (`adafruit-nrfutil dfu serial`) | UF2 drive (copy a file) |
|---|---|---|
| Result of the write | Each step is acknowledged; the bootloader checks the image's CRC before it marks the app valid; failure is a clear error | A file copy to a FAT drive; no error from the bootloader, the drive just disappears; Windows may still hold cached writes |
| What it can write | Package type is explicit; the helper can refuse any package that carries a SoftDevice or bootloader | Whatever addresses the UF2 blocks name, including the storage pages |
| Fits the Loader | Same shape as the esptool helper: a pinned Python tool, one JSON line per command, a bounded process | Needs drive-letter discovery and file-system writes, a new kind of code the source guard does not allow today |
| Already on this PC | Yes: PlatformIO's `tool-adafruit-nrfutil` 1.503.0 comes with the Trail Wio build | Nothing to install |

## What the board offers

From the Wio device record (`Portfolio/devices/WIO-TRACKER-L1-PRO.md`) and Seeed's guides:

- The nRF52840's own USB, no USB-serial chip. Running app: USB ID `2886:1667` (seen 2026-08-13).
- Double-press Reset enters the bootloader: a DFU serial port and a UF2 drive named `TRACKER L1`. The unit has bootloader 0.9.2 with SoftDevice S140 7.3.0 (read 2026-11-25); Seeed's restore package is 0.10.0 with the same SoftDevice.
- Memory: MBR and SoftDevice from `0x0`, the app after the SoftDevice, MeshTrail's storage journal in the 7 pages `0xED000`–`0xF4000`, the bootloader from `0xF4000`. The app start address comes from the S140 7.3.0 linker layout the Trail build uses.
- The flash is memory-mapped, so a running app can read and hash every byte of it, including the SoftDevice and bootloader. esptool's MD5 needs the chip's ROM; on the nRF52 the MeshTrail app itself can do it.

## How an update is checked

The same checks as the esptool writer, step for step:

1. **Finding a board is passive.** Offer only ports with the MeshTrail Wio runtime USB ID. Nothing is opened until the user picks one. The selection binds the board's unique ID (FICR DEVICEID, reported by MeshTrail's identify command and, if the bootloader puts it in its USB serial number, checked again in the bootloader) and a new generation number.
2. **Release and image shape.** The signed release carries the exact DFU package bytes. Before any command the adapter checks: the package holds an application only (no SoftDevice, no bootloader); its image SHA-256 equals the signed manifest's; it starts at the app start address for S140 7.3.0 and ends below `0xED000`; the init packet's required SoftDevice matches S140 7.3.0. A package that fails any check is refused.
3. **Before writing**, MeshTrail's flash digest command reports SHA-256 for every span: MBR and SoftDevice, the app, the free space after the app, the storage journal, the bootloader and its settings pages. The release's required bootloader and current-firmware digests are checked against these, like `requiredBootloader` and `requiredCurrentFirmware` today.
4. **Enter the bootloader.** First version: the user double-presses Reset when the Loader asks (no reset by the Loader, nothing to get wrong). The bootloader's DFU port must have the bootloader USB ID and the same board ID as step 1; otherwise nothing is written.
5. **Write:** one `adafruit-nrfutil dfu serial` run with no retries and a bounded time. The bootloader checks the image CRC before it starts the app.
6. **Verify and boot:** the board restarts into the new app on its runtime port. The boot line must show the expected build and `self-check PASS`. The flash digest command runs again: the app span must equal the SHA-256 the engine computed from the admitted image, and every other span must equal its value from step 3. CRC and SHA-256 here prove only that the transfer was correct; the release signature already proved the image is authentic.

If the Wio bootloader can read the app back as a `CURRENT.UF2` file, step 6 also compares that readback with the admitted image. That check does not rely on the new firmware's own report, so it is the stronger proof; whether it exists is a stage 2 question.

## What MeshTrail firmware must add (Trail work)

- A read-only `identify` command: board ID (FICR DEVICEID), build identity, SoftDevice ID.
- A read-only `flash digests` command over USB CDC: SHA-256 of each span in step 3, from fixed span tables in the target, never from a host-supplied address.
- Both are built and host-tested in Trail before the Loader uses them. A first MeshTrail install on a Wio has no MeshTrail app to answer them; that first install is the stage 5 bench path with the recorded recovery method, not the Loader.

## Restore

Restore is a second signed MeshTrail release on the same path, as on the Heltec (L8). Restoring a foreign firmware (Meshtastic, MeshCore) or the bootloader stays a manual, recorded bench procedure: Seeed's UF2 files and `adafruit-nrfutil` with Seeed's bootloader package, as in the device record. The Loader never writes a bootloader or SoftDevice.

## Questions for stage 2 (owner present)

These decide details above and must be answered on the unit before the writer is built:

1. The bootloader's USB ID and whether its USB serial number is the board's unique ID.
2. Whether `CURRENT.UF2` reads the app back, and which address range it covers.
3. Bank mode (single or dual) of bootloader 0.9.2, and what an interrupted transfer leaves. Required: the board stays in the bootloader and the same release can be run again.
4. Whether a DFU update keeps the storage pages `0xED000`–`0xF4000` (already open in the Wio record).
5. Whether bootloader 0.9.2 accepts the S140 7.3.0 layout the Trail build uses (Wio pre-mortem R-18).

## Build order

1. Trail: `identify` and `flash digests` commands on the Wio target, host-tested, build only.
2. Stage 2 answers (device session, owner present).
3. Loader: an `nrfutil-helper-v1` helper (GPL check: read `adafruit-nrfutil`'s licence and record it in [THIRD_PARTY.md](THIRD_PARTY.md)), its adapter, release builder fields for the Wio target, and host tests with a fake helper that simulates the nRF52840 flash, like the esptool fake.
4. Qualification release for one Wio, install and restore with the owner present (stage 8).

# Firmware-Loader Progress Log

Historical milestones reconstructed from the public Git history and linked repository
records. Evidence dates are used when a report predates its publication commit;
commit links identify publication. Later acceptance recorded in an owning report
does not imply that acceptance occurred on its original report date. Current
engineering state and sequencing remain in [project status](PROJECT_STATUS.md) and
the [backlog](../tasks/BACKLOG.md). Host evidence never establishes physical acceptance.

## 2026-12-01

### L9 Walk the tester flow end to end and fix the board-free gaps

The [walkthrough](testing/L9-TESTER-FLOW-WALKTHROUGH-2026-12-01.md) follows a standard-user tester from opening the Loader to the result. Fixed: the tester window now shows the worker's "what to do now" line and offers a support file whenever an attempt ends; cancelling at either question says nothing was written; another Espressif board is "Board not supported" and a board that stops answering during the read-only checks is "Board did not respond", in place of a generic stop; every refusal says nothing was written and names the support email; a PC without setup says so before the folder dialog; the start screen and footer no longer say installation is unavailable or that administrator rights are needed. The validation scripts set `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false` so runs no longer add folders to the Windows user PATH (I-157). The installer and its embedded setup scripts are unchanged. Full host gate: 361 groups pass (3 new). Host evidence only; no board was used.

## 2026-11-18

### L9 Define the installer assignment and daily worker (D-132)

The D-132 setup path binds one named Windows user to owner-approved boards and each board’s exact signed install and restore manifests. The administrator supplies the assignment once. Repeating the same setup preserves protected records. Replacing the board list requires an explicit administrator action, and uninstall retains the records. The clean-Windows and board checks remain pending.

### L9 Validate the standard-user operation boundary on the host

The host-tested qualification handler requires a preassigned board, takes its own copy of the release bytes and uses the existing engine and recovery store. Two simulated connections exercise separate signed install and restore attempts. The handler refuses unavailable storage, missing assignment, modified release bytes and an unresolved earlier attempt. The current app directs standard users to the test coordinator. Installer provisioning, the trusted Windows worker and clean-PC and board acceptance remain open.

## 2026-11-17

### L9 and L11 Walk through the tester flow on the host

The qualification screens now explain the board A choice and administrator requirement, hide the inactive install panel, and name the installed MeshTrail generation only after verification. Interrupted qualification attempts direct the operator to the coordinator and a separately approved signed restore. The shipped tester guide now covers first use, every install step, stop messages and the restore boundary. Host regressions cover explicit board choice, verified versus uncertain firmware results, and the disabled unsupported recovery action. The final installer, standard-user daily operation, signed tester release, clean-Windows use and physical acceptance remain open.

### I-071 Keep Loader validation evidence with the build outputs

The full host gate and packaging fixtures now keep dated runs under the shared Loader evidence root. The host gate puts child-process scratch inside its run and restores the caller’s temporary paths on exit. Hosted CI supplies its private runner directory and keeps the existing sanitized result. The documentation fixtures still use in-memory inputs.

### L9 Pin the packaged flash runtime (D-117, D-119)

Pinned the Windows x64 CPython 3.14.10 archive, 16 upstream dependency wheels and the esptool 5.3.1 wheel built locally from the approved source. Verified all 18 approved downloads against their recorded SHA-256 values. The packager checked all 18 runtime inputs and staged 1,095 files. The staged manifest matched the earlier PR #74 run byte for byte, and the packaged helper passed its offline import check. The missing-pin fixture now supplies its own draft manifest. Tester signing, clean-Windows validation and board validation remain open.

## 2026-11-13

### I-040 Replace the November 2 freeze wording with the current rules

The owner ended the November 2 product freeze and its exceptions on 2026-11-11 and approved this documentation update on 2026-11-13. AGENTS.md, CONTRIBUTING.md, README.md, the foundation, architecture, interfaces, project status, recovery and preservation-contract pages and the task plans now state the current rules (owner approves each device session, push, merge, signing step and release) and the current install boundary (inspection by default, plus the signed board A qualification install; other boards and testers wait for their own gates). `tools/Test-LoaderDocumentation.ps1` now requires those two statements instead of the freeze and "inspection-only" wording. The architecture model `workspace.dsl` keeps its d74832b baseline description because it is bound to a verified export. Dated history is unchanged. Documentation checks and their 21 negative fixtures pass.
### L9 Show install steps, plain wording and a support file

The install panel now shows four steps (check the board, write the firmware, verify the written bytes, check that it starts) with a progress bar, a plain one-line summary, and a bold "what to do now" line for every state; the engine identifiers, firmware generation and image SHA-256 moved into a Details section. A "Save a support file" button writes a text file of fixed labelled fields only (status, steps reached, stop reason code, binding check, release generation and image SHA-256; no ports, serial numbers, MAC addresses, paths or keys). The preparation message now reads as step 1. Safety behaviour, headings and confirmation are unchanged. Host gate `tools/Test-Loader.ps1`: 333 groups pass (one new UI group for the support file; the existing UI groups now also check the step list and next step). Host evidence only; no device was touched.

### I-036 Take the board state from the board when building a release

The first real release was nearly built against the bootloader in the current Trail build, but board A runs an older one, so admission would have refused it on the board. The release builder now takes the board's current state from the board: `--current-app` (the exact app image last written) and `--boot-readback` (a read-back of the boot area, of which the first 0x8000 bytes are used). A new host test covers it.

### L8 Take the board generation from the signed record

After L7, board A runs generation 2, but the install path assumed generation 1 for any board whose app matched the record, so a restore release would have been refused. The board's generation now comes from the signed record (minimum = maximum) once the chip checksum proves the board runs exactly that app. A new host test installs a generation-3 restore release on a simulated board at generation 2. The footer now says when a board A install session can write firmware. Full host gate: 331 groups pass.

## 2026-11-12

### L7 step 5 Wire the board A qualification install into the Loader

Following D-063 to D-065, the Loader now has one production install path: **Install signed qualification release**. It needs administrator rights and opens a signed release folder. It sets board A once (a hash of its MAC, stored only on this PC, in an administrator-only folder) and refuses any other board. It reads the board's current bootloader and app checksums and runs full production admission against the pinned owner key. It then offers one confirmed update through the existing engine: write, chip-checksum verification of every region, boot check. Bundle-inspection trust stays empty. The helper also accepts Trail's `lu_ident` boot line. The full host gate passed 330 groups, 10 of them new; one of them runs the whole install against a simulated board A. No board was touched. See [the qualification release](QUALIFICATION-RELEASE.md#installing-it-l7-step-5).

### L7 step 2 Add the qualification release builder

Following D-063, the Loader can now build the first signed release for board A. It writes the canonical 28-field release record with the Loader's own serializer and checks that the record parses back to the same bytes. It also defines the writer profile, preservation plan and recovery documents whose SHA-256 the record names, padded with erased-flash bytes; the image now on the board counts as generation 1. A built record signed with a throwaway test key passes the real production admission. The full host gate passed 320 groups, 6 of them new. Nothing is signed, trusted or wired into production. See [the qualification release](QUALIFICATION-RELEASE.md).

### L7 step 1 Add the esptool flash writer for the Heltec V4 bench board

Following D-063, the update engine now verifies a write by the chip's MD5 of the written region (computed against the admitted image by the engine itself) instead of a full byte readback. A separate GPL flash helper drives esptool 5.3.1, and a new adapter takes chip digests of every span of the 16 MB layout before and after writing. Only two reviewed source files may start a process. The full host gate passed 314 groups, 12 of them new. Nothing is wired into production and no board was touched. See [the flash writer](FLASH-WRITER.md).

## 2026-10-29

### LUF-0009g Implement privileged storage policy and verify bounded Windows behavior

The approved four-file machine-storage API implementation completed locally, preserving exclusive ownership, digest-only uncertainty, strict refusal and independent recovery boundaries. The full host gate passed 207 groups and 13 WPF renderings with both Release builds at zero warnings/errors and independent review. A later Windows-only gate passed 38 focused groups while reusing, not recounting, that full baseline.

One separately reviewed and owner-authorized elevated fresh enrollment then passed restrictive owner/DACL and persisted-idle checks. Ordinary-token write-open probes were denied; the global parent ACL was unchanged. This is positive evidence for that one machine enrollment and refusal path, not cross-account/token-transition, adversarial race/tamper, disk-full, abrupt-power-loss, physical recovery or release acceptance. The current four source hashes still match the retained validation pins. [LUF-0009g](https://github.com/orgs/Limited-Underground/projects/3?pane=issue&itemId=286631346) remains In Progress / Ready for Review; production composition and the other Loader gates remain open. These local source and machine-validation results were not committed, merged or released. [Earlier ACL/policy evidence](https://github.com/orgs/Limited-Underground/projects/3?pane=issue&itemId=286631346).

## 2026-10-28

### LUF-0008b Resolve concrete target and release input evidence

Prepared the reviewed production-input packet: raw-versus-blob hashes, target/layout/schema disagreement, existing signature architecture and exact unresolved release/trust/revocation/freshness/finite-adapter/recovery decisions. All 50 source-contract/documentation checks passed with independent review. Actual production values and owner acceptance remained missing; [LUF-0008b](https://github.com/orgs/Limited-Underground/projects/3?pane=issue&itemId=286631175) stayed In Progress / Needs Decision, not Done. No signer, key, device or production authority was selected. [Resolution and limits](https://github.com/orgs/Limited-Underground/projects/3?pane=issue&itemId=286631175).

### LUF-0009g Validate real Windows ACL refusal regressions

Three actual OS ACL refusal regressions extended the host store checks. The maintained gate passed 192 groups, 13 WPF renderings and both zero-warning/error Release builds after retained test-environment/restoration failures were corrected. This accepted isolated same-account refusal evidence did not establish machine-wide policy, cross-account isolation, power-loss durability or firmware installation. [ACL validation](https://github.com/orgs/Limited-Underground/projects/3?pane=issue&itemId=286631346).

## 2026-10-25

### LUF-0012 Publish accepted source-recovery handoff

[PR #12](https://github.com/Limited-Underground/Firmware-Loader/pull/12) and [PR #13](https://github.com/Limited-Underground/Firmware-Loader/pull/13) published portable/current handoff corrections for the owner-accepted bounded source baseline. Approved main reached `b2f2829171f72d2c6d41be1b80a18a0de0046ef6`. This is documentation publication, not manual UI, clean-machine, signer, device-write, independent recovery or product release acceptance.

## 2026-10-22

### LUF-0010a Publish host preservation and validation-workflow recovery

The retained [PR #6](https://github.com/Limited-Underground/Firmware-Loader/pull/6) multi-range validator and [PR #8](https://github.com/Limited-Underground/Firmware-Loader/pull/8) synthetic payload binding were followed by the pure host preservation-binding preflight, output isolation, diagnostic retention and Windows host CI in [PR #11](https://github.com/Limited-Underground/Firmware-Loader/pull/11). Fresh local and isolated restored-source validation passed all 189 groups, 13 WPF renderings and both zero-warning/error Release builds; hosted required checks passed. Independent review corrected the relative-path refusal fixture with a discriminating negative control. Components remain host-only: production release trust, real adapter, complete target-specific preservation, physical installation/recovery and package acceptance were not enabled. [Recovery evidence and limits](testing/VALIDATION-WORKFLOW-RECOVERY-2026-10-22.md).

## 2026-10-18

### Preserve private evidence outside Git

Added the private-evidence exclusion without changing application behavior.
[Source commit](https://github.com/Limited-Underground/Firmware-Loader/commit/a51a60d)
landed through [PR #3](https://github.com/Limited-Underground/Firmware-Loader/pull/3).
This housekeeping supplies no installation, signing or device acceptance.

## 2026-10-17

### Publish canonical checkout and bounded task guidance

Updated the agent guide to identify the canonical implementation, preserve the
frozen historical predecessor and require bounded tasks with separate acceptance
gates. [PR #2](https://github.com/Limited-Underground/Firmware-Loader/pull/2)
published documentation only. No implementation capability changed.
[Guide](../AGENTS.md).

## 2026-10-03

### Publish durable host checkpoint and installation matrix

Published the October host-storage implementation, tests and matrix records alongside
the preceding host engine and WPF work through
[PR #1](https://github.com/Limited-Underground/Firmware-Loader/pull/1).
The publication commit records the validated host scope; production remained
inspection-only. [Publication commit](https://github.com/Limited-Underground/Firmware-Loader/commit/23a661e);
[owning engineering status](PROJECT_STATUS.md).

## 2026-10-01

### LUF-0010a Prepare the exact installation and recovery matrix

Reconciled available target, image and layout evidence, candidate address ranges,
protected-region questions and adverse cases. Host matrix preparation completed;
physical completion remained blocked by production release trust, a real adapter,
complete address/preservation policy and independently accepted recovery authority.
No candidate image or historical recovery record granted a device operation.
[Matrix and limits](testing/LUF-0010a-HOST-MATRIX-2026-10-01.md).

### LUF-0009d Persist host ownership and uncertain outcomes

Added cooperating-process exclusion, strict post-lock reload and digest-only atomic
intent persistence. Twenty focused groups and the maintained 136-group matrix
passed with both Release builds at zero warnings/errors. Independent review and
owner acceptance cover this revision-1 host result. Production storage enrollment,
unrelated-tool exclusion, real devices, power loss and installation remain separate.
[Validation and limits](testing/LUF-0009d-DURABLE-HOST-STORE-2026-10-01.md).

## 2026-09-29

### LUF-0009c Integrate the accepted host engine into populated WPF controls

Bound device selection, explicit confirmation, update progress, uncertainty and
separate recovery to actual controls using injected fixture authority. Corrected
uncertainty preservation on invalidation/reselection. The complete 116-group matrix,
both warning-as-error Release builds and populated WPF renders passed; the report
records independent review and owner acceptance. Production has no device choices
or engine factory, so offscreen UI and fixture results grant no physical authority.
[UI checkpoint](testing/LUF-0009c-UI-CHECKPOINT-2026-09-29.md).

### LUF-0009b Validate the host admission and update/recovery engine

Implemented fixture-envelope signature/admission validation and an asynchronous,
selection-bound update/recovery state machine. Independent review findings were
corrected; 106 host groups and both Release builds passed with zero warnings/errors.
The report records subsequent owner acceptance. Fixtures supply transport,
exclusivity and journal behavior; production trust and physical capabilities remain
disabled. [Engine evidence](testing/LUF-0009b-HOST-ENGINE-2026-09-29.md);
[publication commit](https://github.com/Limited-Underground/Firmware-Loader/commit/cc8e172).

## 2026-09-23

### LUF-0009a Specify the update and recovery lifecycle

Defined exact selection, preflight, separate confirmation, write/readback/boot,
uncertain outcome and independently authorized recovery transitions, with 24 design
scenarios. The owning record reports subsequent proposal acceptance. This was design,
not an implemented device adapter or physical operation.
[Lifecycle and scenarios](testing/LUF-0009a-UPDATE-RECOVERY-LIFECYCLE-2026-09-23.md).

### LUF-0008a Define release admission authority

Proposed separate target-owner release approval and Loader-owned signer enrollment,
revocation, freshness, generation, compatibility, offset and recovery checks. Existing
inspection syntax and nonempty signatures were explicitly insufficient for release
admission. The [backlog](../tasks/BACKLOG.md) records the accepted authority proposal;
real keys, artifacts, trusted production configuration and physical authority remained
missing. [Proposal and evidence](testing/LUF-0008a-RELEASE-AUTHORITY-2026-09-23.md).

### LUF-0007a Bound the candidate Trail release

Proposed one exact Trail/Windows/board/USB recovery boundary while excluding Display
from that proposal. The report records subsequent boundary acceptance, separate from
support or installation acceptance. An alternate explicit SDK-8 build and direct test
DLL invocation passed 63 groups at zero warnings/errors. The maintained runner had
failed on toolchain/launch-path constraints; that failure was preserved rather than
reported as a passing maintained command.
[Boundary, reproduction and limits](testing/LUF-0007a-V1-RELEASE-BOUNDARY-2026-09-23.md).

## 2026-09-09

### Establish implementation and documentation authority

Recorded workspace rules, canonical Loader ownership, the frozen predecessor and
separate documentation authorities. These governance changes did not enable device
operations. [Commit](https://github.com/Limited-Underground/Firmware-Loader/commit/b6676c5);
[architecture](ARCHITECTURE.md).

## 2026-08-31

### Move the public repository into Limited Underground

Recorded the organization move and Firmware-Loader repository name while preserving
repository identity, main history and Apache license detection. Administrative
publication changed no loader capability or readiness claim.
[Commit](https://github.com/Limited-Underground/Firmware-Loader/commit/7f65cba);
[status record](PROJECT_STATUS.md).

## 2026-08-17

### LUF-004A Expose read-only Trail candidate selection

Added one explicit file choice, read-only opening, sanitized output and lifecycle
clearing without retaining the local path. The baseline reached 63 deterministic
groups; signer trust, admission and all device mutations remained unavailable.
[Commit](https://github.com/Limited-Underground/Firmware-Loader/commit/761b538);
[historical acceptance boundary](../tasks/BACKLOG.md).

### LUF-004 Bind the Trail inspection provider

Registered the exact versioned Trail provider and project-owned bench target rule
with its pinned target-contract identity. The baseline reached 58 groups. Display
and signer trust stayed absent, with no physical-write or recovery capability.
[Commit](https://github.com/Limited-Underground/Firmware-Loader/commit/c3ce693);
[engineering evidence](PROJECT_STATUS.md).

## 2026-08-16

### LUF-003 Freeze the provider lifecycle

Added immutable provider registration, exact identity/generation checks,
revoke-before-close leases, close-once disposal and contained failed/reentrant/stale
transitions. The recorded baseline passed 52 deterministic groups; production
registries were empty at that milestone.
[Commit](https://github.com/Limited-Underground/Firmware-Loader/commit/ad1b167);
[lifecycle boundary](../tasks/BACKLOG.md).

### Publish the independent Apache-2.0 repository

Added Apache-2.0 licensing and recorded the independent public loader repository.
[License commit](https://github.com/Limited-Underground/Firmware-Loader/commit/eee3383);
[repository record commit](https://github.com/Limited-Underground/Firmware-Loader/commit/a24ca93).
Publication did not grant installation or release acceptance.

### LUF-002 Inspect product-bound offline candidates

Added exact three-entry canonical bundle inspection, bounded ZIP expansion, image
SHA-256 checks and stale/cross-product refusal, with caller stream restoration.
Signature presence was inspected; signer verification and installation admission
remained false. [Commit](https://github.com/Limited-Underground/Firmware-Loader/commit/2cfeda7);
[inspection architecture](ARCHITECTURE.md).

### LUF-001 Establish the shared chooser foundation

Created the .NET 8 WPF shell with exact Trail/Display choices and a single
revision-bound selection. Host/source-policy checks covered the foundation while
all operational capabilities stayed false. No hardware path was added.
[Initial commit](https://github.com/Limited-Underground/Firmware-Loader/commit/bdb586c);
[foundation acceptance](../tasks/BACKLOG.md).

using LimitedUnderground.FirmwareLoader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

// L7 step 5: the production qualification install path end to end, on the real writer adapter
// driven by a fake helper that simulates board A's 16 MB flash. A throwaway key stands in for the
// owner's key; no process is started, no port opened, no administrator folder created.
internal static class QualificationInstallTests
{
    internal static string? RepositoryRoot { get; set; }

    internal static IReadOnlyList<(string Name, Action Run)> All { get; } = new (string, Action)[]
    {
        ("Qualification inspection needs fresh consent before any helper call in either flow", InspectionNeedsConsent),
        ("L7 install: signed release on board A writes, verifies and boots", InstallsOnBoardA),
        ("L8 install: a restore release (generation 3) installs on a board at generation 2", RestoreFromGeneration2),
        ("L7 install: a different board is refused before any write", RefusesOtherBoard),
        ("L7 install: declining to set board A is refused before any write", RefusesWithoutPin),
        ("L7 install: wrong current firmware on the board is refused before any write", RefusesWrongCurrentFirmware),
        ("L7 install: a record changed after signing is refused before any write", RefusesChangedRecord),
        ("L7 install: a record for another key is refused before any write", RefusesOtherKey),
        ("L7 install: no board or two boards are refused", RefusesBoardCount),
        ("L7 install: unavailable release history gives storage advice before and during preflight", AdmissionStorageStops),
        ("L7 install: production session is labelled as a real write, not a simulation", ProductionLabel),
        ("L9 D-132 assignment rejects absent and invalid owner inputs", DailyAssignmentContract),
        ("L9 D-132 worker enforces the operator and exact per-board release pair", DailyBoardAndOperator),
        ("L9 assigned connections install and separately restore through the protected engine", AssignedInstallAndRestore),
        ("L9 assigned connection refuses missing assignment, bad store and substituted release", AssignedRefusals),
        ("L9 assigned connection returns uncertainty after failed startup and blocks another attempt", AssignedUncertainOutcome),
        ("Inspection stops with specific advice if the same board fails to return after restart", BoardReturnFailure),
        ("L9 tester flow: an unsupported board or one that stops answering is refused in plain words before any write", BoardProblemsArePlain),
        ("L9 tester flow: release refusals say nothing was written and name the support email", RefusalsNameSupport),
        ("L9 tester flow: worker status carries the next step and a support file without board identifiers", StatusCarriesNextStepAndSupportFile),
        ("L7 install: real bench preservation plan accepts only whole sectors in the app partition", BindingGeometry),
        ("L7 install: pinned helper digest and embedded key match the committed files", PinsMatchFiles),
        ("I-285 install: a board swapped on the same port at any step stops in plain words and gets nothing", SwappedBoardStopsInstall),
        ("I-285 install: a release signed for the earlier flash helper is refused in plain words before any board access", RefusesReleaseForEarlierHelper),
        ("I-285 install: a start-up log not attributed to the approved board is not verified", BootNotAttributedNotVerified),
    };

    private static void Require(bool ok, string what)
    {
        if (!ok) throw new InvalidOperationException("L7 install: " + what);
    }

    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private sealed class Bench : IDisposable
    {
        internal readonly string Root = Path.Combine(Path.GetTempPath(), "lu-l7-install-" + Guid.NewGuid().ToString("N"));
        internal readonly EsptoolHostUpdateAdapterTests.FakeHelper Helper = new();
        internal readonly IBenchBoard Board;
        internal readonly RSA Key = RSA.Create(3072);
        internal readonly LoaderSessionController Controller = new(LoaderProductionProviders.Factories);
        internal readonly QualificationBoardPin Pin;
        internal readonly byte[] Boot = Bytes(22_480, 1), Current = Bytes(604_944, 2), Candidate = Bytes(605_328, 3);
        internal readonly string Folder;
        internal HostOperationStore? Store;
        internal readonly string StoreRoot = Path.Combine(Path.GetTempPath(), "LUF.HostStore.Tests." + Guid.NewGuid().ToString("N"));
        internal byte[] Before;
        internal long Now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        internal Bench(Action<JsonObject>? change = null, bool sign = true, ulong generation = 2, ulong currentGeneration = 1, string? releaseHelperSha256 = null)
        {
            Directory.CreateDirectory(Root);
            Board = BenchFlash.CreateBoard(Helper);
            Pin = new QualificationBoardPin(Path.Combine(Root, "pin"), protect: false);
            Boot.CopyTo(Helper.Flash, 0);
            Current.CopyTo(Helper.Flash, (int)BenchFlash.AppOffset);
            Before = (byte[])Helper.Flash.Clone();
            Require(Controller.SelectProduct("opentrail"), "select product");
            var release = QualificationReleaseBuilder.Build(new QualificationInputs(Candidate, Current, Boot, "trail/8f3c18a test",
                generation, currentGeneration, 1, Now - 1000, releaseHelperSha256 ?? BenchFlash.HelperSha256));
            var node = JsonNode.Parse(release.Manifest)!.AsObject();
            node["publicKeyFingerprint"] = HostReleaseAdmission.Digest(Key.ExportSubjectPublicKeyInfo());
            var bytes = Encoding.UTF8.GetBytes(node.ToJsonString());
            var signature = Key.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            change?.Invoke(node);
            Folder = Path.Combine(Root, "release");
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(Path.Combine(Folder, "release.json"), Encoding.UTF8.GetBytes(node.ToJsonString()));
            File.WriteAllBytes(Path.Combine(Folder, "release.sig"), signature);
            File.WriteAllBytes(Path.Combine(Folder, "raw.bin"), release.RawImage);
            File.WriteAllBytes(Path.Combine(Folder, "padded.bin"), release.PaddedImage);
        }

        internal QualificationPrepared Prepare(bool acceptPin = true, byte[]? key = null,
            BoardCheckConsent consent = BoardCheckConsent.Granted) => Wait(QualificationInstaller.PrepareAsync(
            Controller, Folder, consent, Board, Pin, () => Store ??= HostOperationStore.CreateIsolatedTestStore(StoreRoot),
            BenchFlash.HelperSha256, new string('A', 64), key ?? Key.ExportSubjectPublicKeyInfo(), () => Now++, () => acceptPin, CancellationToken.None));

        internal QualificationOperationSession AssignedSession(Func<HostOperationStore>? openStore = null) =>
            new(Controller, Board, Pin, openStore ?? (() => Store ??= HostOperationStore.CreateIsolatedTestStore(StoreRoot)),
                BenchFlash.HelperSha256, Key.ExportSubjectPublicKeyInfo(), () => Now++);

        internal QualificationReleaseFiles SignedFiles(byte[] next, byte[] current, ulong generation, ulong currentGeneration)
        {
            var release = QualificationReleaseBuilder.Build(new QualificationInputs(next, current, Boot, "fixture",
                generation, currentGeneration, 1, Now - 1000, BenchFlash.HelperSha256));
            var node = JsonNode.Parse(release.Manifest)!.AsObject();
            node["publicKeyFingerprint"] = HostReleaseAdmission.Digest(Key.ExportSubjectPublicKeyInfo());
            var manifest = Encoding.UTF8.GetBytes(node.ToJsonString());
            var signature = Key.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            return new(manifest, signature, release.RawImage, release.PaddedImage);
        }

        internal bool NothingWritten => Helper.Flash.AsSpan().SequenceEqual(Before) && !Helper.Commands.Contains("write");

        public void Dispose()
        {
            Controller.Dispose(); Key.Dispose();
            if (Path.GetFileName(Root).StartsWith("lu-l7-install-", StringComparison.Ordinal)) Directory.Delete(Root, true);
            if (Directory.Exists(StoreRoot)) Directory.Delete(StoreRoot, true);
        }
    }

    private static byte[] Bytes(int length, int seed) { var b = new byte[length]; new Random(seed).NextBytes(b); return b; }

    private static void InspectionNeedsConsent()
    {
        using var bench = new Bench();
        var stopped = bench.Prepare(consent: BoardCheckConsent.Declined);
        Require(stopped.Workflow is null && stopped.Heading == "Board check cancelled" &&
            bench.Helper.Commands.Count == 0 && !bench.Pin.IsPinned, "declining cannot even discover or pin a board");

        Require(bench.Pin.TryPin(EsptoolHostUpdateAdapterTests.FakeHelper.ApprovedMac, new string('A', 64)), "test pin");
        var files = QualificationReleaseFiles.TryRead(bench.Folder)!;
        using var session = bench.AssignedSession();
        var refused = Wait(session.PrepareAsync(files, BoardCheckConsent.Declined, CancellationToken.None));
        Require(refused.Heading == "Board check cancelled" && !session.SelectBoard() &&
            Wait(session.ConfirmAndRunAsync()) is null && bench.Helper.Commands.Count == 0, "worker needs consent too");

        var ready = Wait(session.PrepareAsync(files, BoardCheckConsent.Granted, CancellationToken.None));
        Require(ready.CanChooseBoard && !ready.CanConfirm && Wait(session.ConfirmAndRunAsync()) is null &&
            bench.Helper.Commands.SequenceEqual(new[] { "list", "identify", "digests" }) &&
            bench.NothingWritten, "consent permits just the inspection");
        var checksum = bench.Helper.Calls.Single(call => call[0] == "digests");
        Require(checksum.Contains("--restart") && checksum[Array.IndexOf(checksum, "--spans") + 1].Split(',').Length == 2,
            "one MAC-bound connection reads both checksums before restart");
        session.Dispose();
        int calls = bench.Helper.Commands.Count;
        Require(bench.Prepare(consent: BoardCheckConsent.Declined).Workflow is null &&
            bench.Helper.Commands.Count == calls, "pin and previous consent cannot authorize a new attempt");
    }

    private static void InstallsOnBoardA()
    {
        using var bench = new Bench();
        var prepared = bench.Prepare();
        Require(prepared.Workflow is not null, "prepared: " + prepared.Heading + " " + prepared.Detail);
        var workflow = prepared.Workflow!;
        Require(workflow.Choices.Count == 1 && bench.NothingWritten, "one choice, nothing written yet");
        workflow.SelectedChoice = workflow.Choices[0];
        Require(workflow.CanConfirm && !workflow.CanStart, "confirmation needed: " + workflow.Heading + " / " + workflow.Detail);
        workflow.Confirmed = true;
        workflow.StartAsync().GetAwaiter().GetResult();
        Require(workflow.Heading == "Update verified", "verified: " + workflow.Heading + " / " + workflow.Detail);
        var padded = QualificationReleaseBuilder.Pad(bench.Candidate);
        Require(bench.Helper.Flash.AsSpan((int)BenchFlash.AppOffset, padded.Length).SequenceEqual(padded), "new image on the board");
        Require(bench.Helper.Flash.AsSpan(0, (int)BenchFlash.AppOffset).SequenceEqual(bench.Before.AsSpan(0, (int)BenchFlash.AppOffset)) &&
                bench.Helper.Flash.AsSpan((int)BenchFlash.AppOffset + padded.Length).SequenceEqual(bench.Before.AsSpan((int)BenchFlash.AppOffset + padded.Length)),
                "every other byte unchanged");
        Require(bench.Helper.Calls.Where(call => call[0] == "digests").Select(call => call.Contains("--restart"))
            .SequenceEqual(new[] { true, false, false }), "only inspection digests restart the existing firmware");
        Require(bench.Helper.Commands.Count(c => c == "write") == 1 && bench.Helper.Commands.Count(c => c == "boot") == 1, "one write, one boot");
        Require(bench.Store is not null && !bench.Store.HasUnresolvedOperation, "journal resolved");
    }

    private static void RestoreFromGeneration2()
    {
        using var bench = new Bench(generation: 3, currentGeneration: 2);
        var prepared = bench.Prepare();
        Require(prepared.Workflow is not null, "restore prepared: " + prepared.Heading + " " + prepared.Detail);
        var workflow = prepared.Workflow!;
        workflow.SelectedChoice = workflow.Choices[0];
        workflow.Confirmed = true;
        workflow.StartAsync().GetAwaiter().GetResult();
        Require(workflow.Heading == "Update verified", "restore verified: " + workflow.Heading + " / " + workflow.Detail);
        var padded = QualificationReleaseBuilder.Pad(bench.Candidate);
        Require(bench.Helper.Flash.AsSpan((int)BenchFlash.AppOffset, padded.Length).SequenceEqual(padded), "restore image on the board");
        Require(QualificationInstall.ObservedState(ParsedManifest(bench), "x", "y", BenchFlash.HelperSha256).Generation == 0,
            "a board whose app does not match is generation 0");
    }

    private static ProductionReleaseManifest ParsedManifest(Bench bench)
    {
        Require(ProductionReleaseManifest.TryParse(File.ReadAllBytes(Path.Combine(bench.Folder, "release.json")), out var m) && m is not null, "parse");
        return m!;
    }

    // Refusals that used to say "your test coordinator" now give the one support address (D-213).
    private static void RequireSupportEmail(string detail, string what) =>
        Require(detail.Contains("support at admin@limitedunderground.com", StringComparison.Ordinal) &&
            !detail.Contains("test coordinator", StringComparison.Ordinal), what + " names the support email: " + detail);

    private static void RefusesOtherBoard()
    {
        using var bench = new Bench();
        Require(bench.Pin.TryPin("00:11:22:33:44:55", new string('A', 64)), "pin another board");
        var prepared = bench.Prepare();
        Require(prepared.Workflow is null && prepared.Heading == "Not board A" && bench.NothingWritten, "other board refused");
        RequireSupportEmail(prepared.Detail, "other board refusal");
    }

    private static void RefusesWithoutPin()
    {
        using var bench = new Bench();
        var prepared = bench.Prepare(acceptPin: false);
        Require(prepared.Workflow is null && prepared.Heading == "Board A not set" && !bench.Pin.IsPinned && bench.NothingWritten, "no pin");
    }

    private static void RefusesWrongCurrentFirmware()
    {
        using var bench = new Bench();
        bench.Helper.Flash[(int)BenchFlash.AppOffset + 100] ^= 1;
        bench.Before = (byte[])bench.Helper.Flash.Clone();
        var prepared = bench.Prepare();
        Require(prepared.Workflow is null && prepared.Heading == "Release not admitted" && bench.NothingWritten, "wrong current firmware: " + prepared.Heading);
    }

    private static void RefusesChangedRecord()
    {
        using var bench = new Bench(change: node => node["sourceBuildId"] = "trail/changed after signing");
        var prepared = bench.Prepare();
        Require(prepared.Workflow is null && prepared.Heading == "Release not admitted" && bench.NothingWritten, "changed record: " + prepared.Heading);
    }

    private static void RefusesOtherKey()
    {
        using var bench = new Bench();
        using var other = RSA.Create(3072);
        var prepared = bench.Prepare(key: other.ExportSubjectPublicKeyInfo());
        Require(prepared.Workflow is null && prepared.Heading == "Release not signed for this Loader" && bench.NothingWritten, "other key");
    }

    private static void AdmissionStorageStops()
    {
        using var bench = new Bench();
        var workflow = bench.Prepare().Workflow!;
        using (var held = new FileStream(bench.Pin.StatePath + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            workflow.SelectedChoice = workflow.Choices[0];
            Require(!workflow.CanConfirm && workflow.Detail.Contains("release check history", StringComparison.Ordinal),
                "storage failure at selection");
            RequireSupportEmail(workflow.Detail, "storage failure at selection");
        }
        workflow.SelectedChoice = null;
        workflow.SelectedChoice = workflow.Choices[0];
        Require(workflow.CanConfirm, "storage available again");
        workflow.Confirmed = true;
        File.WriteAllText(bench.Pin.StatePath, "incomplete");
        workflow.Poll();
        Require(!workflow.Confirmed && !workflow.CanStart && workflow.Detail.Contains("release check history", StringComparison.Ordinal),
            "live storage failure clears confirmation");
        var refused = bench.Prepare();
        RequireNothingWrittenAndSupport(refused, "damaged admission storage");
        Require(bench.NothingWritten && refused.Detail.Contains("release check history", StringComparison.Ordinal) &&
            !refused.Detail.Contains("Windows date", StringComparison.Ordinal), "storage advice without clock rollback advice");
    }

    private static void RefusesBoardCount()
    {
        using var bench = new Bench();
        bench.Helper.Ports = Array.Empty<(string, int, int)>();
        var none = bench.Prepare();
        Require(none.Heading == "No board found", "no board");
        RequireSupportEmail(none.Detail, "no board refusal");
        bench.Helper.Ports = new[] { ("COM10", 0x303A, 0x1001), ("COM11", 0x303A, 0x1001) };
        Require(bench.Prepare().Heading == "More than one board connected", "two boards");
        Require(bench.NothingWritten && !bench.Helper.Commands.Contains("identify"), "nothing read or written");
    }

    private static void ProductionLabel()
    {
        using var bench = new Bench();
        var workflow = bench.Prepare().Workflow!;
        Require(workflow.IsProduction && !workflow.IsFixture && workflow.SessionLabel.StartsWith("QUALIFICATION RELEASE", StringComparison.Ordinal), "label");
    }

    private const string DailyOperator = "S-1-5-21-100-200-300-1001";

    private static byte[] MakeAssignment(params (string Board, string Install, string Restore)[] records) =>
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1,
            operatorSid = DailyOperator,
            boards = records.Select(record => new
            {
                fingerprint = record.Board,
                installManifestSha256 = record.Install,
                restoreManifestSha256 = record.Restore,
            }),
        });

    private static LoaderDailyAssignment ReadAssignment(params (string Board, string Install, string Restore)[] records)
    {
        Require(LoaderDailyAssignment.TryParse(MakeAssignment(records), out var assignment), "valid owner assignment");
        return assignment!;
    }

    private static void DailyAssignmentContract()
    {
        var first = (new string('A', 64), new string('B', 64), new string('C', 64));
        foreach (byte[]? invalid in new byte[]?[]
        {
            null,
            [],
            Encoding.UTF8.GetBytes("{\"schema\":1,\"operatorSid\":\"" + DailyOperator + "\"}"),
            MakeAssignment(),
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(MakeAssignment(first)).Replace(DailyOperator, "\\uD800")),
            MakeAssignment(("invalid fingerprint", first.Item2, first.Item3)),
            MakeAssignment(first, (first.Item1, new string('D', 64), new string('E', 64))),
            MakeAssignment(first, (new string('F', 64), first.Item2, new string('E', 64))),
            MakeAssignment((first.Item1, first.Item2, first.Item2)),
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(MakeAssignment(first)).Replace(DailyOperator, "S-1-5-18")),
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(MakeAssignment(first)).Replace("\"schema\":1", "\"schema\":1,\"schema\":1")),
        })
            Require(!LoaderDailyAssignment.TryParse(invalid, out var supplied) && supplied is null, "invalid assignment refused");

        var valid = ReadAssignment(first);
        Require(valid.AllowsOperator(DailyOperator) && !valid.AllowsOperator("S-1-5-21-100-200-300-1002"),
            "exact SID only");
    }

    private static void DailyBoardAndOperator()
    {
        using var bench = new Bench();
        var files = QualificationReleaseFiles.TryRead(bench.Folder)!;
        var restore = bench.SignedFiles(bench.Current, bench.Candidate, 3, 2);
        string installDigest = HostReleaseAdmission.Digest(files.Manifest);
        string restoreDigest = HostReleaseAdmission.Digest(restore.Manifest);
        string anotherBoard = new string('F', 64);
        var clock = ProductionAdmissionState.CreateIsolatedTestState(Path.Combine(bench.Root, "daily-clock"));
        var mac = bench.Board.MacOf(Wait(bench.Board.SelectAsync(
            Wait(bench.Board.FindBoardsAsync(CancellationToken.None)).Single(), CancellationToken.None)))!;
        string approvedBoard = QualificationBoardPin.MacDigest(mac);

        QualificationOperationSession Connect(LoaderDailyAssignment assignment, string sid = DailyOperator) =>
            new(bench.Controller, bench.Board, null,
                () => bench.Store ??= HostOperationStore.CreateIsolatedTestStore(bench.StoreRoot),
                BenchFlash.HelperSha256, bench.Key.ExportSubjectPublicKeyInfo(), () => bench.Now++,
                assignment, clock, sid);

        var valid = ReadAssignment((approvedBoard, installDigest, restoreDigest));
        int commands = bench.Helper.Commands.Count;
        using (var wrongUser = Connect(valid, "S-1-5-21-100-200-300-1002"))
        {
            var refused = Wait(wrongUser.PrepareAsync(files, BoardCheckConsent.Granted, CancellationToken.None));
            Require(refused.Heading == "Windows account not approved" &&
                bench.Helper.Commands.Count == commands && bench.Store is null, "wrong caller refused before store and board");
            RequireSupportEmail(refused.Detail, "wrong account refusal");
        }

        using (var wrongBoard = Connect(ReadAssignment((anotherBoard, installDigest, restoreDigest))))
            Require(Wait(wrongBoard.PrepareAsync(files, BoardCheckConsent.Granted, CancellationToken.None)).Heading == "Board not approved",
                "board outside approved list");

        using (var wrongRelease = Connect(ReadAssignment(
            (approvedBoard, new string('A', 64), new string('B', 64)), (anotherBoard, installDigest, restoreDigest))))
            Require(Wait(wrongRelease.PrepareAsync(files, BoardCheckConsent.Granted, CancellationToken.None)).Heading == "Release not approved for this board",
                "another approved board's exact release cannot be reused");

        Require(bench.NothingWritten && !bench.Pin.IsPinned, "no first-caller enrollment or write");
        using (var daily = Connect(valid))
        {
            var ready = Wait(daily.PrepareAsync(files, BoardCheckConsent.Granted, CancellationToken.None));
            Require(ready.CanChooseBoard && ready.BoardLabel?.StartsWith("Assigned board", StringComparison.Ordinal) == true &&
                daily.SelectBoard() && Wait(daily.ConfirmAndRunAsync())?.Heading == "Update verified",
                "named operator completes exact assigned update");
        }
        using (var daily = Connect(valid))
            Require(Wait(daily.PrepareAsync(restore, BoardCheckConsent.Granted, CancellationToken.None)).CanChooseBoard && daily.SelectBoard() &&
                Wait(daily.ConfirmAndRunAsync())?.Heading == "Update verified" &&
                bench.Helper.Flash.AsSpan((int)BenchFlash.AppOffset, bench.Current.Length).SequenceEqual(bench.Current),
                "day-two restore uses its separate pinned release");
    }

    private static void AssignedInstallAndRestore()
    {
        using var bench = new Bench();
        // The test provisions the pin as setup. The connection receives no pin or store methods.
        var fakeMac = bench.Board.MacOf(Wait(bench.Board.SelectAsync(
            Wait(bench.Board.FindBoardsAsync(CancellationToken.None)).Single(), CancellationToken.None)));
        Require(fakeMac is not null && bench.Pin.TryPin(fakeMac, new string('A', 64)), "assigned fixture board");
        var initial = QualificationReleaseFiles.TryRead(bench.Folder)!;
        using var first = bench.AssignedSession();
        using var second = bench.AssignedSession();
        var result = Wait(first.PrepareAsync(initial, BoardCheckConsent.Granted, CancellationToken.None));
        Require(result.CanChooseBoard && !result.CanConfirm && bench.NothingWritten, "prepare consumes no confirmation");
        Require(!second.SelectBoard() && Wait(second.ConfirmAndRunAsync()) is null, "second connection cannot use the first preparation");
        Require(Wait(first.ConfirmAndRunAsync()) is null && first.SelectBoard(), "confirmation needs explicit board selection");
        initial.Manifest[0] ^= 1;
        initial.Padded[0] ^= 1;
        Require(Wait(first.ConfirmAndRunAsync())?.Heading == "Update verified", "unchanged admitted bytes verify");
        Require(Wait(first.ConfirmAndRunAsync()) is null, "once only");
        Require(bench.Store is not null && !bench.Store.HasUnresolvedOperation, "trusted completion recorded");
        Require(bench.Helper.Flash.AsSpan((int)BenchFlash.AppOffset, bench.Candidate.Length).SequenceEqual(bench.Candidate),
            "verified install wrote exactly the original candidate");

        var restore = bench.SignedFiles(bench.Current, bench.Candidate, 3, 2);
        Require(Wait(second.PrepareAsync(restore, BoardCheckConsent.Granted, CancellationToken.None)).CanChooseBoard && second.SelectBoard(),
            "another connection prepares its own signed restore");
        Require(Wait(second.ConfirmAndRunAsync())?.Heading == "Update verified", "restore verifies separately");
        Require(bench.Helper.Flash.AsSpan((int)BenchFlash.AppOffset, bench.Current.Length).SequenceEqual(bench.Current) &&
            bench.Helper.Commands.Count(command => command == "write") == 2, "exact original restored in a second operation");
    }

    private static void AssignedRefusals()
    {
        using var bench = new Bench();
        var files = QualificationReleaseFiles.TryRead(bench.Folder)!;
        using var missing = bench.AssignedSession();
        var setupRequired = Wait(missing.PrepareAsync(files, BoardCheckConsent.Granted, CancellationToken.None));
        Require(setupRequired.Heading == "Assigned board setup required" &&
            !bench.Pin.IsPinned && !bench.Helper.Commands.Contains("identify"), "ordinary connection cannot set board A");
        RequireSupportEmail(setupRequired.Detail, "assigned setup refusal");

        var mac = bench.Board.MacOf(Wait(bench.Board.SelectAsync(
            Wait(bench.Board.FindBoardsAsync(CancellationToken.None)).Single(), CancellationToken.None)));
        Require(mac is not null && bench.Pin.TryPin(mac, new string('A', 64)), "assigned fixture board");
        int previousCommands = bench.Helper.Commands.Count;
        using var denied = bench.AssignedSession(() => throw new UnauthorizedAccessException("private denied path"));
        var blocked = Wait(denied.PrepareAsync(files, BoardCheckConsent.Granted, CancellationToken.None));
        Require(blocked.Heading == "Recovery storage unavailable" && !blocked.CanChooseBoard &&
            !blocked.Detail.Contains("private", StringComparison.Ordinal) && bench.Helper.Commands.Count == previousCommands,
            "untrusted storage refusal precedes board operations and hides diagnostics");

        using var replaced = bench.AssignedSession();
        files.Padded[0] ^= 1;
        var wrongRelease = Wait(replaced.PrepareAsync(files, BoardCheckConsent.Granted, CancellationToken.None));
        Require(wrongRelease.Heading == "Release not admitted" && !wrongRelease.CanChooseBoard &&
            !replaced.SelectBoard() && Wait(replaced.ConfirmAndRunAsync()) is null && bench.NothingWritten,
            "substituted release cannot select, confirm or write");

        var store = bench.Store!;
        using (var lease = store.TryAcquire())
        {
            Require(lease is not null && store.MarkUncertain(new string('B', 64)), "durable uncertainty fixture");
        }
        int beforeRecoveryRefusal = bench.Helper.Commands.Count;
        using var unresolved = bench.AssignedSession();
        Require(Wait(unresolved.PrepareAsync(QualificationReleaseFiles.TryRead(bench.Folder)!, BoardCheckConsent.Granted, CancellationToken.None)).Heading ==
            "Recovery review required" && store.HasUnresolvedOperation &&
            bench.Helper.Commands.Count == beforeRecoveryRefusal, "ordinary approval cannot clear uncertainty or reach the board");
    }

    private static void AssignedUncertainOutcome()
    {
        using var bench = new Bench();
        var mac = bench.Board.MacOf(Wait(bench.Board.SelectAsync(
            Wait(bench.Board.FindBoardsAsync(CancellationToken.None)).Single(), CancellationToken.None)));
        Require(mac is not null && bench.Pin.TryPin(mac, new string('A', 64)), "assigned fixture board");
        using var session = bench.AssignedSession();
        var release = QualificationReleaseFiles.TryRead(bench.Folder)!;
        Require(Wait(session.PrepareAsync(release, BoardCheckConsent.Granted, CancellationToken.None)).CanChooseBoard && session.SelectBoard(),
            "signed attempt prepared");
        bench.Helper.Healthy = false;
        var outcome = Wait(session.ConfirmAndRunAsync());
        Require(outcome is not null && outcome.Heading.StartsWith("Outcome unknown", StringComparison.Ordinal) &&
            !outcome.CanConfirm && bench.Store is { HasUnresolvedOperation: true },
            "failed startup is returned as uncertain and persists the original recovery requirement");
        Require(Wait(session.ConfirmAndRunAsync()) is null, "uncertain result cannot submit another write");
    }

    private static void RequireNothingWrittenAndSupport(QualificationPrepared prepared, string what)
    {
        Require(prepared.Workflow is null && prepared.Detail.Contains("Nothing was written", StringComparison.Ordinal), what + " says nothing was written: " + prepared.Detail);
        RequireSupportEmail(prepared.Detail, what);
    }

    private static void SwappedBoardStopsInstall()
    {
        // Before admission the first digest command checks both regions on one connection.
        using (var bench = new Bench())
        {
            bench.Helper.SwapOnCommand = "digests";
            var stopped = bench.Prepare();
            Require(stopped.Heading == "A different board answered" && bench.NothingWritten, "inspection checksums: " + stopped.Heading);
            RequireNothingWrittenAndSupport(stopped, "a different board answered");
        }
        // During the attempt: at the read-only pre-write check (digests #2; I-398: a no-write stop
        // with no unresolved record), at the write, at readback (digests #3), at boot.
        foreach (var (command, occurrence, written) in new[] { ("digests", 2, false), ("write", 1, false), ("digests", 3, true), ("boot", 1, true) })
        {
            using var bench = new Bench();
            var prepared = bench.Prepare();
            Require(prepared.Workflow is not null, "prepared: " + prepared.Heading);
            var workflow = prepared.Workflow!;
            workflow.SelectedChoice = workflow.Choices[0];
            workflow.Confirmed = true;
            bench.Helper.SwapOnCommand = command; bench.Helper.SwapOnOccurrence = occurrence;
            workflow.StartAsync().GetAwaiter().GetResult();
            string what = $"swap before {command} #{occurrence}";
            Require(workflow.Heading != "Update verified" && workflow.Detail.Contains("A different board answered", StringComparison.Ordinal),
                what + ": plain stop: " + workflow.Heading + " / " + workflow.Detail);
            Require(workflow.NextStep.Contains("Connect only the approved board", StringComparison.Ordinal), what + ": next step: " + workflow.NextStep);
            bool beforeWrite = command == "digests" && occurrence == 2;
            Require(beforeWrite ? workflow.NextStep.StartsWith("Nothing was written.", StringComparison.Ordinal) :
                workflow.Detail.Contains(written ? "The approved board was written before that" : "Nothing was written to either board", StringComparison.Ordinal),
                what + ": the stop says whether a write was confirmed: " + workflow.Detail + " / " + workflow.NextStep);
            Require(bench.Helper.Boots == 0, what + ": the swapped-in board was not reset or booted");
            Require(bench.Helper.Flash.AsSpan().SequenceEqual(bench.Before) != written, what + ": only the approved board was written, before the swap");
            Require(bench.Store is not null && bench.Store.HasUnresolvedOperation != beforeWrite,
                what + (beforeWrite ? ": a stop before any write leaves no unresolved record" : ": the attempt stays unresolved (fail closed)"));
        }
    }

    private static void RefusesReleaseForEarlierHelper()
    {
        // The release builder binds the helper digest; the one before I-285 is the realistic old value.
        using var bench = new Bench(releaseHelperSha256: "26094DB746986CC172A2BB12DB88FA17381BB29A324767568739D5A441DB37EF");
        var refused = bench.Prepare();
        Require(refused.Workflow is null && refused.Heading == "Release made for an earlier Loader", "plain heading: " + refused.Heading);
        RequireNothingWrittenAndSupport(refused, "release for the earlier helper");
        Require(bench.Helper.Commands.Count == 0 && !bench.Pin.IsPinned, "refused before any board access");
    }

    private static void BootNotAttributedNotVerified()
    {
        using var bench = new Bench();
        var prepared = bench.Prepare();
        Require(prepared.Workflow is not null, "prepared: " + prepared.Heading);
        var workflow = prepared.Workflow!;
        workflow.SelectedChoice = workflow.Choices[0];
        workflow.Confirmed = true;
        bench.Helper.BootMac = "";
        workflow.StartAsync().GetAwaiter().GetResult();
        Require(workflow.Heading != "Update verified" && bench.Store is not null && bench.Store.HasUnresolvedOperation,
            "unattributed start-up is not verified: " + workflow.Heading);
    }

    private static void BoardReturnFailure()
    {
        foreach (var step in new[] { "identify", "digests" })
        foreach (bool changed in new[] { false, true })
        {
            using var bench = new Bench();
            if (changed) bench.Helper.ReturnChangedOn = step;
            else bench.Helper.ReturnTimeoutOn = step;
            var stopped = bench.Prepare();
            RequireNothingWrittenAndSupport(stopped, step + " restart");
            Require(stopped.Heading == (changed ? "A different board answered" : "Board did not return after restart") &&
                (changed || stopped.Detail.Contains("original USB port", StringComparison.Ordinal)), stopped.Heading);
            Require(bench.NothingWritten && bench.Helper.Commands.Last() == step && bench.Board.CurrentSelection is null &&
                bench.Helper.Commands.Count == (step == "identify" ? 2 : 3), "restart failure ends inspection without retry");
        }
    }

    private static void BoardProblemsArePlain()
    {
        using (var bench = new Bench())
        {
            bench.Helper.Chip = "ESP32-C3";
            var other = bench.Prepare();
            Require(other.Workflow is null && other.Heading == "Board not supported" &&
                other.Detail.StartsWith("Nothing was written.", StringComparison.Ordinal) && bench.NothingWritten && !bench.Pin.IsPinned,
                "another Espressif board is named as unsupported: " + other.Heading);
        }
        // I-234: an ESP32-S3R8 Heltec V4, whether the helper refuses it or reports 8 MB PSRAM.
        foreach (bool helperRefuses in new[] { true, false })
        {
            using var bench = new Bench();
            if (helperRefuses) bench.Helper.NotSupported = true;
            else bench.Helper.Psram = "8MB";
            var r8 = bench.Prepare();
            Require(r8.Workflow is null && r8.Heading == "Board not supported" &&
                r8.Detail.StartsWith("Nothing was written.", StringComparison.Ordinal) && bench.NothingWritten && !bench.Pin.IsPinned &&
                bench.Helper.Commands.SequenceEqual(new[] { "list", "identify" }),
                "an 8 MB PSRAM board is named as unsupported (helper refuses " + helperRefuses + "): " + r8.Heading + " " + string.Join(",", bench.Helper.Commands));
        }
        foreach (var (command, timeLimit) in new[] { ("identify", false), ("identify", true), ("digests", false), ("digests", true) })
        {
            using var bench = new Bench();
            bench.Helper.FailCommand = command;
            bench.Helper.FailByTimeLimit = timeLimit;
            var stopped = bench.Prepare();
            Require(stopped.Heading == "Board did not respond" && bench.NothingWritten, $"{command} (time limit {timeLimit}): " + stopped.Heading);
            RequireNothingWrittenAndSupport(stopped, "board did not respond");
        }
        using (var bench = new Bench())
        {
            bench.Helper.FailCommand = "identify";
            bench.Helper.FailByTimeLimit = true;
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            bool passedThrough = false;
            try
            {
                _ = Wait(QualificationInstaller.PrepareAsync(bench.Controller, bench.Folder, BoardCheckConsent.Granted, bench.Board, bench.Pin,
                    () => bench.Store ??= HostOperationStore.CreateIsolatedTestStore(bench.StoreRoot), BenchFlash.HelperSha256,
                    new string('A', 64), bench.Key.ExportSubjectPublicKeyInfo(), () => bench.Now++, () => true, cancelled.Token));
            }
            catch (OperationCanceledException) { passedThrough = true; }
            Require(passedThrough && bench.NothingWritten && bench.Helper.Commands.Count == 0, "the caller's own cancellation is not reported as a board problem");
        }
    }

    private static void RefusalsNameSupport()
    {
        using (var bench = new Bench())
        {
            bench.Helper.Flash[(int)BenchFlash.AppOffset + 100] ^= 1;
            bench.Before = (byte[])bench.Helper.Flash.Clone();
            RequireNothingWrittenAndSupport(bench.Prepare(), "wrong current firmware");
        }
        using (var bench = new Bench(change: node => node["sourceBuildId"] = "trail/changed after signing"))
            RequireNothingWrittenAndSupport(bench.Prepare(), "changed record");
        using (var bench = new Bench())
        {
            using var other = RSA.Create(3072);
            RequireNothingWrittenAndSupport(bench.Prepare(key: other.ExportSubjectPublicKeyInfo()), "other key");
        }
        using (var bench = new Bench())
        {
            File.WriteAllText(Path.Combine(bench.Folder, "release.json"), "{}");
            var record = bench.Prepare();
            Require(record.Heading == "Release record not accepted", "unreadable record: " + record.Heading);
            RequireNothingWrittenAndSupport(record, "unreadable record");
        }
    }

    private static void StatusCarriesNextStepAndSupportFile()
    {
        using var bench = new Bench();
        var mac = bench.Board.MacOf(Wait(bench.Board.SelectAsync(
            Wait(bench.Board.FindBoardsAsync(CancellationToken.None)).Single(), CancellationToken.None)))!;
        Require(bench.Pin.TryPin(mac, new string('A', 64)), "assigned fixture board");
        using var session = bench.AssignedSession();
        var ready = Wait(session.PrepareAsync(QualificationReleaseFiles.TryRead(bench.Folder)!, BoardCheckConsent.Granted, CancellationToken.None));
        Require(ready.CanChooseBoard && ready.SupportFile.Length > 0 && session.SelectBoard(), "prepared status has a support file");
        bench.Helper.Healthy = false;
        var outcome = Wait(session.ConfirmAndRunAsync())!;
        Require(outcome.Heading.StartsWith("Outcome unknown", StringComparison.Ordinal) &&
            outcome.NextStep.StartsWith("Do not unplug", StringComparison.Ordinal) &&
            outcome.NextStep.Contains(LoaderUpdateWorkflow.SupportEmail, StringComparison.Ordinal), "uncertain outcome tells the tester what to do: " + outcome.NextStep);
        foreach (var text in new[] { outcome.Heading, outcome.Detail, outcome.ReleaseSummary, outcome.NextStep, outcome.SupportFile })
            Require(!text.Contains(mac, StringComparison.OrdinalIgnoreCase) && !text.Contains("COM10", StringComparison.Ordinal) &&
                !text.Contains(bench.Root, StringComparison.OrdinalIgnoreCase), "no board identifier or path in the tester status");
        Require(outcome.SupportFile.Contains("Status: Outcome unknown", StringComparison.Ordinal) &&
            outcome.SupportFile.Contains("Write started: yes", StringComparison.Ordinal), "support file records the stop: " + outcome.SupportFile);

        using var stream = new MemoryStream();
        DailyLoaderProtocol.WriteStatusAsync(stream, outcome, CancellationToken.None).GetAwaiter().GetResult();
        stream.Position = 0;
        Require(DailyLoaderProtocol.ReadStatusAsync(stream, CancellationToken.None).GetAwaiter().GetResult() == outcome,
            "the full status, with next step and support file, fits the worker reply limit");

        var own = LoaderSupportFile.ForMessage(DateTimeOffset.UnixEpoch, "v", "Board did not respond", "line one\nline two", false);
        Require(own.Contains("Status: Board did not respond", StringComparison.Ordinal) && own.Contains("Detail: line one line two", StringComparison.Ordinal) &&
            own.Contains("Write confirmed: no", StringComparison.Ordinal), "window-side support file keeps fixed one-line fields");
    }

    private static void BindingGeometry()
    {
        Require(QualificationInstall.BindingFor(new byte[8192]) is not null, "two sectors bind");
        Require(QualificationInstall.BindingFor(new byte[4095]) is null && QualificationInstall.BindingFor(new byte[0x4F1000]) is null, "partial or oversize refused");
        Require(QualificationInstall.TryParseChipIdentity("chip-md5:0x10000:604944:" + new string('A', 32), out var offset, out var length, out _) &&
                offset == 0x10000 && length == 604944, "identity parse");
        Require(!QualificationInstall.TryParseChipIdentity("chip-md5:0x10000:0:" + new string('A', 32), out _, out _, out _) &&
                !QualificationInstall.TryParseChipIdentity("md5:0x0:1:" + new string('A', 32), out _, out _, out _), "bad identity refused");
    }

    private static void PinsMatchFiles()
    {
        var root = RepositoryRoot ?? throw new InvalidOperationException("repository root not set");
        var helper = File.ReadAllBytes(Path.Combine(root, "tools", "flash-helper", "lu_flash_helper.py"));
        Require(Convert.ToHexString(SHA256.HashData(helper)) == BenchFlash.HelperSha256, "helper digest pin");
        Require(HostReleaseAdmission.Digest(ReleaseTrustAnchor.PublicKeySpki()) == ReleaseTrustAnchor.PublicKeySha256, "embedded key matches fingerprint");
        var lines = File.ReadAllLines(Path.Combine(root, ReleaseTrustAnchor.PublicKeyPemPath));
        Require(string.Concat(lines.Where(l => !l.StartsWith("-----", StringComparison.Ordinal))) == ReleaseTrustAnchor.PublicKeySpkiBase64, "embedded key equals PEM");
    }
}

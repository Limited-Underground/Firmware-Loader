using LimitedUnderground.FirmwareLoader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

// I-398: the reviewed administrator step that resolves an "outcome unknown" record from the
// approved board's own chip checksums. Fake helper (in-memory flash), isolated test store.
internal static class RecoveryRecordResolverTests
{
    internal static IReadOnlyList<(string Name, Action Run)> All { get; } = new (string, Action)[]
    {
        ("I-398 resolve: board still on the original image resolves and keeps a copy", OriginalResolves),
        ("I-398 resolve: board on the complete attempted update resolves", AttemptedResolves),
        ("I-398 resolve: partly written or unknown firmware keeps the record", UnknownFirmwareKeeps),
        ("I-398 resolve: another board, no board or two boards keep the record", WrongBoardKeeps),
        ("I-398 resolve: unsigned, foreign-key or unrelated releases keep the record", UnsignedReleasesKeep),
        ("I-398 resolve: nothing to resolve, busy store or existing report folder change nothing", Refusals),
        ("I-398 resolve: never writes, resets for a write or boots the board", NeverWrites),
        ("I-398 resolve: a changed byte in the erased tail of the original keeps the record", TailCorruptionKeeps),
        ("I-398 resolve: with two approved boards (or none) on the PC it refuses before any board command", OnlyOneApprovedBoard),
        ("I-398 resolve: command line refuses without elevation or with wrong arguments, and never ends without a code", CommandLineGate),
        ("I-398 resolve: only the exact argument shapes leave the window path", ArgumentRouting),
        ("I-398 resolve: an elevated administrator may read the tester assignment for this command only (bench r2 S5)", AdministratorReadsAssignment),
    };

    private static void TailCorruptionKeeps()
    {
        using var c = new Case();
        int tailEnd = (int)BenchFlash.AppOffset + QualificationReleaseBuilder.Pad(c.Original).Length;
        Require(c.Helper.Flash[tailEnd - 1] == 0xFF, "the fixture has an erased tail");
        c.Helper.Flash[tailEnd - 1] = 0x00;
        var result = c.Resolve(c.Restore);
        Require(result.Heading == "Board firmware not recognised" && c.Unresolved && !Directory.Exists(c.Report), result.Heading);
    }

    private static void OnlyOneApprovedBoard()
    {
        using var c = new Case();
        var other = QualificationBoardPin.MacDigest(EsptoolHostUpdateAdapterTests.FakeHelper.OtherMac);
        var two = c.Resolve(new[] { c.Restore }, new[] { c.Approved, other });
        Require(two.Code == 41 && two.Heading == "More than one approved board" && c.Unresolved, two.Heading);
        var none = c.Resolve(new[] { c.Restore }, Array.Empty<string>());
        Require(none.Code == 41 && c.Unresolved, none.Heading);
        Require(c.Helper.Commands.Count == 0 && !Directory.Exists(c.Report), "no board command and no report");
    }

    private static void CommandLineGate()
    {
        static int Run(string[] args, bool admin, Func<string[], Task<int>> elevated) =>
            RecoveryRecordResolver.RunAsync(args, () => admin, elevated).GetAwaiter().GetResult();
        int calls = 0;
        Task<int> Ok(string[] _) { calls++; return Task.FromResult(0); }
        string[] good = { RecoveryRecordResolver.Argument, "report", "release" };
        Require(Run(good, false, Ok) == 20 && calls == 0, "not elevated: exit 20, nothing run");
        foreach (var bad in new[] { new[] { RecoveryRecordResolver.Argument, "report" }, new[] { "--other", "a", "b" },
            new[] { RecoveryRecordResolver.Argument, "r", "a", "b", "c" } })
            Require(Run(bad, true, Ok) == 29, "wrong arguments: exit 29");
        Require(calls == 0, "nothing run for wrong arguments");
        Require(Run(good, true, Ok) == 0 && calls == 1, "elevated: runs");
        Require(Run(good, true, _ => throw new UnauthorizedAccessException()) == 22, "a throw becomes exit 22");
        Require(Run(good, true, _ => Task.FromException<int>(new FileNotFoundException())) == 22, "a faulted task becomes exit 22");
        Require(RecoveryRecordResolver.RunAsync(good, () => throw new InvalidOperationException(), Ok).GetAwaiter().GetResult() == 22,
            "a failing elevation check becomes exit 22");
    }

    private static void ArgumentRouting()
    {
        Require(LoaderCommandLine.ModeFor(Array.Empty<string>()) == LoaderStartMode.Window, "no arguments");
        Require(LoaderCommandLine.ModeFor(new[] { LoaderMachineSetup.Argument }) == LoaderStartMode.MachineSetup, "setup");
        Require(LoaderCommandLine.ModeFor(new[] { LoaderMachineSetup.Argument, "x" }) == LoaderStartMode.Window, "setup takes no extra argument");
        Require(LoaderCommandLine.ModeFor(new[] { DailyLoaderWorker.Argument }) == LoaderStartMode.DailyWorker, "worker");
        Require(LoaderCommandLine.ModeFor(new[] { RecoveryRecordResolver.Argument, "r", "a" }) == LoaderStartMode.ResolveRecoveryRecord, "resolve");
        Require(LoaderCommandLine.ModeFor(new[] { RecoveryRecordResolver.Argument }) == LoaderStartMode.ResolveRecoveryRecord, "resolve with too few arguments still exits with a code (29)");
        Require(LoaderCommandLine.ModeFor(new[] { "x", RecoveryRecordResolver.Argument }) == LoaderStartMode.Window, "only as the first argument");
    }

    // Bench r2 S5 (2026-12-16): the command runs as an elevated administrator, but the assignment
    // reader allowed only SYSTEM, so on every tester PC the command stopped with exit 22.
    private static void AdministratorReadsAssignment()
    {
        Require(MachineRecoveryStorePolicy.MayOpenDailyAssignment(true, false, false), "SYSTEM (the worker) may open it");
        Require(!MachineRecoveryStorePolicy.MayOpenDailyAssignment(false, true, false), "an administrator may not by default");
        Require(MachineRecoveryStorePolicy.MayOpenDailyAssignment(false, true, true), "an elevated administrator may, for the resolve command's read");
        Require(!MachineRecoveryStorePolicy.MayOpenDailyAssignment(false, false, true), "a standard user may not");
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "src", "LimitedUnderground.FirmwareLoader", "RecoveryRecordResolver.cs")))
            dir = Path.GetDirectoryName(dir);
        Require(dir is not null, "source found");
        var source = File.ReadAllText(Path.Combine(dir!, "src", "LimitedUnderground.FirmwareLoader", "RecoveryRecordResolver.cs"));
        Require(source.Contains("OpenDailyAssignment(out var file, out _, administratorRead: true)", StringComparison.Ordinal), "the resolve command asks for the administrator read");
        Require(source.Contains("{ return 42; }", StringComparison.Ordinal), "an unreadable assignment has its own exit code");
        var others = Directory.EnumerateFiles(Path.Combine(dir!, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.EndsWith("RecoveryRecordResolver.cs", StringComparison.Ordinal))
            .Where(p => File.ReadAllText(p).Contains("administratorRead: true", StringComparison.Ordinal)).ToArray();
        Require(others.Length == 0, "no other caller asks for the administrator read");
    }

    private static void Require(bool ok, string what) { if (!ok) throw new InvalidOperationException("I-398 resolve: " + what); }
    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();
    private static byte[] Bytes(int length, int seed) { var b = new byte[length]; new Random(seed).NextBytes(b); return b; }

    private sealed class Case : IDisposable
    {
        internal readonly string Root = Path.Combine(Path.GetTempPath(), "lu-i398-resolve-" + Guid.NewGuid().ToString("N"));
        internal readonly string StoreRoot = Path.Combine(Path.GetTempPath(), "LUF.HostStore.Tests." + Guid.NewGuid().ToString("N"));
        internal readonly EsptoolHostUpdateAdapterTests.FakeHelper Helper = new();
        internal readonly IBenchBoard Board;
        internal readonly RSA Key = RSA.Create(3072);
        internal readonly byte[] Boot = Bytes(22_480, 1), Original = Bytes(604_944, 2), Update = Bytes(605_328, 3);
        internal readonly QualificationReleaseFiles Install, Restore;
        internal readonly string RecordDigest;
        internal HostOperationStore Store;
        internal string Report => Path.Combine(Root, "report");

        internal Case(bool unresolved = true)
        {
            Directory.CreateDirectory(Root);
            Board = BenchFlash.CreateBoard(Helper);
            Boot.CopyTo(Helper.Flash, 0);
            // As written by esptool: the image, then the erased (0xFF) tail of its last sector.
            QualificationReleaseBuilder.Pad(Original).CopyTo(Helper.Flash, (int)BenchFlash.AppOffset);
            Install = Signed(Update, Original, 2, 1, Key);
            Restore = Signed(Original, Update, 3, 2, Key);
            RecordDigest = HostReleaseAdmission.Digest(QualificationReleaseBuilder.Pad(Original));
            Store = HostOperationStore.CreateIsolatedTestStore(StoreRoot);
            if (unresolved)
            {
                using (var lease = Store.TryAcquire()) Require(lease is not null && Store.MarkUncertain(RecordDigest), "unresolved record");
                Store = new HostOperationStore(StoreRoot);
            }
        }

        internal QualificationReleaseFiles Signed(byte[] next, byte[] current, ulong generation, ulong currentGeneration, RSA key)
        {
            var release = QualificationReleaseBuilder.Build(new QualificationInputs(next, current, Boot, "fixture",
                generation, currentGeneration, 1, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1000, BenchFlash.HelperSha256));
            var node = JsonNode.Parse(release.Manifest)!.AsObject();
            node["publicKeyFingerprint"] = HostReleaseAdmission.Digest(key.ExportSubjectPublicKeyInfo());
            var manifest = Encoding.UTF8.GetBytes(node.ToJsonString());
            return new(manifest, key.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pss), release.RawImage, release.PaddedImage);
        }

        internal string Approved => QualificationBoardPin.MacDigest(EsptoolHostUpdateAdapterTests.FakeHelper.ApprovedMac);

        internal RecoveryResolveResult Resolve(params QualificationReleaseFiles[] releases) => Resolve(releases, null);
        internal RecoveryResolveResult Resolve(QualificationReleaseFiles[] releases, string[]? approved) =>
            Wait(RecoveryRecordResolver.ResolveAsync(Store, Board, approved ?? new[] { Approved }, releases,
                Key.ExportSubjectPublicKeyInfo(), Report, new DateTimeOffset(2026, 12, 16, 16, 0, 0, TimeSpan.Zero), CancellationToken.None));

        internal bool Unresolved => new HostOperationStore(StoreRoot).HasUnresolvedOperation;

        public void Dispose()
        {
            Key.Dispose();
            if (Directory.Exists(Root)) Directory.Delete(Root, true);
            if (Directory.Exists(StoreRoot)) Directory.Delete(StoreRoot, true);
        }
    }

    private static void OriginalResolves()
    {
        using var c = new Case();
        var before = (byte[])c.Helper.Flash.Clone();
        var record = File.ReadAllBytes(Path.Combine(c.StoreRoot, HostOperationStore.JournalName));
        var result = c.Resolve(c.Install, c.Restore);
        Require(result.Resolved && result.Heading == "Record resolved", result.Heading + " / " + result.Detail);
        Require(!c.Unresolved, "record no longer unresolved");
        Require(File.ReadAllBytes(Path.Combine(c.Report, "uncertainty.json")).AsSpan().SequenceEqual(record), "exact copy of the old record kept");
        var report = File.ReadAllText(Path.Combine(c.Report, "resolution.txt"));
        Require(report.Contains("the original image (nothing was written)", StringComparison.Ordinal) && report.Contains("Release generation: 3", StringComparison.Ordinal), "report: " + report);
        Require(!report.Contains(EsptoolHostUpdateAdapterTests.FakeHelper.ApprovedMac, StringComparison.OrdinalIgnoreCase) &&
            !report.Contains("COM", StringComparison.Ordinal) && !report.Contains(c.Root, StringComparison.OrdinalIgnoreCase), "no MAC, port or path in the report");
        Require(c.Helper.Flash.AsSpan().SequenceEqual(before), "board unchanged");
        // The original alone (the restore release) is enough.
        using var d = new Case();
        Require(d.Resolve(d.Restore).Resolved && !d.Unresolved, "restore release alone");
    }

    private static void AttemptedResolves()
    {
        using var c = new Case();
        var padded = QualificationReleaseBuilder.Pad(c.Update);
        padded.CopyTo(c.Helper.Flash, (int)BenchFlash.AppOffset);
        var result = c.Resolve(c.Install);
        Require(result.Resolved && !c.Unresolved, result.Heading);
        Require(File.ReadAllText(Path.Combine(c.Report, "resolution.txt")).Contains("the attempted update (written completely)", StringComparison.Ordinal), "attempted named");
    }

    private static void UnknownFirmwareKeeps()
    {
        foreach (int cut in new[] { 4096, 300_000 })
        {
            using var c = new Case();
            QualificationReleaseBuilder.Pad(c.Update).AsSpan(0, cut).CopyTo(c.Helper.Flash.AsSpan((int)BenchFlash.AppOffset));
            var result = c.Resolve(c.Install, c.Restore);
            Require(!result.Resolved && result.Heading == "Board firmware not recognised" && result.Detail.EndsWith("The record was not changed.", StringComparison.Ordinal), result.Heading);
            Require(c.Unresolved && !Directory.Exists(c.Report), "record kept, no report");
        }
    }

    private static void WrongBoardKeeps()
    {
        using (var c = new Case())
        {
            var result = c.Resolve(new[] { c.Restore }, new[] { QualificationBoardPin.MacDigest(EsptoolHostUpdateAdapterTests.FakeHelper.OtherMac) });
            Require(result.Heading == "Board not approved" && c.Unresolved, result.Heading);
            Require(!c.Helper.Commands.Contains("digests"), "no checksum read of an unapproved board");
        }
        using (var c = new Case())
        {
            c.Helper.Ports = Array.Empty<(string, int, int)>();
            Require(c.Resolve(c.Restore).Heading == "No board found" && c.Unresolved, "no board");
        }
        using (var c = new Case())
        {
            c.Helper.Ports = new[] { ("COM10", 0x303A, 0x1001), ("COM3", 0x303A, 0x1001) };
            Require(c.Resolve(c.Restore).Heading == "More than one board connected" && c.Unresolved, "two boards");
        }
        using (var c = new Case())
        {
            c.Helper.SwapOnCommand = "digests";
            Require(c.Resolve(c.Restore).Heading == "A different board answered" && c.Unresolved, "swapped board");
        }
        using (var c = new Case())
        {
            c.Helper.FailCommand = "digests";
            Require(c.Resolve(c.Restore).Heading == "Board did not respond" && c.Unresolved, "board stopped answering");
        }
    }

    private static void UnsignedReleasesKeep()
    {
        using var c = new Case();
        using var other = RSA.Create(3072);
        var foreign = c.Signed(c.Original, c.Update, 3, 2, other);
        var tampered = c.Restore with { Signature = (byte[])c.Restore.Signature.Clone() };
        tampered.Signature[10] ^= 1;
        var swappedImage = c.Restore with { Raw = (byte[])c.Restore.Raw.Clone() };
        swappedImage.Raw[0] ^= 1;
        var unrelated = c.Signed(Bytes(500_000, 9), Bytes(500_000, 8), 4, 3, c.Key);
        foreach (var (release, what) in new[] { (foreign, "foreign key"), (tampered, "bad signature"), (swappedImage, "changed image"), (unrelated, "unrelated release") })
        {
            var result = c.Resolve(release);
            Require(result.Heading == "No matching signed release" && c.Unresolved, what + ": " + result.Heading);
        }
        Require(c.Helper.Commands.Count == 0, "no board command without a matching signed release");
    }

    private static void Refusals()
    {
        using (var c = new Case(unresolved: false))
            Require(c.Resolve(c.Restore).Heading == "Nothing to resolve", "no record");
        using (var c = new Case())
        {
            var holder = new HostOperationStore(c.StoreRoot);
            using (var lease = holder.TryAcquire())
            {
                Require(lease is not null, "other owner");
                Require(c.Resolve(c.Restore).Heading == "Recovery storage busy" && c.Helper.Commands.Count == 0, "busy store");
            }
        }
        using (var c = new Case())
        {
            Directory.CreateDirectory(c.Report);
            Require(c.Resolve(c.Restore).Heading == "Report folder already exists" && c.Unresolved && c.Helper.Commands.Count == 0, "existing report folder");
        }
    }

    private static void NeverWrites()
    {
        foreach (bool attempted in new[] { false, true })
        {
            using var c = new Case();
            if (attempted) QualificationReleaseBuilder.Pad(c.Update).CopyTo(c.Helper.Flash, (int)BenchFlash.AppOffset);
            var before = (byte[])c.Helper.Flash.Clone();
            c.Resolve(c.Install, c.Restore);
            Require(!c.Helper.Commands.Contains("write") && !c.Helper.Commands.Contains("boot") && c.Helper.Boots == 0, "read-only commands only: " + string.Join(",", c.Helper.Commands));
            Require(c.Helper.Flash.AsSpan().SequenceEqual(before), "flash unchanged");
        }
    }
}

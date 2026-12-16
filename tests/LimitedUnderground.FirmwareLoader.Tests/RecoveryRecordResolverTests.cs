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
    };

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
            Original.CopyTo(Helper.Flash, (int)BenchFlash.AppOffset);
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
        internal RecoveryResolveResult Resolve(QualificationReleaseFiles[] releases, Func<string, bool>? approved) =>
            Wait(RecoveryRecordResolver.ResolveAsync(Store, Board, approved ?? (f => f == Approved), releases,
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
            var result = c.Resolve(new[] { c.Restore }, _ => false);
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

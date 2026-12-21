using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LimitedUnderground.FirmwareLoader;

internal sealed record RecoveryResolveResult(int Code, string Heading, string Detail)
{
    internal bool Resolved => Code == 0;
}

// I-398: the reviewed administrator step that resolves an "outcome unknown" record without a hand
// edit. It never writes to the board. Under the operation store's exclusive lease it:
//   1. reads the unresolved record (it names the image the board held before the attempt);
//   2. accepts only owner-signed releases that name that image, either as their own image (the
//      original) or as the image they replace (the attempted update);
//   3. requires exactly one approved board on this PC (the record does not name its board, so with
//      two approved boards it could not tell which one the attempt used), identifies the one
//      connected board and requires it to be that board;
//   4. reads the chip checksum of the whole written area (the padded image, including its erased
//      tail) and requires it to equal one of those images;
//   5. keeps a copy of the record and a short report (no port, MAC or path) in a new folder;
//   6. only then marks that exact record complete.
// Anything else leaves the record as it is.
internal static class RecoveryRecordResolver
{
    internal const string Argument = "--resolve-recovery-record";

    internal static async Task<RecoveryResolveResult> ResolveAsync(HostOperationStore store, IBenchBoard board,
        IReadOnlyCollection<string> approvedBoards, IReadOnlyList<QualificationReleaseFiles> releases, byte[] trustedKey,
        string reportFolder, DateTimeOffset now, CancellationToken cancellation)
    {
        static RecoveryResolveResult No(int code, string heading, string detail) => new(code, heading, detail + " The record was not changed.");

        using var lease = store.TryAcquire();
        if (lease is null) return No(30, "Recovery storage busy", "Another Loader operation owns the recovery storage, or it cannot be verified.");
        var record = store.UnresolvedRecordBytes();
        string? expected = store.RecoveryDigest;
        if (record is null || expected is null) return No(31, "Nothing to resolve", "The recovery storage has no unresolved attempt.");
        if (approvedBoards.Count != 1)
            return No(41, approvedBoards.Count == 0 ? "No approved board" : "More than one approved board",
                "The record does not name its board, so this command needs exactly one approved board on this PC.");
        string approved = approvedBoards.Single();
        if (Directory.Exists(reportFolder) || File.Exists(reportFolder))
            return No(32, "Report folder already exists", "Choose a new folder for the copy of the record.");

        var candidates = new List<(string Kind, ulong Generation, uint Offset, byte[] Image)>();
        foreach (var files in releases)
        {
            var snapshot = files.Snapshot();
            if (snapshot is null || !SignedBy(snapshot, trustedKey, out var manifest) || manifest is null) continue;
            uint offset = checked((uint)manifest.Number("destinationOffset"));
            if (offset != BenchFlash.AppOffset) continue;
            if (manifest.Text("paddedImageSha256") == expected)
                candidates.Add(("original", manifest.Number("generation"), offset, snapshot.Padded));
            if (manifest.Text("recoveryImageDigest") == expected)
                candidates.Add(("attempted", manifest.Number("generation"), offset, snapshot.Padded));
        }
        if (candidates.Count == 0)
            return No(33, "No matching signed release", "None of the releases is signed by the owner's key and names the image this record was made for.");

        HostSelection selection;
        try
        {
            var ports = await board.FindBoardsAsync(cancellation).ConfigureAwait(false);
            if (ports.Count != 1) return No(34, ports.Count == 0 ? "No board found" : "More than one board connected", "Connect only the approved board.");
            selection = await board.SelectAsync(ports[0], cancellation).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or OperationCanceledException)
        { return No(35, "Board did not respond", "Check the cable and that no other program is using the board."); }
        var mac = board.MacOf(selection);
        if (mac is not { Length: 17 } || QualificationBoardPin.MacDigest(mac) != approved)
            return No(36, "Board not approved", "The connected board is not the approved board.");

        string? matched = null; ulong generation = 0; string imageSha = "";
        try
        {
            foreach (var (kind, gen, offset, image) in candidates)
            {
                // A-8 (#94): one MAC-bound read of both regions per connection; only the firmware area counts here.
                var (_, md5) = await board.ReadChecksumsAsync(selection, (0x0, 0x8000), (offset, (uint)image.Length), cancellation).ConfigureAwait(false);
                if (md5 is not null && md5 == HostRegionCheck.Md5Hex(image))
                { matched = kind; generation = gen; imageSha = HostReleaseAdmission.Digest(image); break; }
            }
        }
        catch (HostBoardChangedException) { return No(37, "A different board answered", "Connect only the approved board."); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or OperationCanceledException)
        { return No(35, "Board did not respond", "Check the cable and that no other program is using the board."); }
        if (matched is null)
            return No(38, "Board firmware not recognised", "The board's firmware area matches neither the original image nor the attempted update. It may be partly written: restore it with a signed release before resolving.");

        try
        {
            Directory.CreateDirectory(reportFolder);
            WriteNew(Path.Combine(reportFolder, "uncertainty.json"), record);
            WriteNew(Path.Combine(reportFolder, "resolution.txt"), Encoding.UTF8.GetBytes(string.Join("\n",
                "Limited Underground Firmware Loader - recovery record resolution",
                "Resolved (UTC): " + now.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                "Loader version: " + LoaderVersion(),
                "Board: the approved board (identity checked against this PC's assignment)",
                "Firmware area matched: " + (matched == "original" ? "the original image (the image the board held before the attempt; it may never have been overwritten, or it was written back)" : "the attempted update (written completely)"),
                "Release generation: " + generation,
                "Image SHA-256: " + imageSha,
                "Previous record kept as: uncertainty.json", "")));
            FlushDirectory(reportFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return No(39, "Copy of the record not saved", "The report folder could not be written."); }

        if (!store.ResolveReviewed(record))
            return No(40, "Recovery storage changed", "The record changed or could not be updated safely. A copy is in the report folder.");
        return new(0, "Record resolved", matched == "original"
            ? "The approved board holds its original firmware image (either nothing was overwritten or the original was written back). The attempt is closed; installs can run again."
            : "The approved board runs the complete attempted update. The attempt is closed; installs can run again.");
    }

    private static bool SignedBy(QualificationReleaseFiles files, byte[] trustedKey, out ProductionReleaseManifest? manifest)
    {
        manifest = null;
        try
        {
            if (!ProductionReleaseManifest.TryParse(files.Manifest, out var parsed) || parsed is null) return false;
            if (parsed.Text("publicKeyFingerprint") != HostReleaseAdmission.Digest(trustedKey)) return false;
            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(trustedKey, out _);
            if (!rsa.VerifyData(parsed.CanonicalBytes(), files.Signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)) return false;
            if (HostReleaseAdmission.Digest(files.Raw) != parsed.Text("rawImageSha256") || (ulong)files.Raw.LongLength != parsed.Number("rawImageLength") ||
                HostReleaseAdmission.Digest(files.Padded) != parsed.Text("paddedImageSha256") || (ulong)files.Padded.LongLength != parsed.Number("paddedImageLength"))
                return false;
            manifest = parsed;
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        { return false; }
    }

    // The copies must be durable before the record changes: flush the folder entry too.
    private static void FlushDirectory(string folder)
    {
        using var handle = CreateFileW(folder, 0x40000000 /* GENERIC_WRITE */, 7 /* share read, write, delete */, IntPtr.Zero,
            3 /* OPEN_EXISTING */, 0x02000000 /* FILE_FLAG_BACKUP_SEMANTICS */, IntPtr.Zero);
        if (handle.IsInvalid || !FlushFileBuffers(handle)) throw new IOException("report folder not flushed");
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FlushFileBuffers(Microsoft.Win32.SafeHandles.SafeFileHandle handle);

    private static void WriteNew(string path, byte[] bytes)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes); file.Flush(true);
    }

    private static string LoaderVersion() =>
        typeof(RecoveryRecordResolver).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            is [System.Reflection.AssemblyInformationalVersionAttribute v, ..] ? v.InformationalVersion : "unknown";

    // Entry point: run as an elevated administrator, with the approved board alone on the PC:
    //   LimitedUnderground.FirmwareLoader.exe --resolve-recovery-record <report folder> <release folder> [<release folder>]
    // Exit code 0 = resolved; any other code names the refusal and leaves the record unchanged.
    internal static Task<int> RunAsync(string[] args) => RunAsync(args, MachineRecoveryStorePolicy.IsElevatedAdministrator, RunElevatedAsync);

    internal static async Task<int> RunAsync(string[] args, Func<bool> isElevatedAdministrator, Func<string[], Task<int>> elevated)
    {
        try
        {
            if (args.Length is < 3 or > 4 || args[0] != Argument) return 29;
            if (!isElevatedAdministrator()) return 20;
            return await elevated(args).ConfigureAwait(false);
        }
        catch (Exception) { return 22; } // never end without an exit code
    }

    private static async Task<int> RunElevatedAsync(string[] args)
    {
        var releases = new List<QualificationReleaseFiles>();
        foreach (var folder in args.Skip(2))
            if (QualificationReleaseFiles.TryRead(folder) is { } files) releases.Add(files);
        var runtime = PackagedFlashRuntime.OpenInstalled();
        string helper = Path.Combine(AppContext.BaseDirectory, "flash-helper", "lu_flash_helper.py");
        if (runtime is null || !ProcessFlashHelperRunner.FileMatches(helper, BenchFlash.HelperSha256)) return 21;
        var board = BenchFlash.CreateBoard(new ProcessFlashHelperRunner(runtime.CreateHelperInstall(helper)));
        IReadOnlyCollection<string> approved;
        try { approved = ApprovedBoards(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return 42; }
        var store = MachineRecoveryStorePolicy.Open();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var result = await ResolveAsync(store, board, approved, releases, ReleaseTrustAnchor.PublicKeySpki(),
            Path.GetFullPath(args[1]), DateTimeOffset.UtcNow, limit.Token).ConfigureAwait(false);
        return result.Code;
    }

    // The approved boards on this PC: the daily assignment's boards and the qualification board A pin.
    private static IReadOnlyCollection<string> ApprovedBoards()
    {
        var approved = new HashSet<string>(StringComparer.Ordinal);
        if (MachineRecoveryStorePolicy.HasDailyState)
        {
            using var setup = MachineRecoveryStorePolicy.OpenDailyAssignment(out var file, out _, administratorRead: true);
            if (file.Length is > 0 and <= 32768)
            {
                var bytes = new byte[(int)file.Length];
                file.ReadExactly(bytes);
                if (LoaderDailyAssignment.TryParse(bytes, out var assignment) && assignment is not null)
                    approved.UnionWith(assignment.Boards);
            }
        }
        if (new QualificationBoardPin(QualificationBoardPin.RootPath).PinnedDigest() is { } pinned) approved.Add(pinned);
        return approved;
    }
}

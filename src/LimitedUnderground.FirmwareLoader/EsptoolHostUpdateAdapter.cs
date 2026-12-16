using System.IO;
using System.Text.Json;

namespace LimitedUnderground.FirmwareLoader;

// L7 step 1 (D-063): the real writer for the Heltec V4 bench board, through the separate esptool
// flash helper. Not wired into production: no update choice uses it until the production wiring
// change (L7 step 5). Design: chip MD5 of every span of the 16 MB layout before and after the
// write; only the written span may change; a write acknowledgement is never verification.
internal sealed record EsptoolBoardIdentity(string Port, string Mac);

// The board answered, but it is not the supported chip, built-in PSRAM and flash size (for example
// another Espressif board with the same USB ID, or an ESP32-S3R8 Heltec V4; I-234). Lets the tester flow say so instead of a generic stop.
internal sealed class UnsupportedBoardException() : IOException("not the supported board");

internal sealed class BoardReturnTimeoutException() : IOException("board did not return after restart");

internal sealed record EsptoolAdapterLimits(TimeSpan List, TimeSpan Identify, TimeSpan Digests, TimeSpan Write, TimeSpan Boot, int BootWatchSeconds)
{
    internal static EsptoolAdapterLimits Bench { get; } = new(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30),
        TimeSpan.FromSeconds(240), TimeSpan.FromSeconds(300), TimeSpan.FromSeconds(60), 30);
}

internal sealed class EsptoolHostUpdateAdapter : IBenchBoard
{
    internal const string AdapterName = "esptool-helper-v1";
    internal const string Target = "heltec_v4_bench";
    internal const string Model = "HTIT-WB32LAF V4.2";
    internal const int UsbVendor = 0x303A, UsbProduct = 0x1001;
    internal const uint AppOffset = 0x10000, AppEnd = 0x500000, FlashSize = 0x1000000, Sector = 0x1000;

    // Trail heltec_v4_bench partitions.csv (OTHP0/v1), complete and in order, covering all 16 MB.
    internal static readonly (uint Offset, uint Length)[] Layout =
    {
        (0x0, 0x8000), (0x8000, 0x1000), (0x9000, 0x2000), (0xB000, 0x2000), (0xD000, 0x3000),
        (AppOffset, AppEnd - AppOffset), (0x500000, 0x500000), (0xA00000, 0x500000), (0xF00000, 0x100000),
    };

    private readonly IFlashHelperRunner runner;
    private readonly EsptoolAdapterLimits limits;
    private readonly string? protectedImageDirectory;
    private readonly object gate = new();
    private HostSelection? selection;
    private ulong generation;
    private (uint Offset, uint Length)[]? spans;
    private string[]? before;
    private int writtenIndex = -1;
    private string? writtenSha256;
    private bool protectedMatched;
    private (HostSelection Selection, uint Offset, int Length)? prepared;

    internal EsptoolHostUpdateAdapter(IFlashHelperRunner runner, EsptoolAdapterLimits limits, string? protectedImageDirectory = null)
    {
        this.runner = runner; this.limits = limits;
        this.protectedImageDirectory = protectedImageDirectory;
    }

    public HostSelection? CurrentSelection { get { lock (gate) return selection; } }

    // Passive: lists ports without opening any. Only the board's own USB ID is offered.
    public async Task<IReadOnlyList<string>> FindBoardsAsync(CancellationToken cancellation)
    {
        var result = await Run(new[] { "list" }, limits.List, cancellation).ConfigureAwait(false);
        return result.GetProperty("ports").EnumerateArray()
            .Where(p => p.GetProperty("vid").ValueKind == JsonValueKind.Number && p.GetProperty("vid").GetInt32() == UsbVendor &&
                        p.GetProperty("pid").ValueKind == JsonValueKind.Number && p.GetProperty("pid").GetInt32() == UsbProduct)
            .Select(p => p.GetProperty("port").GetString() ?? "").Where(p => p.Length > 0).ToArray();
    }

    // After inspection consent, identify the chip, MAC and flash size and request a normal restart.
    public async Task<HostSelection> SelectAsync(string port, CancellationToken cancellation)
    {
        lock (gate) selection = null;
        var result = await Run(new[] { "identify", "--port", port }, limits.Identify, cancellation).ConfigureAwait(false);
        // I-234: an ESP32-S3R8 (8 MB PSRAM) uses pins the V4 firmware drives; only the R2 is supported.
        if (result.GetProperty("chip").GetString() != "ESP32-S3" || result.GetProperty("flash").GetString() != "16MB" ||
            !result.TryGetProperty("psram", out var psram) || psram.ValueKind != JsonValueKind.String || psram.GetString() != "2MB")
            throw new UnsupportedBoardException();
        var mac = result.GetProperty("mac").GetString() ?? "";
        if (mac.Length != 17) throw new InvalidDataException("board identity");
        lock (gate)
        {
            selection = new HostSelection(new EsptoolBoardIdentity(port, mac), ++generation, Target, Model, AdapterName);
            spans = null; before = null; writtenIndex = -1; writtenSha256 = null; protectedMatched = false; prepared = null;
            return selection;
        }
    }

    internal static (uint Offset, uint Length)[] SpansFor(uint offset, int length)
    {
        if (offset != AppOffset || length <= 0 || length % Sector != 0 || (ulong)length > AppEnd - AppOffset)
            throw new ArgumentException("the image must start at the app offset and be whole sectors inside the app partition");
        var list = new List<(uint, uint)>();
        foreach (var span in Layout)
        {
            if (span.Offset != AppOffset) { list.Add(span); continue; }
            list.Add((AppOffset, (uint)length));
            if ((uint)length < span.Length) list.Add((AppOffset + (uint)length, span.Length - (uint)length));
        }
        return list.ToArray();
    }

    // I-398: the read-only baseline (chip MD5 of every span) is taken here, before the engine's
    // uncertainty marker, so a board that vanished or changed after confirmation stops as no-write.
    public async Task PrepareWriteAsync(HostSelection expected, uint offset, int length, CancellationToken cancellation)
    {
        var board = Expect(expected);
        var layout = SpansFor(offset, length);
        lock (gate) { spans = null; before = null; writtenIndex = -1; writtenSha256 = null; prepared = null; }
        var original = await Digests(board, layout, cancellation).ConfigureAwait(false);
        lock (gate)
        {
            if (!ReferenceEquals(selection, expected)) throw new InvalidOperationException("selection changed");
            spans = layout; before = original; writtenIndex = Array.FindIndex(layout, s => s.Offset == offset);
            prepared = (expected, offset, length);
        }
    }

    public async Task WriteAsync(HostSelection expected, uint offset, byte[] image, int maximumChunk, CancellationToken cancellation)
    {
        var board = Expect(expected);
        if (maximumChunk <= 0) throw new ArgumentOutOfRangeException(nameof(maximumChunk));
        lock (gate)
        {
            // Only the exact prepared selection, offset and length may write; the baseline is consumed once.
            if (prepared is not { } p || !ReferenceEquals(p.Selection, expected) || p.Offset != offset || p.Length != image.Length)
                throw new InvalidOperationException("write not prepared");
            prepared = null;
        }
        string folder = protectedImageDirectory ?? Path.Combine(Path.GetTempPath(), "lu-loader-flash");
        if (protectedImageDirectory is null) Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".bin");
        bool created = false;
        try
        {
            using (var stage = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                await stage.WriteAsync(image, CancellationToken.None).ConfigureAwait(false);
                stage.Flush(true);
            }
            // The worker supplies its pinned private directory. Hold the staged bytes open
            // through the helper invocation so later opens cannot modify or replace them.
            using var pin = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            var result = await RunBound(board, new[] { "write", "--port", board.Port, "--mac", board.Mac, "--offset", "0x" + offset.ToString("X"), "--file", file },
                limits.Write, cancellation).ConfigureAwait(false);
            if (result.GetProperty("md5").GetString() != HostRegionCheck.Md5Hex(image) ||
                result.GetProperty("offset").GetInt64() != offset || result.GetProperty("length").GetInt64() != image.Length)
                throw new InvalidDataException("write check");
            lock (gate) writtenSha256 = HostReleaseAdmission.Digest(image);
        }
        finally { if (created) { try { File.Delete(file); } catch (Exception) { } } }
    }

    public async Task<HostRegionCheck> ReadbackAsync(HostSelection expected, uint offset, int length, CancellationToken cancellation)
    {
        var board = Expect(expected);
        (uint Offset, uint Length)[] layout; string[] original; int index;
        lock (gate)
        {
            if (spans is null || before is null || writtenSha256 is null || writtenIndex < 0 ||
                spans[writtenIndex] != (offset, (uint)length)) throw new InvalidOperationException("no matching write");
            layout = spans; original = before; index = writtenIndex;
        }
        var after = await Digests(board, layout, cancellation).ConfigureAwait(false);
        bool same = true;
        for (int i = 0; i < layout.Length; i++) if (i != index && after[i] != original[i]) same = false;
        lock (gate) protectedMatched = same;
        return new HostRegionCheck(after[index], same);
    }

    public async Task<HostBootResult> BootAsync(HostSelection expected, CancellationToken cancellation)
    {
        var board = Expect(expected);
        string? digest; bool protectedOk;
        lock (gate) { digest = writtenSha256; protectedOk = protectedMatched; }
        if (digest is null) throw new InvalidOperationException("no verified write");
        var result = await RunBound(board, new[] { "boot", "--port", board.Port, "--mac", board.Mac, "--seconds", limits.BootWatchSeconds.ToString() },
            limits.Boot, cancellation).ConfigureAwait(false);
        // I-285: the start-up log is read on a new connection after the reset. It counts only when
        // the helper attributes it to the approved board (the port's USB serial number is its MAC).
        bool attributed = result.TryGetProperty("boot_mac", out var bootMac) && bootMac.ValueKind == JsonValueKind.String &&
            string.Equals(bootMac.GetString(), board.Mac, StringComparison.Ordinal);
        bool healthy = result.GetProperty("loaded").GetBoolean() && result.GetProperty("healthy").GetBoolean() && attributed;
        // Adapter-asserted identity: the app runs from the written offset and passed its own boot
        // self-check (bootloader line plus self-check line, or Trail's lu_ident line, Trail PR #245),
        // after the chip checksum of the written region matched the admitted image.
        return new HostBootResult(healthy ? digest : "", healthy, protectedOk);
    }

    // Check both regions on one MAC-bound connection, with one restart after the reads.
    public async Task<(string? Boot, string? App)> ReadChecksumsAsync(HostSelection selection,
        (uint Offset, uint Length) boot, (uint Offset, uint Length) app, CancellationToken cancellation)
    {
        var board = Expect(selection);
        (uint Offset, uint Length)[] regions = [boot, app];
        if (regions.Any(r => r.Length == 0 || (ulong)r.Offset + r.Length > FlashSize)) return (null, null);
        var hashes = await Digests(board, regions, cancellation, restart: true).ConfigureAwait(false);
        return (hashes[0], hashes[1]);
    }

    public string? MacOf(HostSelection selection)
    {
        lock (gate) return ReferenceEquals(selection, this.selection) && selection.Identity is EsptoolBoardIdentity board ? board.Mac : null;
    }

    private EsptoolBoardIdentity Expect(HostSelection expected)
    {
        lock (gate)
        {
            if (selection is null || !ReferenceEquals(expected, selection) || expected.Identity is not EsptoolBoardIdentity board)
                throw new InvalidOperationException("selection changed");
            return board;
        }
    }

    private async Task<string[]> Digests(EsptoolBoardIdentity board, (uint Offset, uint Length)[] layout,
        CancellationToken cancellation, bool restart = false)
    {
        string list = string.Join(",", layout.Select(s => "0x" + s.Offset.ToString("X") + ":0x" + s.Length.ToString("X")));
        string[] arguments = ["digests", "--port", board.Port, "--mac", board.Mac, "--spans", list];
        if (restart) arguments = [.. arguments, "--restart"];
        var result = await RunBound(board, arguments, limits.Digests, cancellation).ConfigureAwait(false);
        var items = result.GetProperty("spans").EnumerateArray().ToArray();
        if (items.Length != layout.Length) throw new InvalidDataException("digest count");
        var digests = new string[layout.Length];
        for (int i = 0; i < layout.Length; i++)
        {
            var md5 = items[i].GetProperty("md5").GetString() ?? "";
            if (items[i].GetProperty("offset").GetInt64() != layout[i].Offset || items[i].GetProperty("length").GetInt64() != layout[i].Length ||
                md5.Length != 32 || !md5.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F')) throw new InvalidDataException("digest");
            digests[i] = md5;
        }
        return digests;
    }

    private static bool Flag(FlashHelperResult result, string name) =>
        result.Json.ValueKind == JsonValueKind.Object &&
        result.Json.TryGetProperty(name, out var flag) && flag.ValueKind == JsonValueKind.True;

    private async Task<JsonElement> Run(string[] arguments, TimeSpan limit, CancellationToken cancellation)
    {
        var result = await runner.RunAsync(arguments, limit, cancellation).ConfigureAwait(false);
        if (Flag(result, "board_changed")) throw new HostBoardChangedException();
        if (Flag(result, "port_return_timeout")) throw new BoardReturnTimeoutException();
        if (Flag(result, "board_not_supported")) throw new UnsupportedBoardException();
        if (result.ExitCode != 0 || !result.Json.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException("flash helper refused");
        return result.Json;
    }

    // I-285: every step after selection (digests, write, boot) reopens the port, so each one is
    // bound to the board approved at selection. The helper checks the MAC on that same connection
    // before anything else and sends a different board nothing; the reply must also name the
    // approved MAC. Either failure ends this selection: no later step can run without a new one.
    private async Task<JsonElement> RunBound(EsptoolBoardIdentity board, string[] arguments, TimeSpan limit, CancellationToken cancellation)
    {
        var result = await runner.RunAsync(arguments, limit, cancellation).ConfigureAwait(false);
        bool changed = Flag(result, "board_changed");
        bool timedOut = Flag(result, "port_return_timeout");
        if (!changed && !timedOut && result.ExitCode == 0 && result.Json.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
        {
            if (result.Json.TryGetProperty("mac", out var mac) && mac.ValueKind == JsonValueKind.String &&
                string.Equals(mac.GetString(), board.Mac, StringComparison.Ordinal)) return result.Json;
            changed = true;
        }
        if (!changed && !timedOut) throw new InvalidOperationException("flash helper refused");
        lock (gate)
        {
            if (selection?.Identity is EsptoolBoardIdentity current && ReferenceEquals(current, board))
            {
                selection = null; spans = null; before = null; writtenIndex = -1; writtenSha256 = null; protectedMatched = false;
            }
        }
        if (!changed) throw new BoardReturnTimeoutException();
        throw new HostBoardChangedException();
    }
}

// Neutral names for the bench writer facts other code needs (the release builder), so that only
// this reviewed file names the flashing tool.
internal static class BenchFlash
{
    // SHA-256 of tools/flash-helper/lu_flash_helper.py, the copy shipped next to the Loader.
    // A test checks it equals the committed file; the runner refuses any other helper.
    internal const string HelperSha256 = "9FA7117E5FACE9530507D69C8DA28B98BF48B6F1984B16C66F82AA7C7C655DD1";
    internal static IBenchBoard CreateBoard(IFlashHelperRunner runner, string? protectedImageDirectory = null) =>
        new EsptoolHostUpdateAdapter(runner, EsptoolAdapterLimits.Bench, protectedImageDirectory);

    internal const string AdapterName = EsptoolHostUpdateAdapter.AdapterName;
    internal const string Target = EsptoolHostUpdateAdapter.Target;
    internal const uint AppOffset = EsptoolHostUpdateAdapter.AppOffset, AppEnd = EsptoolHostUpdateAdapter.AppEnd;
    internal const uint FlashSize = EsptoolHostUpdateAdapter.FlashSize, Sector = EsptoolHostUpdateAdapter.Sector;
    internal static (uint Offset, uint Length)[] Layout => EsptoolHostUpdateAdapter.Layout;
    internal static EsptoolAdapterLimits Limits => EsptoolAdapterLimits.Bench;
    internal static (uint Offset, uint Length)[] SpansFor(uint offset, int length) => EsptoolHostUpdateAdapter.SpansFor(offset, length);

    // LU-WRITER-PROFILE-V1: its SHA-256 is the release record's writerProfileDigest (L7 step 2).
    internal static byte[] WriterProfile(string helperSha256)
    {
        if (helperSha256.Length != 64 || !helperSha256.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F'))
            throw new ArgumentException("helper digest");
        var limits = EsptoolAdapterLimits.Bench;
        return QualificationReleaseBuilder.Json(w =>
        {
            w.WriteString("format", "LU-WRITER-PROFILE-V1");
            w.WriteString("adapter", EsptoolHostUpdateAdapter.AdapterName);
            w.WriteString("esptool", "5.3.1");
            w.WriteString("helperSha256", helperSha256);
            w.WriteString("chip", "ESP32-S3");
            w.WriteNumber("usbVendor", EsptoolHostUpdateAdapter.UsbVendor);
            w.WriteNumber("usbProduct", EsptoolHostUpdateAdapter.UsbProduct);
            w.WriteNumber("flashSize", EsptoolHostUpdateAdapter.FlashSize);
            w.WriteNumber("appOffset", EsptoolHostUpdateAdapter.AppOffset);
            w.WriteNumber("sector", EsptoolHostUpdateAdapter.Sector);
            w.WriteNumber("attempts", 1);
            w.WriteString("verification", "chip-md5-every-span-before-and-after");
            w.WriteNumber("writeSeconds", (long)limits.Write.TotalSeconds);
            w.WriteNumber("digestSeconds", (long)limits.Digests.TotalSeconds);
            w.WriteNumber("bootSeconds", (long)limits.Boot.TotalSeconds);
        });
    }
}

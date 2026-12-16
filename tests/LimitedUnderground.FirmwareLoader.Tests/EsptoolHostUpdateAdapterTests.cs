using LimitedUnderground.FirmwareLoader;
using System.Security.Cryptography;
using System.Text.Json;

// L7 step 1: the esptool writer adapter against a fake flash helper that simulates the board's
// 16 MB flash in memory and computes real MD5 digests. No process is started, no port opened.
internal static class EsptoolHostUpdateAdapterTests
{
    internal static IReadOnlyList<(string Name, Action Run)> All { get; } = new (string, Action)[]
    {
        ("L7 writer layout covers the whole 16 MB flash in order", LayoutCoversFlash),
        ("L7 writer finds only the board's own USB ID", FindsOnlyBoardUsbId),
        ("L7 writer verified path: chip MD5 matches and protected spans are unchanged", VerifiedPath),
        ("L7 writer refuses misaligned or partial-sector images before any command", RefusesBadImageShape),
        ("L7 writer refuses a write whose chip MD5 does not match", RefusesWriteMismatch),
        ("L7 writer reports a changed protected span", ReportsChangedProtectedSpan),
        ("L7 writer boot without the self-check is not healthy", BootWithoutSelfCheck),
        ("L7 writer refuses a replaced selection without a command", RefusesReplacedSelection),
        ("L7 writer refuses a helper refusal and a wrong chip", RefusesHelperRefusal),
        ("I-234 an ESP32-S3R8 or an unreported PSRAM size is not a supported board", RefusesOtherPsram),
        ("L7 flash helper output must be exactly one JSON object line", HelperOutputIsOneLine),
        ("L7 flash helper runner refuses files that do not match their pins", RunnerRefusesUnpinnedFiles),
        ("L7 engine verification compares the chip MD5 with the admitted image", EngineComparesMd5),
        ("I-285 every reopen after selection names the approved board", EveryReopenNamesApprovedBoard),
        ("I-285 a board swapped on the same port is refused at each step and gets nothing", SwappedBoardRefusedAtEachStep),
        ("I-285 a reply from a different board is refused even if the helper accepted it", ReplyFromDifferentBoardRefused),
        ("I-285 a start-up log not attributed to the approved board is not healthy", BootNotAttributedIsNotHealthy),
        ("I-398 a board gone before the first write fails in preparation and gets no write", VanishedBeforeWriteFailsInPreparation),
        ("I-398 a write needs the exact preparation and uses it once", WriteNeedsExactPreparation),
    };

    private static void VanishedBeforeWriteFailsInPreparation()
    {
        foreach (bool byTime in new[] { false, true })
        {
            var (helper, adapter, selection) = Board();
            var before = (byte[])helper.Flash.Clone();
            helper.FailCommand = "digests"; helper.FailByTimeLimit = byTime;
            Throws(() => Wait(adapter.PrepareWriteAsync(selection, 0x10000, Image().Length, CancellationToken.None)), "preparation fails");
            Require(helper.Commands.SequenceEqual(new[] { "identify", "digests" }), "only read-only commands were sent");
            Require(helper.Flash.AsSpan().SequenceEqual(before) && helper.Boots == 0, "flash unchanged, no boot");
            Throws(() => Wait(adapter.WriteAsync(selection, 0x10000, Image(), 65536, CancellationToken.None)), "no write without a preparation");
            Require(!helper.Commands.Contains("write"), "no write command");
        }
    }

    private static void WriteNeedsExactPreparation()
    {
        var (helper, adapter, selection) = Board();
        var image = Image();
        Throws(() => Wait(adapter.WriteAsync(selection, 0x10000, image, 65536, CancellationToken.None)), "unprepared");
        Wait(adapter.PrepareWriteAsync(selection, 0x10000, image.Length - 4096, CancellationToken.None));
        Throws(() => Wait(adapter.WriteAsync(selection, 0x10000, image, 65536, CancellationToken.None)), "prepared for another length");
        Wait(adapter.PrepareWriteAsync(selection, 0x10000, image.Length, CancellationToken.None));
        Wait(adapter.WriteAsync(selection, 0x10000, image, 65536, CancellationToken.None));
        Throws(() => Wait(adapter.WriteAsync(selection, 0x10000, image, 65536, CancellationToken.None)), "preparation used once");
        Require(helper.Commands.Count(c => c == "write") == 1, "one write");
    }

    private static void Require(bool ok, string what)
    {
        if (!ok) throw new InvalidOperationException("L7 writer: " + what);
    }

    private static void Throws(Action action, string what)
    {
        try { action(); }
        catch (Exception) { return; }
        throw new InvalidOperationException("L7 writer: expected refusal: " + what);
    }

    // I-398: the engine always prepares (read-only checks) before it writes.
    private static async Task PrepWrite(IHostUpdateAdapter adapter, HostSelection selection, uint offset, byte[] image, int chunk, CancellationToken cancellation)
    {
        await adapter.PrepareWriteAsync(selection, offset, image.Length, cancellation).ConfigureAwait(false);
        await adapter.WriteAsync(selection, offset, image, chunk, cancellation).ConfigureAwait(false);
    }

    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();
    private static void Wait(Task task) => task.GetAwaiter().GetResult();

    internal sealed class FakeHelper : IFlashHelperRunner
    {
        internal readonly byte[] Flash = new byte[EsptoolHostUpdateAdapter.FlashSize];
        internal readonly List<string> Commands = new();
        internal string Chip = "ESP32-S3";
        // I-234: the built-in PSRAM the helper reports (null: an older helper that does not report it).
        internal string? Psram = "2MB";
        internal bool NotSupported;
        internal bool Healthy = true;
        internal bool CorruptWrite;
        internal bool TouchNvsOnWrite;
        internal bool Refuse;
        // L9: make one command fail as an unplugged or busy board would: refused, or past its time limit.
        internal string? FailCommand;
        internal bool FailByTimeLimit;
        internal string? ReturnTimeoutOn;
        internal string? ReturnChangedOn;
        internal (string Port, int Vid, int Pid)[] Ports = { ("COM10", 0x303A, 0x1001), ("COM15", 0x04E8, 0x6860) };
        // I-285: the board now on the port (made-up MACs only; see the publication-safety allow-list).
        internal const string ApprovedMac = "02:00:00:00:00:01", OtherMac = "02:00:00:00:00:02";
        internal string Mac = ApprovedMac;
        // Swap the board on the same port just before this occurrence of this command.
        internal string? SwapOnCommand;
        internal int SwapOnOccurrence = 1;
        // A reply naming another board although the helper accepted the step.
        internal string? EchoMac;
        // The board the start-up log was attributed to (the port's USB serial number); "" = none.
        internal string? BootMac;
        internal readonly List<string[]> Calls = new();
        internal int Boots;

        internal FakeHelper() { new Random(7).NextBytes(Flash); }

        public Task<FlashHelperResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan limit, CancellationToken cancellation)
        {
            Commands.Add(arguments[0]);
            Calls.Add(arguments.ToArray());
            if (arguments[0] == SwapOnCommand && Commands.Count(c => c == SwapOnCommand) == SwapOnOccurrence) Mac = OtherMac;
            if (arguments[0] == ReturnTimeoutOn || arguments[0] == ReturnChangedOn)
                return Task.FromResult(new FlashHelperResult(1, JsonSerializer.SerializeToElement(new
                {
                    ok = false, port_return_timeout = arguments[0] == ReturnTimeoutOn, board_changed = arguments[0] == ReturnChangedOn
                })));
            if (arguments[0] == FailCommand)
            {
                if (FailByTimeLimit) throw new OperationCanceledException("helper time limit");
                return Task.FromResult(new FlashHelperResult(1, JsonSerializer.SerializeToElement(new { ok = false, error = "port" })));
            }
            string Arg(string name) => arguments[arguments.ToList().IndexOf(name) + 1];
            object reply;
            // The real helper reads the MAC on the same connection before anything else and
            // gives a different board nothing (lu_flash_helper.py, connect).
            if (arguments[0] is "digests" or "write" or "boot")
            {
                if (!arguments.Contains("--mac")) throw new InvalidOperationException("bound step without --mac");
                if (Arg("--mac") != Mac)
                    return Task.FromResult(new FlashHelperResult(1, JsonSerializer.SerializeToElement(
                        new { ok = false, board_changed = true, error = "a different board answered on this port" })));
            }
            string echo = EchoMac ?? Mac;
            if (Refuse) reply = new { ok = false, error = "refused" };
            else if (NotSupported && arguments[0] != "list") reply = new { ok = false, board_not_supported = true, error = "not the supported board: PSRAM code 1" };
            else switch (arguments[0])
            {
                case "list":
                    reply = new { ok = true, ports = Ports.Select(p => new { port = p.Port, vid = p.Vid, pid = p.Pid, serial = "x" }).ToArray() };
                    break;
                case "identify": reply = new { ok = true, chip = Chip, mac = Mac, psram = Psram, flash = "16MB" }; break;
                case "digests":
                    reply = new { ok = true, spans = Arg("--spans").Split(',').Select(s =>
                    {
                        var p = s.Split(':'); int o = Convert.ToInt32(p[0], 16), n = Convert.ToInt32(p[1], 16);
                        return new { offset = o, length = n, md5 = Convert.ToHexString(MD5.HashData(Flash.AsSpan(o, n))) };
                    }).ToArray(), mac = echo };
                    break;
                case "write":
                    var image = File.ReadAllBytes(Arg("--file"));
                    int at = Convert.ToInt32(Arg("--offset"), 16);
                    image.CopyTo(Flash, at);
                    if (CorruptWrite) Flash[at + 5] ^= 1;
                    if (TouchNvsOnWrite) Flash[0xD000] ^= 1;
                    reply = new { ok = true, offset = at, length = image.Length, md5 = Convert.ToHexString(MD5.HashData(Flash.AsSpan(at, image.Length))), mac = echo };
                    break;
                case "boot": Boots++; reply = new { ok = true, loaded = true, healthy = Healthy, lines = 40, mac = echo, boot_mac = BootMac ?? echo }; break;
                default: throw new InvalidOperationException("unknown command");
            }
            var json = JsonSerializer.SerializeToElement(reply);
            return Task.FromResult(new FlashHelperResult(Refuse ? 1 : 0, json));
        }
    }

    private static (FakeHelper Helper, EsptoolHostUpdateAdapter Adapter, HostSelection Selection) Board()
    {
        var helper = new FakeHelper();
        var adapter = new EsptoolHostUpdateAdapter(helper, EsptoolAdapterLimits.Bench);
        var selection = Wait(adapter.SelectAsync("COM10", CancellationToken.None));
        return (helper, adapter, selection);
    }

    private static byte[] Image(int sectors = 3)
    {
        var image = new byte[sectors * 4096];
        new Random(11).NextBytes(image);
        return image;
    }

    private static void LayoutCoversFlash()
    {
        foreach (int length in new[] { 4096, 0x123000, (int)(EsptoolHostUpdateAdapter.AppEnd - EsptoolHostUpdateAdapter.AppOffset) })
        {
            var spans = EsptoolHostUpdateAdapter.SpansFor(EsptoolHostUpdateAdapter.AppOffset, length);
            ulong cursor = 0;
            foreach (var span in spans) { Require(span.Offset == cursor && span.Length > 0, "contiguous spans"); cursor += span.Length; }
            Require(cursor == EsptoolHostUpdateAdapter.FlashSize, "whole flash covered");
            Require(spans.Count(s => s.Offset == EsptoolHostUpdateAdapter.AppOffset && s.Length == length) == 1, "one write span");
        }
    }

    private static void FindsOnlyBoardUsbId()
    {
        var adapter = new EsptoolHostUpdateAdapter(new FakeHelper(), EsptoolAdapterLimits.Bench);
        var boards = Wait(adapter.FindBoardsAsync(CancellationToken.None));
        Require(boards.Count == 1 && boards[0] == "COM10", "only 303A:1001");
        Require(adapter.CurrentSelection is null, "finding boards selects nothing");
    }

    private static void VerifiedPath()
    {
        var (helper, adapter, selection) = Board();
        Require(selection.Adapter == EsptoolHostUpdateAdapter.AdapterName && selection.Target == "heltec_v4_bench", "selection facts");
        var image = Image();
        Wait(PrepWrite(adapter, selection, 0x10000, image, 65536, CancellationToken.None));
        var check = Wait(adapter.ReadbackAsync(selection, 0x10000, image.Length, CancellationToken.None));
        Require(check.RegionMd5 == HostRegionCheck.Md5Hex(image) && check.ProtectedSpansMatch, "region and protected spans");
        var boot = Wait(adapter.BootAsync(selection, CancellationToken.None));
        Require(boot.Healthy && boot.ProtectedStateMatches && boot.ImageDigest == HostReleaseAdmission.Digest(image), "boot evidence");
        Require(string.Join(",", helper.Commands) == "identify,digests,write,digests,boot", "command order");
    }

    private static void RefusesBadImageShape()
    {
        foreach (var (offset, length) in new[] { (0x10000u, 4095), (0x10001u, 4096), (0x0u, 4096), (0x10000u, 0x4F1000) })
        {
            var (helper, adapter, selection) = Board();
            Throws(() => Wait(PrepWrite(adapter, selection, offset, new byte[length], 65536, CancellationToken.None)), "bad shape");
            Require(helper.Commands.SequenceEqual(new[] { "identify" }), "no command before shape check");
        }
    }

    private static void RefusesWriteMismatch()
    {
        var (helper, adapter, selection) = Board();
        helper.CorruptWrite = true;
        Throws(() => Wait(PrepWrite(adapter, selection, 0x10000, Image(), 65536, CancellationToken.None)), "md5 mismatch");
        Throws(() => Wait(adapter.ReadbackAsync(selection, 0x10000, Image().Length, CancellationToken.None)), "no verification after a failed write");
    }

    private static void ReportsChangedProtectedSpan()
    {
        var (helper, adapter, selection) = Board();
        helper.TouchNvsOnWrite = true;
        var image = Image();
        Wait(PrepWrite(adapter, selection, 0x10000, image, 65536, CancellationToken.None));
        var check = Wait(adapter.ReadbackAsync(selection, 0x10000, image.Length, CancellationToken.None));
        Require(check.RegionMd5 == HostRegionCheck.Md5Hex(image) && !check.ProtectedSpansMatch, "nvs change detected");
        Require(!Wait(adapter.BootAsync(selection, CancellationToken.None)).ProtectedStateMatches, "boot carries the protected result");
    }

    private static void BootWithoutSelfCheck()
    {
        var (helper, adapter, selection) = Board();
        helper.Healthy = false;
        var image = Image();
        Wait(PrepWrite(adapter, selection, 0x10000, image, 65536, CancellationToken.None));
        Wait(adapter.ReadbackAsync(selection, 0x10000, image.Length, CancellationToken.None));
        var boot = Wait(adapter.BootAsync(selection, CancellationToken.None));
        Require(!boot.Healthy && boot.ImageDigest == "", "no identity without health");
    }

    private static void RefusesReplacedSelection()
    {
        var (helper, adapter, selection) = Board();
        var copy = selection with { };
        Throws(() => Wait(PrepWrite(adapter, copy, 0x10000, Image(), 65536, CancellationToken.None)), "equal-looking copy");
        var newer = Wait(adapter.SelectAsync("COM10", CancellationToken.None));
        Require(newer.Generation > selection.Generation, "new generation");
        Throws(() => Wait(PrepWrite(adapter, selection, 0x10000, Image(), 65536, CancellationToken.None)), "stale selection");
        Require(helper.Commands.SequenceEqual(new[] { "identify", "identify" }), "no write command");
    }

    private static void RefusesHelperRefusal()
    {
        var helper = new FakeHelper { Chip = "ESP32" };
        var adapter = new EsptoolHostUpdateAdapter(helper, EsptoolAdapterLimits.Bench);
        Throws(() => Wait(adapter.SelectAsync("COM10", CancellationToken.None)), "wrong chip");
        Require(adapter.CurrentSelection is null, "nothing selected");
        var (board, boardAdapter, selection) = Board();
        board.Refuse = true;
        Throws(() => Wait(PrepWrite(boardAdapter, selection, 0x10000, Image(), 65536, CancellationToken.None)), "helper refusal");
    }

    // I-234: an ESP32-S3R8 Heltec V4 (8 MB PSRAM) uses GPIO33-37 for PSRAM and the V4 firmware drives
    // GPIO36. The helper refuses it itself; the Loader also refuses any identify reply that does not
    // name the 2 MB PSRAM, so an older helper that does not report it fails closed.
    private static void RefusesOtherPsram()
    {
        foreach (var psram in new[] { "8MB", "4MB", "16MB", "0MB", "2mb", "", null })
        {
            var helper = new FakeHelper { Psram = psram };
            var adapter = new EsptoolHostUpdateAdapter(helper, EsptoolAdapterLimits.Bench);
            ThrowsUnsupported(() => Wait(adapter.SelectAsync("COM10", CancellationToken.None)), "PSRAM " + (psram ?? "not reported"));
            Require(adapter.CurrentSelection is null && helper.Commands.SequenceEqual(new[] { "identify" }), "nothing selected, nothing else sent");
        }
        var refused = new FakeHelper { NotSupported = true };
        var refusing = new EsptoolHostUpdateAdapter(refused, EsptoolAdapterLimits.Bench);
        ThrowsUnsupported(() => Wait(refusing.SelectAsync("COM10", CancellationToken.None)), "helper board_not_supported reply");
        Require(refusing.CurrentSelection is null, "nothing selected after the helper's refusal");
    }

    private static void ThrowsUnsupported(Action action, string what)
    {
        try { action(); }
        catch (UnsupportedBoardException) { return; }
        catch (Exception ex) { throw new InvalidOperationException("L7 writer: expected not supported for " + what + ", got " + ex.GetType().Name); }
        throw new InvalidOperationException("L7 writer: expected not supported for " + what);
    }

    private static void HelperOutputIsOneLine()
    {
        Require(FlashHelperOutput.Parse("{\"ok\":true}\r\n").GetProperty("ok").GetBoolean(), "one line accepted");
        foreach (var bad in new[] { "", "{\"ok\":true}\n{\"ok\":true}\n", "[1]", "not json", "{\"ok\":true} trailing" })
            Throws(() => FlashHelperOutput.Parse(bad), "bad output " + bad);
    }

    private static void RunnerRefusesUnpinnedFiles()
    {
        var folder = Path.Combine(Path.GetTempPath(), "lu-l7-pin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, "helper.py");
            File.WriteAllText(file, "print('x')");
            var right = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
            Require(ProcessFlashHelperRunner.FileMatches(file, right), "pinned file matches");
            Require(!ProcessFlashHelperRunner.FileMatches(file, new string('0', 64)), "wrong pin refused");
            Require(!ProcessFlashHelperRunner.FileMatches(Path.Combine(folder, "missing.exe"), right), "missing file refused");
            var runner = new ProcessFlashHelperRunner(new FlashHelperInstall(Path.Combine(folder, "missing.exe"), right, file, right));
            Throws(() => Wait(runner.RunAsync(new[] { "list" }, TimeSpan.FromSeconds(5), CancellationToken.None)), "unpinned interpreter");
            Throws(() => Wait(runner.RunAsync(new[] { "list" }, TimeSpan.FromMinutes(11), CancellationToken.None)), "unbounded limit");
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void EngineComparesMd5()
    {
        var image = Image();
        Require(HostRegionCheck.Of(image, true).RegionMd5 == Convert.ToHexString(MD5.HashData(image)), "digest form");
        var altered = (byte[])image.Clone(); altered[0] ^= 1;
        Require(HostRegionCheck.Of(altered, true).RegionMd5 != HostRegionCheck.Md5Hex(image), "altered image differs");
    }

    private static void EveryReopenNamesApprovedBoard()
    {
        var (helper, adapter, selection) = Board();
        var image = Image();
        Wait(PrepWrite(adapter, selection, 0x10000, image, 65536, CancellationToken.None));
        Wait(adapter.ReadbackAsync(selection, 0x10000, image.Length, CancellationToken.None));
        Wait(adapter.BootAsync(selection, CancellationToken.None));
        Require(adapter.MacOf(selection) == FakeHelper.ApprovedMac, "selection holds the approved MAC");
        foreach (var call in helper.Calls.Skip(1))
        {
            int at = Array.IndexOf(call, "--mac");
            Require(at > 0 && call[at + 1] == FakeHelper.ApprovedMac, call[0] + " names the approved board");
        }
        Require(helper.Calls.Count == 5, "all four bound steps ran");
    }

    private static void SwappedBoardRefusedAtEachStep()
    {
        // Calls after selection: digests (before), write, digests (readback), boot; plus the two checksums read in one inspection.
        foreach (var (command, occurrence, step) in new[] { ("digests", 1, "write"), ("write", 1, "write"), ("digests", 2, "readback"), ("boot", 1, "boot"), ("digests", 1, "checksum") })
        {
            var (helper, adapter, selection) = Board();
            var before = (byte[])helper.Flash.Clone();
            helper.SwapOnCommand = command; helper.SwapOnOccurrence = occurrence;
            var image = Image();
            bool refused = false;
            try
            {
                if (step == "checksum") Wait(adapter.ReadChecksumsAsync(selection, (0, 0x8000), (0x10000, 4096), CancellationToken.None));
                else
                {
                    Wait(PrepWrite(adapter, selection, 0x10000, image, 65536, CancellationToken.None));
                    Wait(adapter.ReadbackAsync(selection, 0x10000, image.Length, CancellationToken.None));
                    Wait(adapter.BootAsync(selection, CancellationToken.None));
                }
            }
            catch (HostBoardChangedException) { refused = true; }
            string what = $"swap before {command} #{occurrence}";
            Require(refused, what + ": refused as a different board");
            Require(adapter.CurrentSelection is null && adapter.MacOf(selection) is null, what + ": selection ended");
            Require(helper.Boots == 0, what + ": no reset or boot");
            bool written = !helper.Flash.AsSpan().SequenceEqual(before);
            Require(written == (step is "readback" or "boot"), what + ": the swapped-in board got nothing; only an earlier step wrote");
            int calls = helper.Commands.Count;
            Throws(() => Wait(adapter.WriteAsync(selection, 0x10000, image, 65536, CancellationToken.None)), what + ": no later write");
            Throws(() => Wait(adapter.BootAsync(selection, CancellationToken.None)), what + ": no later boot");
            Require(helper.Commands.Count == calls, what + ": no command after the refusal");
        }
    }

    private static void BootNotAttributedIsNotHealthy()
    {
        foreach (var other in new[] { "", FakeHelper.OtherMac })
        {
            var (helper, adapter, selection) = Board();
            helper.BootMac = other;
            var image = Image();
            Wait(PrepWrite(adapter, selection, 0x10000, image, 65536, CancellationToken.None));
            Wait(adapter.ReadbackAsync(selection, 0x10000, image.Length, CancellationToken.None));
            var boot = Wait(adapter.BootAsync(selection, CancellationToken.None));
            Require(!boot.Healthy && boot.ImageDigest == "", "start-up log of '" + other + "' is not the approved board's");
        }
    }

    private static void ReplyFromDifferentBoardRefused()
    {
        var (helper, adapter, selection) = Board();
        var before = (byte[])helper.Flash.Clone();
        helper.EchoMac = FakeHelper.OtherMac;
        bool refused = false;
        try { Wait(PrepWrite(adapter, selection, 0x10000, Image(), 65536, CancellationToken.None)); }
        catch (HostBoardChangedException) { refused = true; }
        Require(refused && adapter.CurrentSelection is null, "reply naming another board ends the selection");
        Require(helper.Commands.SequenceEqual(new[] { "identify", "digests" }) && helper.Flash.AsSpan().SequenceEqual(before), "no write");
        var (missing, missingAdapter, missingSelection) = Board();
        missing.EchoMac = "";
        Throws(() => Wait(missingAdapter.ReadChecksumsAsync(missingSelection, (0, 0x8000), (0x10000, 4096), CancellationToken.None)), "reply without the approved MAC");
    }
}

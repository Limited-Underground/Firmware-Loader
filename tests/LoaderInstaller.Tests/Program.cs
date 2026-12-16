using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LimitedUnderground.FirmwareLoader.Setup;

if (args is ["--probe-common-application-data"])
{
    Console.Write(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
    return 0;
}

// Invoke the installer workflow in process through an inert host. These fixtures never
// start the setup executable, invoke provisioning scripts or reach a device adapter.
if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]) || !Directory.Exists(args[0]))
    throw new InvalidOperationException("Specify an existing absolute host evidence directory.");

var cases = new (string Name, Action<PackageFixture> Run)[]
{
    ("restricted provisioning child resolves Windows ProgramData", ProvisioningKnownFolder),
    ("restricted provisioning child locates the unregistered desktop runtime without a GUI", ProvisioningNativeRuntimeEnvironment),
    ("unexpected provisioning failure reports the redacted setup detail", ProvisioningFailureDetail),
    ("non-administrator refused before changes", NonAdministrator),
    ("missing payload file refused before changes", MissingFile),
    ("altered same-size payload refused before changes", AlteredFile),
    ("unlisted payload file refused before changes", ExtraFile),
    ("pinned empty runtime file stages as empty", EmptyRuntimeFile),
    ("empty runtime file with the wrong digest is refused", WrongEmptyRuntimeDigest),
    ("empty required runtime file is refused", EmptyRequiredRuntimeFile),
    ("empty non-runtime file is refused", EmptyNonRuntimeFile),
    ("wrong outer manifest digest refused before changes", WrongDigest),
    ("unsafe payload record refused before changes", UnsafePath),
    ("missing assignment stops setup with guidance", MissingAssignment),
    ("malformed assignment refusal is passed through", MalformedAssignment),
    ("conflicting assignment requires explicit replacement", ConflictingAssignment),
    ("same-input rerun keeps protected state and staged app identity", SameInputs),
    ("verified payload denies a concurrent writer during staging", PinnedDuringStaging),
    ("overlapping installation and task changes refuse until the first setup returns", OverlappingSetup),
    ("paired upgrade requires both previous package inputs and a verified manifest", UpgradeInputs),
    ("paired upgrade checks both trees and refuses a busy worker before moving files", UpgradeBlocked),
    ("paired upgrade publishes the whole verified app and retains the previous one", UpgradePair),
    ("paired upgrade restores the old tree if publication fails", InterruptedUpgrade),
    ("uninstall removes task and retains protected state", Uninstall),
};

int failures = 0;
for (int index = 0; index < cases.Length; index++)
{
    var test = cases[index];
    try
    {
        var folder = Path.Combine(args[0], $"case-{index + 1:00}");
        Directory.CreateDirectory(folder);
        test.Run(new PackageFixture(folder));
        Console.WriteLine($"PASS: {test.Name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"FAIL: {test.Name}: {ex.Message}");
    }
}

if (failures != 0) return 1;
Console.WriteLine($"PASS: {cases.Length} installer workflow fixture groups; injected host, no installer execution.");
return 0;

static void ProvisioningFailureDetail(PackageFixture fixture)
{
    string general = WindowsInstallerHost.GeneralSetupFailure;
    Require(WindowsInstallerHost.DescribeSetupFailure("") == general, "An empty diagnostic changed the general refusal.");
    Require(WindowsInstallerHost.DescribeSetupFailure("unrelated text\r\n") == general, "Unmarked diagnostics leaked into the refusal.");
    const string plain = "Another Firmware Loader setup is in progress.";
    Require(WindowsInstallerHost.DescribeSetupFailure($"LOADER-SETUP-DETAIL: locking setup: {plain}\r\n{plain}\r\n") == plain,
        "A known plain refusal must stay unchanged.");
    string hash = new string('a', 64);
    string described = WindowsInstallerHost.DescribeSetupFailure(
        "Exception calling RegisterTaskDefinition\r\n" +
        $"LOADER-SETUP-DETAIL: registering the worker task: (42,4):EndBoundary:\t{hash} S-1-5-21-101-102-103-1001 (0x80041319)\r\n");
    Require(described == general + " Setup detail: registering the worker task: (42,4):EndBoundary: [redacted SHA-256] [user SID] (0x80041319)",
        $"Unexpected setup detail: {described}");
    string longDetail = WindowsInstallerHost.DescribeSetupFailure("LOADER-SETUP-DETAIL: " + new string('x', 900));
    Require(longDetail.Length == general.Length + " Setup detail: ".Length + 300, "The setup detail was not length-limited.");
    Require(WindowsInstallerHost.DescribeSetupFailure("LOADER-SETUP-DETAIL:    \r\n") == general, "A blank detail changed the refusal.");
}

static void ProvisioningNativeRuntimeEnvironment(PackageFixture fixture)
{
    string expected = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    Require(Path.IsPathFullyQualified(expected), "The Windows Program Files folder was unavailable.");
    string[] names = ["ProgramFiles", "DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_DISABLE_GUI_ERRORS"];
    string?[] previous = names.Select(Environment.GetEnvironmentVariable).ToArray();
    try
    {
        foreach (string name in names)
            Environment.SetEnvironmentVariable(name, fixture.Folder);
        var start = WindowsInstallerHost.CreateProvisioningStartInfo(
            Path.Combine(expected, "PowerShell", "7", "pwsh.exe"), fixture.Folder);
        Require(start.Environment.TryGetValue("ProgramFiles", out string? path) &&
            string.Equals(path, expected, StringComparison.OrdinalIgnoreCase),
            "The unregistered desktop runtime needs ProgramFiles from the Windows known folder.");
        Require(!start.Environment.ContainsKey("DOTNET_ROOT") && !start.Environment.ContainsKey("DOTNET_ROOT_X64"),
            "Caller-controlled runtime search overrides leaked into provisioning.");
        Require(start.Environment.TryGetValue("DOTNET_DISABLE_GUI_ERRORS", out string? value) && value == "1",
            "A missing runtime could block provisioning in a GUI prompt.");
    }
    finally
    {
        for (int index = 0; index < names.Length; index++)
            Environment.SetEnvironmentVariable(names[index], previous[index]);
    }
}

static void ProvisioningKnownFolder(PackageFixture fixture)
{
    string expected = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    Require(Path.IsPathFullyQualified(expected), "The host must expose a local ProgramData path.");
    string dotnet = Environment.ProcessPath ?? throw new InvalidOperationException("The test process path is unavailable.");
    Directory.CreateDirectory(Path.Combine(fixture.Folder, "setup"));
    var start = WindowsInstallerHost.CreateProvisioningStartInfo(dotnet, fixture.Folder);
    start.ArgumentList.Add(typeof(PackageFixture).Assembly.Location);
    start.ArgumentList.Add("--probe-common-application-data");
    Require(!start.Environment.ContainsKey("USERPROFILE"), "The provisioning child inherited the user's environment.");
    using var child = Process.Start(start) ?? throw new InvalidOperationException("The known-folder probe did not start.");
    Task<string> output = child.StandardOutput.ReadToEndAsync();
    Task<string> errors = child.StandardError.ReadToEndAsync();
    if (!child.WaitForExit(15000))
    {
        child.Kill();
        throw new InvalidOperationException("The known-folder probe timed out.");
    }
    Require(child.ExitCode == 0 && errors.GetAwaiter().GetResult().Length == 0, "The known-folder probe failed.");
    Require(string.Equals(output.GetAwaiter().GetResult(), expected, StringComparison.OrdinalIgnoreCase),
        "The restricted provisioning child cannot resolve the Windows ProgramData path.");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void Refused(InstallResult result, string detail)
{
    Require(result.ExitCode != 0, "Workflow unexpectedly succeeded.");
    Require(result.Message.Contains(detail, StringComparison.OrdinalIgnoreCase), "Expected a plain " + detail + " refusal.");
}

static void Untouched(FakeInstallerHost host)
{
    Require(host.InstallCalls == 0 && host.ProvisionCalls == 0 && host.AppFiles.Count == 0 &&
        !host.TaskRegistered && host.Protected is null, "Refusal crossed the installation boundary.");
}

static void NonAdministrator(PackageFixture fixture)
{
    var host = new FakeInstallerHost { IsAdministrator = false };
    Refused(InstallerWorkflow.Run(fixture.Options(), host), "administrator");
    Untouched(host);
}

static void MissingFile(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    var options = fixture.Options(omit: PackageFixture.Helper);
    Refused(InstallerWorkflow.Run(options, host), "package");
    Untouched(host);
}

static void AlteredFile(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    var options = fixture.Options(alter: PackageFixture.Helper);
    Refused(InstallerWorkflow.Run(options, host), "package");
    Untouched(host);
}

static void ExtraFile(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    var options = fixture.Options(extra: true);
    Refused(InstallerWorkflow.Run(options, host), "package");
    Untouched(host);
}

static void EmptyRuntimeFile(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    var result = InstallerWorkflow.Run(fixture.Options(empty: PackageFixture.EmptyRuntime), host);
    Require(result.ExitCode == 0, result.Message);
    Require(host.AppFiles.TryGetValue(PackageFixture.EmptyRuntime["app/".Length..], out string? digest) &&
        digest == PackageFixture.Digest([]), "Installer did not stage the pinned empty file.");
}

static void WrongEmptyRuntimeDigest(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    var options = fixture.Options(empty: PackageFixture.EmptyRuntime, emptySha256: PackageFixture.Digest([1]));
    Refused(InstallerWorkflow.Run(options, host), "invalid size or SHA-256");
    Untouched(host);
}

static void EmptyRequiredRuntimeFile(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    Refused(InstallerWorkflow.Run(fixture.Options(empty: "app/flash-runtime/python.exe"), host), "invalid size or SHA-256");
    Untouched(host);
}

static void EmptyNonRuntimeFile(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    Refused(InstallerWorkflow.Run(fixture.Options(empty: "app/optional-empty.txt"), host), "invalid size or SHA-256");
    Untouched(host);
}

static void WrongDigest(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    var options = fixture.Options() with { ManifestSha256 = new string('F', 64) };
    Refused(InstallerWorkflow.Run(options, host), "manifest");
    Untouched(host);
}

static void UnsafePath(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    var options = fixture.Options(unsafeEntry: true);
    Refused(InstallerWorkflow.Run(options, host), "package");
    Untouched(host);
}

static void MissingAssignment(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    var options = fixture.Options() with { AssignmentFile = null };
    Refused(InstallerWorkflow.Run(options, host), "assignment");
    Untouched(host);
}

static void MalformedAssignment(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    var options = fixture.Options();
    File.WriteAllText(options.AssignmentFile!, "{ incomplete fixture");
    Refused(InstallerWorkflow.Run(options, host), "assignment");
    Require(host.ProvisionCalls == 1 && !host.TaskRegistered && host.Protected is null,
        "Malformed delegated assignment affected protected state.");
}

static void ConflictingAssignment(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    var options = fixture.Options();
    Require(InstallerWorkflow.Run(options, host).ExitCode == 0, "Fixture setup failed.");
    var preserved = host.Protected!;
    string different = fixture.WriteAssignment("replacement.json", "next-inert-approval");

    Refused(InstallerWorkflow.Run(options with { AssignmentFile = different }, host), "assignment");
    Require(ReferenceEquals(preserved, host.Protected) && preserved.Assignment == "initial-inert-approval" &&
        host.TaskRegistered, "Conflicting assignment replaced preserved state.");

    var replacement = InstallerWorkflow.Run(options with { AssignmentFile = different, ReplaceAssignment = true }, host);
    Require(replacement.ExitCode == 0 && ReferenceEquals(preserved, host.Protected) &&
        preserved.Assignment == "next-inert-approval" && preserved.Journal == "retained journal",
        "Explicit replacement did not preserve the journal or pass through the flag.");
}

static void SameInputs(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    var options = fixture.Options();
    Require(InstallerWorkflow.Run(options, host).ExitCode == 0, "Initial setup failed.");
    var preserved = host.Protected!;
    Require(host.TaskRegistered && preserved.Assignment == "initial-inert-approval", "Initial assignment did not reach setup.");
    Require(host.AppFiles.Count == PackageFixture.AppFileCount &&
        host.AppFiles["flash-helper/lu_flash_helper.py"] == PackageFixture.Digest(PackageFixture.Bytes(PackageFixture.Helper)),
        "Installer did not copy exactly the admitted app bytes.");
    Require(InstallerWorkflow.Run(options, host).ExitCode == 0 && ReferenceEquals(preserved, host.Protected) &&
        preserved.Journal == "retained journal" && host.TaskRegistered && host.AppWrites == 1 &&
        host.InstallCalls == 2 && host.ProvisionCalls == 2, "Same-input setup rewrote preserved state.");
}

static void PinnedDuringStaging(PackageFixture fixture)
{
    var options = fixture.Options();
    string helper = Path.Combine(options.PackageRoot!, PackageFixture.Helper);
    bool writerDenied = false;
    var host = new FakeInstallerHost
    {
        BeforeInstall = () =>
        {
            try { using var writer = new FileStream(helper, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); }
            catch (IOException) { writerDenied = true; }
        },
    };
    Require(InstallerWorkflow.Run(options, host).ExitCode == 0 && writerDenied && host.AppWrites == 1 &&
        host.AppFiles["flash-helper/lu_flash_helper.py"] == PackageFixture.Digest(PackageFixture.Bytes(PackageFixture.Helper)),
        "Approved payload handles did not protect the inert staging input.");
}

static void OverlappingSetup(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    var options = fixture.Options();
    using (var other = new Mutex(false, host.SetupLockName))
    {
        Refused(InstallerWorkflow.Run(options, host), "in progress");
        Refused(InstallerWorkflow.Run(new InstallerOptions(null, null, null, Uninstall: true), host), "in progress");
        Untouched(host);
    }
    Require(InstallerWorkflow.Run(options, host).ExitCode == 0, "A completed setup blocked a later attempt.");
}

static void UpgradeInputs(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    var options = fixture.Options();
    string[] current = ["--package", options.PackageRoot!, "--manifest-sha256", options.ManifestSha256!,
        "--assignment-file", options.AssignmentFile!, "--replace-assignment"];
    Require(InstallerOptions.Parse([.. current, "--previous-package", options.PackageRoot!]) is null &&
        InstallerOptions.Parse([.. current, "--previous-manifest-sha256", options.ManifestSha256!]) is null,
        "A partial previous package was accepted.");
    var prior = InstallerOptions.Parse([.. current, "--previous-package", options.PackageRoot!,
        "--previous-manifest-sha256", new string('F', 64)]);
    Require(prior is { ReplaceAssignment: true, PreviousPackage: not null }, "Upgrade inputs were not parsed.");
    Refused(InstallerWorkflow.Run(prior!, host), "manifest");
    Untouched(host);
}

static void UpgradeBlocked(PackageFixture fixture)
{
    var pair = new InstallPair(fixture.Folder);
    bool removed = false;
    try
    {
        WindowsInstallerHost.ReplaceInstalledTree(pair.Installed, pair.Staged, InstallPair.CheckNew,
            InstallPair.CheckNew, () => removed = true);
        throw new InvalidOperationException("Stale installed bytes accepted.");
    }
    catch (InstallerRefusalException) { }
    Require(!removed, "Unexpected installed tree affected the worker.");
    try
    {
        WindowsInstallerHost.ReplaceInstalledTree(pair.Installed, pair.Staged, InstallPair.CheckOld,
            InstallPair.CheckNew, () => throw new InstallerRefusalException("active worker"));
        throw new InvalidOperationException("Active worker allowed replacement.");
    }
    catch (InstallerRefusalException ex) when (ex.Message == "active worker") { }
    InstallPair.CheckOld(pair.Installed);
    InstallPair.CheckNew(pair.Staged);
}

static void UpgradePair(PackageFixture fixture)
{
    var pair = new InstallPair(fixture.Folder);
    bool taskRemoved = false;
    WindowsInstallerHost.ReplaceInstalledTree(pair.Installed, pair.Staged, InstallPair.CheckOld, InstallPair.CheckNew,
        () =>
        {
            InstallPair.CheckOld(pair.Installed);
            InstallPair.CheckNew(pair.Staged);
            taskRemoved = true;
        });
    Require(taskRemoved && !Directory.Exists(pair.Staged), "Worker was not quiesced before the swap.");
    InstallPair.CheckNew(pair.Installed);
    InstallPair.CheckOld(Directory.GetDirectories(fixture.Folder, "installed.previous-*").Single());
}

static void InterruptedUpgrade(PackageFixture fixture)
{
    var pair = new InstallPair(fixture.Folder);
    try
    {
        WindowsInstallerHost.ReplaceInstalledTree(pair.Installed, pair.Staged, InstallPair.CheckOld, InstallPair.CheckNew,
            () => Directory.Move(pair.Staged, pair.Staged + ".interrupted"));
        throw new InvalidOperationException("Failed rename was accepted.");
    }
    catch (DirectoryNotFoundException) { }
    InstallPair.CheckOld(pair.Installed);
    InstallPair.CheckNew(pair.Staged + ".interrupted");
}

static void Uninstall(PackageFixture fixture)
{
    var host = new FakeInstallerHost();
    Require(InstallerWorkflow.Run(fixture.Options(), host).ExitCode == 0, "Initial setup failed.");
    var preserved = host.Protected!;
    var result = InstallerWorkflow.Run(new InstallerOptions(null, null, null, Uninstall: true), host);
    Require(result.ExitCode == 0 && !host.TaskRegistered && ReferenceEquals(preserved, host.Protected) &&
        preserved.Journal == "retained journal" && host.InstallCalls == 1 && host.ProvisionCalls == 2,
        "Uninstall altered app or protected records or retained the task.");
}

// Inert files in this case's unique evidence directory. No task or installer runs.
sealed class InstallPair
{
    internal readonly string Installed, Staged;
    private static readonly string[] Files = ["LimitedUnderground.FirmwareLoader.exe",
        "LimitedUnderground.FirmwareLoader.dll", "flash-helper/lu_flash_helper.py"];

    internal InstallPair(string folder)
    {
        Installed = Path.Combine(folder, "installed");
        Staged = Path.Combine(folder, "staged");
        foreach (var (path, version) in new[] { (Installed, "old"), (Staged, "new") })
        {
            Directory.CreateDirectory(Path.Combine(path, "flash-helper"));
            foreach (var file in Files) File.WriteAllText(Path.Combine(path, file), version);
        }
    }

    internal static void CheckOld(string path) => Check(path, "old");
    internal static void CheckNew(string path) => Check(path, "new");
    private static void Check(string path, string expected)
    {
        if (Files.Any(file => File.ReadAllText(Path.Combine(path, file)) != expected))
            throw new InstallerRefusalException("Unexpected app files.");
    }
}

sealed class PackageFixture(string folder)
{
    internal string Folder => folder;

    internal const string Helper = "app/flash-helper/lu_flash_helper.py";
    internal const string EmptyRuntime = "app/flash-runtime/packages/bitarray/py.typed";
    internal const int AppFileCount = 11;
    private const string App = "app/LimitedUnderground.FirmwareLoader";
    private static readonly string[] Files =
    [
        App + ".exe", App + ".dll", App + ".deps.json", App + ".runtimeconfig.json", Helper,
        "app/flash-runtime/python.exe", "app/flash-runtime/python314._pth",
        "app/flash-runtime/python314.zip", "app/flash-runtime/python314.dll",
        "app/flash-runtime/packages/esptool/__init__.py", "app/flash-runtime/packages/serial/__init__.py",
        "firmware/install/release.json", "firmware/install/release.sig", "firmware/install/raw.bin", "firmware/install/padded.bin",
        "firmware/restore/release.json", "firmware/restore/release.sig", "firmware/restore/raw.bin", "firmware/restore/padded.bin",
        "installer/FirmwareLoaderSetup.exe", "metadata/runtime-files.json", "notices/NOTICE.txt", "README.md", "LICENSE"
    ];

    internal static byte[] Bytes(string name) => Encoding.UTF8.GetBytes("Inert host fixture: " + name);
    internal static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal string WriteAssignment(string leaf, string assignment)
    {
        string path = Path.Combine(folder, leaf);
        File.WriteAllText(path, JsonSerializer.Serialize(new { assignment }));
        return path;
    }

    internal InstallerOptions Options(string? omit = null, string? alter = null, bool extra = false, bool unsafeEntry = false,
        string? empty = null, string? emptySha256 = null)
    {
        string package = Path.Combine(folder, "package");
        Directory.CreateDirectory(package);
        var records = new SortedDictionary<string, object>(StringComparer.Ordinal);
        var names = empty is not null && !Files.Contains(empty) ? Files.Append(empty) : Files;
        foreach (string name in names)
        {
            byte[] bytes = name == empty ? [] : Bytes(name);
            string sha256 = name == empty && emptySha256 is not null ? emptySha256 : Digest(bytes);
            records.Add(name, new { size = bytes.Length, sha256 });
            if (name == omit) continue;
            if (name == alter) bytes[0] ^= 1;
            WriteFile(package, name, bytes);
        }
        if (extra) WriteFile(package, "app/unlisted.txt", Bytes("unlisted"));
        if (unsafeEntry) records.Add("app/../unlisted.txt", new { size = 1, sha256 = Digest([1]) });
        byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            format = "LU-LOADER-TESTER-PACKAGE-V1",
            mode = "qualification-candidate",
            files = records,
        });
        WriteFile(package, "package-manifest.json", manifest);
        return new InstallerOptions(package, Digest(manifest), WriteAssignment("assignment.json", "initial-inert-approval"));
    }

    private static void WriteFile(string root, string name, byte[] bytes)
    {
        string path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }
}

sealed class FakeInstallerHost : IInstallerHost
{
    public bool IsAdministrator { get; init; } = true;
    public string SetupLockName { get; } = "LoaderInstaller.Tests." + Guid.NewGuid().ToString("N");
    internal Action? BeforeInstall { get; init; }
    internal int InstallCalls { get; private set; }
    internal int AppWrites { get; private set; }
    internal int ProvisionCalls { get; private set; }
    internal bool TaskRegistered { get; private set; }
    internal ProtectedFixture? Protected { get; private set; }
    internal Dictionary<string, string> AppFiles { get; private set; } = new(StringComparer.Ordinal);

    public void EnsureInstalled(VerifiedPayload payload, VerifiedPayload? previous)
    {
        InstallCalls++;
        BeforeInstall?.Invoke();
        var current = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string name in payload.AppFiles)
        {
            if (name.StartsWith("firmware/", StringComparison.Ordinal) || name.StartsWith("installer/", StringComparison.Ordinal))
                throw new InvalidOperationException("Install attempted to stage a non-app path.");
            using var buffer = new MemoryStream();
            payload.CopyAppFile(name, buffer);
            current.Add(name, PackageFixture.Digest(buffer.ToArray()));
        }
        if (AppFiles.Count == 0)
        {
            AppFiles = current;
            AppWrites++;
        }
        else if (!AppFiles.OrderBy(file => file.Key).SequenceEqual(current.OrderBy(file => file.Key)))
        {
            throw new InstallerRefusalException("The installed fixture payload differs.");
        }
    }

    public string Provision(string? assignmentFile, bool replaceAssignment, bool uninstall)
    {
        ProvisionCalls++;
        if (uninstall)
        {
            if (assignmentFile is not null || replaceAssignment)
                throw new InvalidOperationException("Uninstall was passed a mutating assignment request.");
            TaskRegistered = false;
            return "Fixture task removed. Protected records kept.";
        }
        if (assignmentFile is null || !File.Exists(assignmentFile))
            throw new InstallerRefusalException("The assignment file is missing.");
        string assignment;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(assignmentFile));
            assignment = json.RootElement.GetProperty("assignment").GetString() ?? throw new JsonException();
        }
        catch (JsonException) { throw new InstallerRefusalException("The assignment file is malformed."); }

        if (Protected is null)
            Protected = new ProtectedFixture(assignment);
        else if (Protected.Assignment != assignment)
        {
            if (!replaceAssignment)
                throw new InstallerRefusalException("The assignment conflicts with preserved setup.");
            Protected.Assignment = assignment;
        }
        TaskRegistered = true;
        return "Fixture setup ready.";
    }
}

sealed class ProtectedFixture(string assignment)
{
    internal string Assignment { get; set; } = assignment;
    internal string Journal { get; } = "retained journal";
}

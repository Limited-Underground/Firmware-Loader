using LimitedUnderground.FirmwareLoader;
using System.IO.Compression;
using System.Buffers.Binary;
using System.Text;
using System.Security.Cryptography;

if (HostOperationStoreTests.TryRunChild(args)) return;

if (args.Length != 2) throw new InvalidOperationException("Usage: tests <source-root> <fresh-screenshot-directory>");
LoaderUpdateUiTests.Output = ScreenshotOutput.Admit(args[0], args[1]);
var repositoryRoot = Path.GetFullPath(args[0]);
ReleaseTrustAnchorTests.RepositoryRoot = repositoryRoot;
QualificationInstallTests.RepositoryRoot = repositoryRoot;
RecoveryRecordResolverTests.RepositoryRoot = repositoryRoot;

var tests = new (string Name, Action Run)[]
{
    ("catalog has exact two systems", CatalogHasExactTwoSystems),
    ("public names are exact", PublicNamesAreExact),
    ("engineering keys stay stable", EngineeringKeysStayStable),
    ("initial session is unselected", InitialSessionIsUnselected),
    ("Trail selection is exact", TrailSelectionIsExact),
    ("Display selection replaces Trail", DisplaySelectionReplacesTrail),
    ("exact reselection is a no-op", ExactReselectionIsNoOp),
    ("unknown selection fails without mutation", UnknownSelectionFailsWithoutMutation),
    ("return invalidates selected revision", ReturnInvalidatesRevision),
    ("all operational capabilities remain false", AllOperationalCapabilitiesRemainFalse),
    ("UI exposes chooser and disabled operation", UiExposesChooserAndDisabledOperation),
    ("I-122 window text comes from UiText.resx, none is written in the XAML", WindowTextComesFromResources),
    ("I-122 messages built in code come from Messages.resx, no user-facing literal is left in the window code", CodeMessagesComeFromResources),
    ("source contains no hardware mutation adapter", SourceContainsNoHardwareMutationAdapter),
    ("Trail candidate is inspected without admission", TrailCandidateIsInspectedWithoutAdmission),
    ("cross-product candidate is blocked", CrossProductCandidateIsBlocked),
    ("candidate image digest mismatch is rejected", CandidateImageDigestMismatchIsRejected),
    ("noncanonical manifest is rejected", NoncanonicalManifestIsRejected),
    ("unexpected archive entry is rejected", UnexpectedArchiveEntryIsRejected),
    ("empty signature is rejected", EmptySignatureIsRejected),
    ("unknown manifest product is rejected", UnknownManifestProductIsRejected),
    ("Display candidate uses Display session", DisplayCandidateUsesDisplaySession),
    ("no selection cannot mint inspection context", NoSelectionCannotMintInspectionContext),
    ("exact reselection keeps inspection context current", ExactReselectionKeepsContextCurrent),
    ("product switch invalidates inspection context", ProductSwitchInvalidatesContext),
    ("back to chooser invalidates inspection context", BackToChooserInvalidatesContext),
    ("stream position restores after failure", StreamPositionRestoresAfterFailure),
    ("maximum compressed image boundary is accepted", MaximumCompressedImageBoundaryIsAccepted),
    ("compressed maximum plus one is rejected", CompressedMaximumPlusOneIsRejected),
    ("forged central-directory size is rejected", ForgedCentralDirectorySizeIsRejected),
    ("oversized manifest and signature are rejected", OversizedManifestAndSignatureAreRejected),
    ("inspection authority cannot be fabricated", InspectionAuthorityCannotBeFabricated),
    ("cross-controller result reuse is rejected", CrossControllerResultReuseIsRejected),
}
.Concat(ProviderLifecycleTests.All)
.Concat(OfflineBundleInspectionWorkflowTests.All)
.Concat(CandidateIntegrityTests.All)
.Concat(OpenTrailInspectionProviderTests.All)
.Concat(TrailReleaseAdmissionBoundaryTests.All)
.Concat(HostUpdateEngineTests.All)
.Concat(HostInterruptionTests.All)
.Concat(HostUpdateCompositionTests.All)
.Concat(ProductionReleaseManifestTests.All)
.Concat(ProductionUpdateCompositionTests.All)
.Concat(D5FiniteWriterContractTests.All)
.Concat(ReleaseTrustAnchorTests.All)
.Concat(EsptoolHostUpdateAdapterTests.All)
.Concat(PackagedFlashRuntimeTests.All)
.Concat(QualificationReleaseTests.All)
.Concat(QualificationInstallTests.All)
.Concat(DailyLoaderProtocolTests.All)
.Concat(DailyLoaderClientTests.All)
.Concat(DailyLoaderPipeTests.All)
.Concat(HostOperationStoreTests.All)
.Concat(RecoveryRecordResolverTests.All)
.Concat(RestrictedTokenStoreTests.All)
.Concat(MachineRecoveryStorePolicyTests.All)
.Concat(HostPreservationPlanTests.All)
.Concat(HostPreservationPayloadBindingTests.All)
.Concat(HostPreservationBindingPreflightTests.All)
.Concat(LoaderUpdateUiTests.All)
.ToArray();

if (Environment.GetEnvironmentVariable("LUF_UI_ONLY") == "1") tests = LoaderUpdateUiTests.All.ToArray();
if (Environment.GetEnvironmentVariable("LUF_STORE_ONLY") == "1") tests = HostOperationStoreTests.All.Concat(RestrictedTokenStoreTests.All).ToArray();

var suiteMode = Environment.GetEnvironmentVariable("LUF_STORE_ONLY") == "1" ? "store-only" : Environment.GetEnvironmentVariable("LUF_UI_ONLY") == "1" ? "ui-only" : "full";
Console.WriteLine($"Suite mode: {suiteMode}; selected groups: {tests.Length}");
foreach (var test in tests)
{
    try
    {
        test.Run();
    }
    catch (Exception error)
    {
        Console.WriteLine($"FAIL: {test.Name}: {error.Message}");
        Console.Error.WriteLine(error);
        Environment.ExitCode = 1;
        return;
    }
    Console.WriteLine($"PASS: {test.Name}");
}

Console.WriteLine($"{tests.Length} shared loader offline groups passed; mode={suiteMode}.");

void CatalogHasExactTwoSystems()
{
    Require(LoaderProductCatalog.All.Count == 2, "catalog count");
    Require(ReferenceEquals(LoaderProductCatalog.Find("opentrail"), LoaderProductCatalog.Trail), "Trail lookup");
    Require(ReferenceEquals(LoaderProductCatalog.Find("opengauge"), LoaderProductCatalog.Display), "Display lookup");
}

void PublicNamesAreExact()
{
    Require(LoaderProductCatalog.ParentName == "Limited Underground", "parent name");
    Require(LoaderProductCatalog.WindowTitle == "Limited Underground Firmware Loader — Preview", "window title");
    Require(LoaderProductCatalog.Trail.DisplayName == "Limited Underground MeshTrail", "MeshTrail name");
    Require(LoaderProductCatalog.Display.DisplayName == "Limited Underground Display", "Display name");
}

void EngineeringKeysStayStable()
{
    Require(LoaderProductCatalog.Trail.EngineeringKey == "opentrail", "Trail key");
    Require(LoaderProductCatalog.Display.EngineeringKey == "opengauge", "Display key");
    Require(!LoaderProductCatalog.All.Any(product => product.EngineeringKey.Contains(' ')), "keys contain no spaces");
}

void InitialSessionIsUnselected()
{
    var snapshot = new LoaderSessionController().Snapshot;
    Require(snapshot.Revision == 0 && !snapshot.HasProduct, "initial state");
    Require(!snapshot.FirmwareWritingAvailable && !snapshot.RecoveryAvailable, "initial authority");
}

void TrailSelectionIsExact()
{
    var controller = new LoaderSessionController();
    Require(controller.SelectProduct("opentrail"), "Trail select result");
    Require(controller.Snapshot.Revision == 1, "Trail revision");
    Require(ReferenceEquals(controller.Snapshot.Product, LoaderProductCatalog.Trail), "Trail product");
}

void DisplaySelectionReplacesTrail()
{
    var controller = new LoaderSessionController();
    Require(controller.SelectProduct("opentrail"), "Trail prerequisite");
    Require(controller.SelectProduct("opengauge"), "Display select result");
    Require(controller.Snapshot.Revision == 2, "switch revision");
    Require(ReferenceEquals(controller.Snapshot.Product, LoaderProductCatalog.Display), "Display product");
}

void ExactReselectionIsNoOp()
{
    var controller = new LoaderSessionController();
    Require(controller.SelectProduct("opentrail"), "initial select");
    var revision = controller.Snapshot.Revision;
    Require(controller.SelectProduct("opentrail"), "reselect result");
    Require(controller.Snapshot.Revision == revision, "reselect revision");
}

void UnknownSelectionFailsWithoutMutation()
{
    var controller = new LoaderSessionController();
    Require(controller.SelectProduct("opengauge"), "initial Display select");
    var before = controller.Snapshot;
    Require(!controller.SelectProduct("unknown"), "unknown select result");
    Require(controller.Snapshot == before, "unknown selection mutation");
}

void ReturnInvalidatesRevision()
{
    var controller = new LoaderSessionController();
    Require(controller.SelectProduct("opentrail"), "initial select");
    controller.ReturnToProductChoice();
    Require(controller.Snapshot.Revision == 2 && !controller.Snapshot.HasProduct, "return state");
    controller.ReturnToProductChoice();
    Require(controller.Snapshot.Revision == 2, "empty return no-op");
}

void AllOperationalCapabilitiesRemainFalse()
{
    foreach (var product in LoaderProductCatalog.All)
    {
        var controller = new LoaderSessionController();
        Require(controller.SelectProduct(product.EngineeringKey), "select " + product.EngineeringKey);
        var snapshot = controller.Snapshot;
        Require(!snapshot.ConnectedDeviceInspectionAvailable, "device inspection " + product.EngineeringKey);
        Require(!snapshot.FirmwareBundleSelectionAvailable, "bundle selection " + product.EngineeringKey);
        Require(!snapshot.DeviceBundleMatchAvailable, "device match " + product.EngineeringKey);
        Require(!snapshot.FirmwareWritingAvailable, "firmware write " + product.EngineeringKey);
        Require(!snapshot.RecoveryAvailable, "recovery " + product.EngineeringKey);
    }
}

void UiExposesChooserAndDisabledOperation()
{
    var xaml = File.ReadAllText(Path.Combine(
        repositoryRoot,
        "src",
        "LimitedUnderground.FirmwareLoader",
        "MainWindow.xaml"));
    Require(xaml.Contains("LoaderProductCatalog.Trail", StringComparison.Ordinal), "MeshTrail choice uses catalog");
    var uiText = File.ReadAllText(Path.Combine(repositoryRoot, "src", "LimitedUnderground.FirmwareLoader", "UiText.resx"));
    Require(xaml.Contains("UiText.DisplayName", StringComparison.Ordinal) && uiText.Contains(">Limited Underground Display<", StringComparison.Ordinal), "Display choice copy");
    Require(xaml.Contains("x:Name=\"ContinueButton\"", StringComparison.Ordinal), "continue button");
    Require(xaml.Contains("IsEnabled=\"False\"", StringComparison.Ordinal), "disabled continue");
    Require(xaml.Contains("UiText.SafetyFooter", StringComparison.Ordinal) && uiText.Contains("Checking the board restarts it. Installing firmware requires a separate confirmation.", StringComparison.Ordinal),
        "safety footer separates disruptive inspection from write consent");
    Require(!uiText.Contains("Firmware installation and recovery are not available", StringComparison.Ordinal), "footer no longer contradicts the install button");
    Require(xaml.Contains("x:Name=\"DailySupportButton\"", StringComparison.Ordinal) && xaml.Contains("x:Name=\"InstallNextStep\"", StringComparison.Ordinal),
        "tester flow shows a next step and a support file button");

    var codeBehind = File.ReadAllText(Path.Combine(
        repositoryRoot,
        "src",
        "LimitedUnderground.FirmwareLoader",
        "MainWindow.xaml.cs"));
    Require(xaml.Contains("ChooseBundleButton_Click", StringComparison.Ordinal), "inspection chooser action");
    Require(xaml.Contains("InspectionResultPanel", StringComparison.Ordinal), "inspection result panel");
    Require(codeBehind.Contains("AddToRecent = false", StringComparison.Ordinal), "recent files disabled");
    Require(codeBehind.Contains("FileMode.Open", StringComparison.Ordinal), "read-only file open mode");
    Require(codeBehind.Contains("FileAccess.Read", StringComparison.Ordinal), "read-only file access");
    Require(codeBehind.Contains("FileShare.Read", StringComparison.Ordinal), "read-only file sharing");
    Require(codeBehind.Contains("ClearInspection();", StringComparison.Ordinal), "result clearing hook");
    Require(!xaml.Contains("File path", StringComparison.OrdinalIgnoreCase), "path omitted from UI");
    Require(!codeBehind.Contains("Exception.Message", StringComparison.Ordinal), "exception text withheld");
    Require(codeBehind.Contains("session.Dispose();", StringComparison.Ordinal), "window closes session");
    // I-122 step 2: the messages the code shows are in Messages.resx; the code names their keys.
    var messages = File.ReadAllText(Path.Combine(repositoryRoot, "src", "LimitedUnderground.FirmwareLoader", "Messages.resx"));
    Require(codeBehind.Contains("MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes", StringComparison.Ordinal) &&
        messages.Contains("interrupts the running firmware", StringComparison.Ordinal) &&
        messages.Contains("temporary program in RAM", StringComparison.Ordinal) &&
        !messages.Contains("without changing it", StringComparison.Ordinal), "inspection warning defaults to no");
    Require(codeBehind.Contains("ShowDailyCancelled();", StringComparison.Ordinal) && Msg.T("CancelledNothingWasWritten") == "Cancelled — nothing was written",
        "tester flow says nothing was written when the tester cancels");
    Require(!codeBehind.Contains("legacy board A", StringComparison.Ordinal) && !messages.Contains("legacy board A", StringComparison.Ordinal) &&
        !xaml.Contains("Provider not implemented", StringComparison.Ordinal),
        "no engineering wording on the tester screens");
}

void WindowTextComesFromResources()
{
    var folder = Path.Combine(repositoryRoot, "src", "LimitedUnderground.FirmwareLoader");
    var resx = System.Xml.Linq.XDocument.Load(Path.Combine(folder, "UiText.resx"));
    var keys = resx.Root!.Elements("data").Select(d => (string)d.Attribute("name")!).ToArray();
    var properties = typeof(UiText).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).Select(p => p.Name).ToArray();
    Require(keys.Length > 0 && keys.Distinct().Count() == keys.Length && keys.OrderBy(k => k).SequenceEqual(properties.OrderBy(k => k)), "UiText.cs and UiText.resx name the same keys");
    foreach (var key in keys)
        Require(!string.IsNullOrWhiteSpace((string?)typeof(UiText).GetProperty(key)!.GetValue(null)), "text loads for " + key);
    Require(UiText.SafetyFooter == "Checking the board restarts it. Installing firmware requires a separate confirmation.", "embedded resource reads back");
    // No user-facing attribute in the XAML holds literal words; bindings and x:Static references are fine.
    var literal = new System.Text.RegularExpressions.Regex(@"\b(Title|Text|Content|Header|ToolTip|AutomationProperties\.Name|AutomationProperties\.HelpText)=""(?!\{)[^""]*[A-Za-z]");
    foreach (var file in Directory.EnumerateFiles(folder, "*.xaml"))
    {
        var match = literal.Match(File.ReadAllText(file));
        Require(!match.Success, "literal window text in " + Path.GetFileName(file) + ": " + match.Value);
        foreach (System.Text.RegularExpressions.Match used in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(file), @"UiText\.(\w+)\}"))
            Require(keys.Contains(used.Groups[1].Value), "XAML names an existing key: " + used.Groups[1].Value);
    }
}

void CodeMessagesComeFromResources()
{
    var folder = Path.Combine(repositoryRoot, "src", "LimitedUnderground.FirmwareLoader");
    var resx = System.Xml.Linq.XDocument.Load(Path.Combine(folder, "Messages.resx"));
    var entries = resx.Root!.Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string)d.Element("value")!);
    Require(entries.Count > 200, "Messages.resx holds the code's messages");
    // Every key the code names exists, and every message is used.
    var used = new HashSet<string>(StringComparer.Ordinal);
    foreach (var file in Directory.EnumerateFiles(folder, "*.cs"))
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(file), @"Msg\.[TF]\(""(\w+)"""))
            used.Add(m.Groups[1].Value);
    foreach (var key in used) Require(entries.ContainsKey(key), "Messages.resx has the key the code names: " + key);
    foreach (var key in entries.Keys) Require(used.Contains(key), "message is used by the code: " + key);
    // Every message loads, and its {0} places are well formed.
    var filler = Enumerable.Range(0, 6).Select(i => (object?)("<" + i + ">")).ToArray();
    foreach (var key in entries.Keys)
    {
        Require(Msg.T(key) == entries[key] && entries[key].Trim().Length > 0, "message loads: " + key);
        try { _ = Msg.F(key, filler); } catch (FormatException) { Require(false, "message places are well formed: " + key); }
    }
    Require(LoaderUpdateWorkflow.SupportContact == "Email the support file and a short description of what happened to admin@limitedunderground.com.", "filled message reads back");
    // The window code holds no user-facing literal: only keys, codes, file names and a short reviewed list.
    var allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        "admin@limitedunderground.com", "LimitedUnderground.FirmwareLoader.Qualification", "LU-QUALIFICATION-BOARD-V1\n",
        "T-0043\n0\n0\n", "HTIT-WB32LAF V4.2", "Restoring the previous firmware uses its own signed release (L8).", "composition refused",
    };
    foreach (var name in new[] { "LoaderUpdateWorkflow.cs", "MainWindow.xaml.cs", "QualificationInstall.cs", "LoaderUpdatePanel.xaml.cs", "OfflineBundleInspectionWorkflow.cs" })
    {
        var source = File.ReadAllText(Path.Combine(folder, name));
        foreach (var (text, start) in CSharpStringLiterals(source))
        {
            var before = source[..start].TrimEnd();
            if (before.EndsWith("Msg.T(", StringComparison.Ordinal) || before.EndsWith("Msg.F(", StringComparison.Ordinal)) continue;
            if (allowed.Contains(text) || !text.Any(char.IsLetter)) continue;
            if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^[a-z0-9][a-z0-9\-_.:]*$") ||
                System.Text.RegularExpressions.Regex.IsMatch(text, @"^[a-z0-9\-_ ]+\.(txt|json|bin|sig)$")) continue;      // codes and file names
            bool words = System.Text.RegularExpressions.Regex.IsMatch(text, @"[A-Za-z]{2,}[^A-Za-z{}]+[A-Za-z]") ||
                System.Text.RegularExpressions.Regex.IsMatch(text, @"^[A-Z][a-z]");
            Require(!words, "user-facing literal in " + name + ": " + text);
        }
    }
}

// The text of every string literal in C# source (interpolation places removed, nested literals
// listed too), with where it starts. Comments and character literals are skipped.
static List<(string Text, int Start)> CSharpStringLiterals(string s)
{
    var found = new List<(string, int)>();
    int i = 0;
    while (i < s.Length)
    {
        if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '/') { i = s.IndexOf('\n', i) is var e && e < 0 ? s.Length : e; continue; }
        if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '*') { i = s.IndexOf("*/", i + 2, StringComparison.Ordinal) + 2; continue; }
        if (s[i] == '\'') { i = s.IndexOf('\'', s[i + 1] == '\\' ? i + 3 : i + 2) + 1; continue; }
        if (s[i] == '"' || ((s[i] == '$' || s[i] == '@') && i + 1 < s.Length && (s[i + 1] == '"' || ((s[i + 1] == '$' || s[i + 1] == '@') && s[i + 2] == '"'))))
        {
            if (s[i] != '"' && i > 0 && (char.IsLetterOrDigit(s[i - 1]) || s[i - 1] == '_')) { i++; continue; }
            i = ReadLiteral(s, i, found);
            continue;
        }
        i++;
    }
    return found;
}

static int ReadLiteral(string s, int start, List<(string, int)> found)
{
    int j = start; bool interpolated = false, verbatim = false;
    while (s[j] != '"') { if (s[j] == '$') interpolated = true; else verbatim = true; j++; }
    j++;
    var text = new System.Text.StringBuilder();
    while (true)
    {
        char c = s[j];
        if (c == '"') { if (verbatim && s[j + 1] == '"') { text.Append('"'); j += 2; continue; } j++; break; }
        if (c == '\\' && !verbatim)
        {
            char n = s[j + 1];
            if (n == 'u') { text.Append((char)Convert.ToInt32(s.Substring(j + 2, 4), 16)); j += 6; continue; }
            text.Append(n switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '0' => '\0', _ => n }); j += 2; continue;
        }
        if (interpolated && c == '{')
        {
            if (s[j + 1] == '{') { text.Append('{'); j += 2; continue; }
            int depth = 0; j++;
            while (true)
            {
                char d = s[j];
                if (d == '"' || ((d == '$' || d == '@') && s[j + 1] == '"')) { j = ReadLiteral(s, j, found); continue; }
                if (d == '\'') { j = s.IndexOf('\'', s[j + 1] == '\\' ? j + 3 : j + 2) + 1; continue; }
                if (d is '(' or '[' or '{') depth++;
                else if (d is ')' or ']') depth--;
                else if (d == '}') { if (depth == 0) break; depth--; }
                j++;
            }
            text.Append(' ');
            j++; continue;
        }
        if (interpolated && c == '}' && s[j + 1] == '}') { text.Append('}'); j += 2; continue; }
        text.Append(c); j++;
    }
    found.Add((text.ToString(), start));
    return j;
}

void SourceContainsNoHardwareMutationAdapter()
{
    var sourceRoot = Path.Combine(repositoryRoot, "src");
    // L7 step 1 (D-063): exactly two reviewed files may start the separate flash helper. Every
    // other source file stays free of device, process and flashing code, and even those two
    // never open a port themselves or name an erase command.
    var writerFiles = new[] { "EsptoolHostUpdateAdapter.cs", "FlashHelperRunner.cs" };
    var files = Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories)
        .Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ||
                       path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
        .ToArray();
    foreach (var name in writerFiles)
        Require(files.Count(path => Path.GetFileName(path) == name) == 1, "reviewed writer file present once " + name);
    var source = string.Join('\n', files.Where(path => !writerFiles.Contains(Path.GetFileName(path))).Select(File.ReadAllText));
    var writerSource = string.Join('\n', files.Where(path => writerFiles.Contains(Path.GetFileName(path))).Select(File.ReadAllText));
    foreach (var token in new[] { "System.IO.Ports", "SerialPort", "Windows.Devices", "ManagementObjectSearcher", "erase", "UseShellExecute = true" })
        Require(!writerSource.Contains(token, StringComparison.OrdinalIgnoreCase), "prohibited writer token " + token);
    Require(System.Text.RegularExpressions.Regex.Matches(writerSource, @"\.Start\(").Count == 1, "one process start in the writer files");

    var prohibited = new[]
    {
        "System.IO.Ports",
        "SerialPort",
        "Windows.Devices",
        "ManagementObjectSearcher",
        "Process.Start",
        "esptool",
        "write-flash",
        "write_flash",
        "erase-flash",
        "erase_flash",
        "read-flash",
        "read_flash",
    };

    foreach (var token in prohibited)
    {
        Require(!source.Contains(token, StringComparison.OrdinalIgnoreCase), "prohibited source token " + token);
    }
}

void TrailCandidateIsInspectedWithoutAdmission()
{
    var (controller, context) = CreateInspectionSession("opentrail");
    var image = new byte[] { 1, 3, 5, 7, 9 };
    using var bundle = CreateCandidateBundle("opentrail", "heltec_v4_bench", image);
    bundle.Position = 2;
    var result = FirmwareBundleCandidateInspector.Inspect(bundle, context);

    Require(result.StructureVerified, "Trail bundle structure");
    Require(result.ImageDigestVerified, "Trail bundle digest");
    Require(result.ProductMatched, "Trail product match");
    Require(result.SignaturePresent, "Trail signature presence");
    Require(!result.SignerTrusted && !result.AdmissionAllowed, "Trail admission boundary");
    Require(result.SessionRevision == context.SessionRevision, "Trail session revision");
    Require(result.TargetKey == "heltec_v4_bench", "Trail target key");
    Require(controller.CanPublishOfflineBundleInspection(context, result), "Trail current publication");
    Require(bundle.CanRead && bundle.Position == 2, "successful inspection restores stream");
}

void CrossProductCandidateIsBlocked()
{
    var (controller, context) = CreateInspectionSession("opentrail");
    using var bundle = CreateCandidateBundle(
        "opengauge",
        "display_reference_target",
        new byte[] { 2, 4, 6, 8 });
    var result = FirmwareBundleCandidateInspector.Inspect(bundle, context);

    Require(!result.ProductMatched, "cross-product match");
    Require(!result.SignerTrusted && !result.AdmissionAllowed, "cross-product authority");
    Require(result.ProductKey == "opengauge", "cross-product identity");
    Require(!controller.CanPublishOfflineBundleInspection(context, result), "cross-product publication");
}

void CandidateImageDigestMismatchIsRejected()
{
    var (_, context) = CreateInspectionSession("opentrail");
    using var bundle = CreateCandidateBundle(
        "opentrail",
        "heltec_v4_bench",
        new byte[] { 8, 6, 4, 2 },
        manifestImage: new byte[] { 1, 3, 5, 7 });
    ExpectInvalidData(
        () => FirmwareBundleCandidateInspector.Inspect(bundle, context),
        "digest mismatch");
}

void NoncanonicalManifestIsRejected()
{
    var (_, context) = CreateInspectionSession("opentrail");
    var image = new byte[] { 10, 20, 30 };
    var manifest = CreateManifest("opentrail", "heltec_v4_bench", image)
        .Concat(new byte[] { (byte)' ' })
        .ToArray();
    using var bundle = CreateCandidateBundle(
        "opentrail",
        "heltec_v4_bench",
        image,
        manifestOverride: manifest);
    ExpectInvalidData(
        () => FirmwareBundleCandidateInspector.Inspect(bundle, context),
        "noncanonical manifest");
}

void UnexpectedArchiveEntryIsRejected()
{
    var (_, context) = CreateInspectionSession("opengauge");
    using var bundle = CreateCandidateBundle(
        "opengauge",
        "display_reference_target",
        new byte[] { 11, 22 },
        addUnexpectedEntry: true);
    ExpectInvalidData(
        () => FirmwareBundleCandidateInspector.Inspect(bundle, context),
        "unexpected archive entry");
}

void EmptySignatureIsRejected()
{
    var (_, context) = CreateInspectionSession("opentrail");
    using var bundle = CreateCandidateBundle(
        "opentrail",
        "heltec_v4_bench",
        new byte[] { 4, 3, 2, 1 },
        signatureOverride: new byte[FirmwareBundleCandidateInspector.SignatureBytes]);
    ExpectInvalidData(
        () => FirmwareBundleCandidateInspector.Inspect(bundle, context),
        "empty signature");
}

void UnknownManifestProductIsRejected()
{
    var (_, context) = CreateInspectionSession("opentrail");
    var image = new byte[] { 12, 34, 56 };
    using var bundle = CreateCandidateBundle("unknown", "unknown_target", image);
    ExpectInvalidData(
        () => FirmwareBundleCandidateInspector.Inspect(bundle, context),
        "unknown manifest product");
}

void DisplayCandidateUsesDisplaySession()
{
    var (controller, context) = CreateInspectionSession("opengauge");
    using var bundle = CreateCandidateBundle(
        "opengauge",
        "display_reference_target",
        new byte[] { 7, 14, 21 });
    var result = FirmwareBundleCandidateInspector.Inspect(bundle, context);
    Require(result.ProductMatched, "Display match");
    Require(controller.CanPublishOfflineBundleInspection(context, result), "Display current publication");
    Require(!result.AdmissionAllowed, "Display admission boundary");
}

void NoSelectionCannotMintInspectionContext()
{
    var controller = new LoaderSessionController();
    Require(!controller.TryCreateOfflineBundleInspectionContext(out var context), "empty context result");
    Require(context is null, "empty context value");
}

void ExactReselectionKeepsContextCurrent()
{
    var (controller, context) = CreateInspectionSession("opentrail");
    Require(controller.SelectProduct("opentrail"), "exact reselect");
    using var bundle = CreateCandidateBundle("opentrail", "heltec_v4_bench", new byte[] { 1, 2 });
    var result = FirmwareBundleCandidateInspector.Inspect(bundle, context);
    Require(controller.CanPublishOfflineBundleInspection(context, result), "reselection publication");
}

void ProductSwitchInvalidatesContext()
{
    var (controller, context) = CreateInspectionSession("opentrail");
    using var bundle = CreateCandidateBundle("opentrail", "heltec_v4_bench", new byte[] { 2, 3 });
    var result = FirmwareBundleCandidateInspector.Inspect(bundle, context);
    Require(controller.SelectProduct("opengauge"), "switch product");
    Require(!controller.CanPublishOfflineBundleInspection(context, result), "switched stale publication");
}

void BackToChooserInvalidatesContext()
{
    var (controller, context) = CreateInspectionSession("opengauge");
    using var bundle = CreateCandidateBundle("opengauge", "display_reference_target", new byte[] { 3, 4 });
    var result = FirmwareBundleCandidateInspector.Inspect(bundle, context);
    controller.ReturnToProductChoice();
    Require(!controller.CanPublishOfflineBundleInspection(context, result), "chooser stale publication");
}

void StreamPositionRestoresAfterFailure()
{
    var (_, context) = CreateInspectionSession("opentrail");
    using var bundle = CreateCandidateBundle(
        "opentrail",
        "heltec_v4_bench",
        new byte[] { 8, 6, 4, 2 },
        manifestImage: new byte[] { 1, 3, 5, 7 });
    bundle.Position = 3;
    ExpectInvalidData(
        () => FirmwareBundleCandidateInspector.Inspect(bundle, context),
        "failure position restore");
    Require(bundle.Position == 3, "failed inspection restores stream");
}

void MaximumCompressedImageBoundaryIsAccepted()
{
    var (_, context) = CreateInspectionSession("opentrail");
    var image = new byte[FirmwareBundleCandidateInspector.MaximumImageBytes];
    using var bundle = CreateCandidateBundle(
        "opentrail",
        "heltec_v4_bench",
        image,
        compressionLevel: CompressionLevel.Optimal);
    Require(bundle.Length < FirmwareBundleCandidateInspector.MaximumArchiveBytes, "compressed boundary archive");
    var result = FirmwareBundleCandidateInspector.Inspect(bundle, context);
    Require(result.ImageBytes == FirmwareBundleCandidateInspector.MaximumImageBytes, "maximum image bytes");
}

void CompressedMaximumPlusOneIsRejected()
{
    var (_, context) = CreateInspectionSession("opentrail");
    var image = new byte[FirmwareBundleCandidateInspector.MaximumImageBytes + 1];
    using var bundle = CreateCandidateBundle(
        "opentrail",
        "heltec_v4_bench",
        image,
        compressionLevel: CompressionLevel.Optimal);
    Require(bundle.Length < FirmwareBundleCandidateInspector.MaximumArchiveBytes, "compressed oversized archive");
    ExpectInvalidData(
        () => FirmwareBundleCandidateInspector.Inspect(bundle, context),
        "compressed maximum plus one");
}

void ForgedCentralDirectorySizeIsRejected()
{
    var (_, context) = CreateInspectionSession("opentrail");
    var image = new byte[] { 1, 2, 3, 4 };
    var imageDigest = Convert.ToHexString(SHA256.HashData(image)).ToLowerInvariant();
    var manifest = FirmwareBundleCandidateInspector.SerializeCanonicalManifest(
        "opentrail",
        "heltec_v4_bench",
        releaseGeneration: 1,
        imageBytes: 1,
        imageSha256: imageDigest,
        signerId: "0123456789abcdef");
    using var bundle = CreateCandidateBundle(
        "opentrail",
        "heltec_v4_bench",
        image,
        manifestOverride: manifest);
    RewriteCentralDirectoryUncompressedSize(bundle, "image.bin", 1);
    ExpectInvalidData(
        () => FirmwareBundleCandidateInspector.Inspect(bundle, context),
        "forged central directory size");
}

void OversizedManifestAndSignatureAreRejected()
{
    var (_, context) = CreateInspectionSession("opengauge");
    using var manifestBundle = CreateCandidateBundle(
        "opengauge",
        "display_reference_target",
        new byte[] { 1 },
        manifestOverride: new byte[FirmwareBundleCandidateInspector.MaximumManifestBytes + 1]);
    ExpectInvalidData(
        () => FirmwareBundleCandidateInspector.Inspect(manifestBundle, context),
        "oversized manifest");

    using var signatureBundle = CreateCandidateBundle(
        "opengauge",
        "display_reference_target",
        new byte[] { 1 },
        signatureOverride: new byte[FirmwareBundleCandidateInspector.SignatureBytes + 1]);
    ExpectInvalidData(
        () => FirmwareBundleCandidateInspector.Inspect(signatureBundle, context),
        "oversized signature");
}

void InspectionAuthorityCannotBeFabricated()
{
    Require(
        typeof(LoaderBundleInspectionContext).GetConstructors().Length == 0,
        "inspection context public constructor");
    Require(
        typeof(FirmwareBundleCandidateResult).GetConstructors().Length == 0,
        "inspection result public constructor");
}

void CrossControllerResultReuseIsRejected()
{
    var (firstController, context) = CreateInspectionSession("opentrail");
    using var bundle = CreateCandidateBundle("opentrail", "heltec_v4_bench", new byte[] { 5, 6, 7 });
    var result = FirmwareBundleCandidateInspector.Inspect(bundle, context);
    Require(firstController.CanPublishOfflineBundleInspection(context, result), "first controller publication");

    var secondController = ProviderLifecycleTests.CreateController("opentrail");
    Require(secondController.SelectProduct("opentrail"), "second controller select");
    Require(secondController.Snapshot.ProviderActive, "second controller provider active");
    Require(secondController.Snapshot.Revision == context.SessionRevision, "numeric revision collision prerequisite");
    Require(!secondController.CanPublishOfflineBundleInspection(context, result), "cross-controller publication");
}
static (LoaderSessionController Controller, LoaderBundleInspectionContext Context)
    CreateInspectionSession(string productKey)
{
    var controller = ProviderLifecycleTests.CreateController(productKey);
    Require(controller.SelectProduct(productKey), "select inspection product " + productKey);
    Require(controller.TryCreateOfflineBundleInspectionContext(out var context), "create inspection context " + productKey);
    return (controller, context ?? throw new InvalidOperationException("Inspection context missing."));
}
static MemoryStream CreateCandidateBundle(
    string productKey,
    string targetKey,
    byte[] image,
    byte[]? manifestImage = null,
    byte[]? manifestOverride = null,
    byte[]? signatureOverride = null,
    bool addUnexpectedEntry = false,
    CompressionLevel compressionLevel = CompressionLevel.NoCompression)
{
    var output = new MemoryStream();
    using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
    {
        WriteEntry(
            archive,
            "manifest.json",
            manifestOverride ?? CreateManifest(productKey, targetKey, manifestImage ?? image),
            compressionLevel);
        WriteEntry(archive, "image.bin", image, compressionLevel);

        var signature = signatureOverride ??
            Enumerable.Repeat((byte)0x5a, FirmwareBundleCandidateInspector.SignatureBytes).ToArray();
        WriteEntry(archive, "manifest.sig", signature, compressionLevel);
        if (addUnexpectedEntry)
        {
            WriteEntry(archive, "unexpected.txt", new byte[] { 1 }, compressionLevel);
        }
    }
    output.Position = 0;
    return output;
}

static byte[] CreateManifest(string productKey, string targetKey, byte[] image)
{
    var digest = Convert.ToHexString(SHA256.HashData(image)).ToLowerInvariant();
    return FirmwareBundleCandidateInspector.SerializeCanonicalManifest(
        productKey,
        targetKey,
        releaseGeneration: 1,
        imageBytes: checked((uint)image.Length),
        imageSha256: digest,
        signerId: "0123456789abcdef");
}

static void WriteEntry(
    ZipArchive archive,
    string name,
    byte[] bytes,
    CompressionLevel compressionLevel)
{
    var entry = archive.CreateEntry(name, compressionLevel);
    using var stream = entry.Open();
    stream.Write(bytes);
}

static void RewriteCentralDirectoryUncompressedSize(
    MemoryStream bundle,
    string entryName,
    uint replacementSize)
{
    var bytes = bundle.ToArray();
    var expectedName = Encoding.UTF8.GetBytes(entryName);
    var matches = 0;

    for (var offset = 0; offset <= bytes.Length - 46; offset++)
    {
        if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4)) != 0x02014b50)
        {
            continue;
        }

        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 28, 2));
        var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 30, 2));
        var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 32, 2));
        var recordLength = 46 + nameLength + extraLength + commentLength;
        if (offset + recordLength > bytes.Length)
        {
            throw new InvalidDataException("Test ZIP central-directory record is truncated.");
        }

        if (bytes.AsSpan(offset + 46, nameLength).SequenceEqual(expectedName))
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                bytes.AsSpan(offset + 24, 4),
                replacementSize);
            matches++;
        }
        offset += recordLength - 1;
    }

    Require(matches == 1, "central-directory entry match");
    bundle.Position = 0;
    bundle.Write(bytes);
    bundle.SetLength(bytes.Length);
    bundle.Position = 0;
}

static void ExpectInvalidData(Action action, string name)
{
    try
    {
        action();
    }
    catch (InvalidDataException)
    {
        return;
    }
    throw new InvalidOperationException("FAILED: expected InvalidDataException for " + name);
}
static void Require(bool condition, string name)
{
    if (!condition)
    {
        throw new InvalidOperationException("FAILED: " + name);
    }
}

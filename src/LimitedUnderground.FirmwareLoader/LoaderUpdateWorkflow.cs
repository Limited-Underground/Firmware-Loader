using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace LimitedUnderground.FirmwareLoader;

internal sealed class LoaderDeviceChoice
{
    internal LoaderDeviceChoice(HostSelection selection, int number, bool qualification, string qualificationBoardName)
    {
        Selection = selection;
        DisplayName = qualification ? Msg.F("HeltecV4HTITWB32LAFV42", qualificationBoardName) :
            Msg.F("HeltecV4BoardOnUSBHTIT", number);
    }
    internal HostSelection Selection { get; }
    public string DisplayName { get; }
}

// L9: the support file for a tester session that stopped before an install could be prepared
// (no workflow yet) or whose worker connection failed. Fixed labelled fields and the Loader's own
// visible messages only: never ports, serial numbers, MAC addresses, paths or keys.
internal static class LoaderSupportFile
{
    internal static string LoaderVersion =>
        typeof(LoaderSupportFile).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    internal static string ForMessage(DateTimeOffset now, string loaderVersion, string heading, string detail, bool confirmationSent)
    {
        var lines = new[]
        {
            Msg.T("LimitedUndergroundFirmwareLoaderSupportFile"),
            Msg.F("CreatedUTC0YyyyMMDd", now.UtcDateTime),
            Msg.F("LoaderVersion", loaderVersion),
            Msg.T("SessionAssignedBoard"),
            Msg.F("Status", heading),
            Msg.F("Detail", detail.Replace("\r", " ").Replace("\n", " ")),
            Msg.F("WriteConfirmed", (confirmationSent ? Msg.T("Yes") : Msg.T("No"))),
        };
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }
}

// One line of the install step list (L9 tester flow). Text only; no device identifiers.
internal enum LoaderStepStatus { Waiting, Active, Done, Failed, NotReached }
internal sealed record LoaderStep(string Label, LoaderStepStatus Status)
{
    public string Mark => Status switch
    {
        LoaderStepStatus.Done => "\u2713",
        LoaderStepStatus.Active => "\u25B6",
        LoaderStepStatus.Failed => "\u2717",
        LoaderStepStatus.NotReached => "-",
        _ => "\u25CB",
    };
    public string StatusText => Status switch
    {
        LoaderStepStatus.Done => "done",
        LoaderStepStatus.Active => Msg.T("InProgress"),
        LoaderStepStatus.Failed => Msg.T("StoppedHere"),
        LoaderStepStatus.NotReached => Msg.T("NotReached"),
        _ => "waiting",
    };
}

// UI-thread owned. Production has no factory or choices. Tests inject the accepted
// host engine, while the actual WPF controls and action handlers remain identical.
internal sealed class LoaderUpdateWorkflow : INotifyPropertyChanged
{
    private readonly Func<bool, HostSelection, HostUpdateEngine>? factory;
    private HostUpdateEngine? engine;
    private LoaderDeviceChoice? selected;
    private bool confirmed, running, recovery, uncertain;
    private volatile bool admissionStorageFailed;
    internal void ReportAdmissionStorageFailure() => admissionStorageFailed = true;
    private int lastStage = -1;  // furthest install step seen while running (0 check .. 3 start)
    private long revision;
    private string heading = Msg.T("InstallationUnavailable");
    private string detail = Msg.T("TrustedReleaseAdmissionAndASupported");
    internal LoaderUpdateWorkflow() { Choices = Array.Empty<LoaderDeviceChoice>(); }
    private readonly bool production;
    private readonly string qualificationBoardName = Msg.T("BoardA");
    internal LoaderUpdateWorkflow(IEnumerable<HostSelection> choices, Func<bool, HostSelection, HostUpdateEngine> factory,
        bool production = false, string? qualificationBoardName = null)
    {
        this.factory = factory;
        this.production = production;
        this.qualificationBoardName = qualificationBoardName ?? Msg.T("BoardA");
        // Never project caller-supplied identifiers/paths into the visible device list.
        Choices = choices.Where(s => s.Target == "heltec_v4_bench" && s.Model == "HTIT-WB32LAF V4.2" && s.Generation != 0)
            .Select((s, i) => new LoaderDeviceChoice(s, i + 1, production, this.qualificationBoardName)).ToArray();
        heading = Msg.T("ChooseTheIntendedDevice");
        detail = Msg.T("NoDeviceIsSelectedAutomaticallyChoose");
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public IReadOnlyList<LoaderDeviceChoice> Choices { get; private set; }
    public bool IsFixture => factory is not null && !production;
    public bool IsProduction => factory is not null && production;
    public string SessionLabel => IsProduction ? Msg.F("QUALIFICATIONRELEASEOnlyWritesToThe", qualificationBoardName) :
        IsFixture ? Msg.T("SIMULATEDREVIEWNoPhysicalDeviceOperation") : Msg.T("PREVIEWInspectionOnly");
    public string DeviceInstruction => IsProduction
        ? Msg.F("ChooseBelowKeepOnlyTheAssigned", qualificationBoardName)
        : Msg.T("ChooseTheBoard");
    public string Heading => heading;
    public string Detail => detail;
    public string Target => selected is null ? Msg.T("TargetNoDeviceSelected") : Msg.F("TargetHTITWB32LAFV42", LoaderProductCatalog.Trail.DisplayName);
    public string Selection => selected is null ? Msg.T("DeviceNoneSelected") : selected.DisplayName;
    public string Firmware => engine is null ? Msg.T("FirmwareNoAdmittedFile") :
        Msg.F("FirmwareGenerationCompatibility2Bytes", engine.ReleaseManifest.Generation, engine.ReleaseManifest.Compatibility, engine.ReleaseManifest.ImageLength);
    public string ImageDigest => engine is null ? Msg.T("ImageSHA256Unavailable") : Msg.F("ImageSHA256", engine.ReleaseManifest.ImageDigest);
    public string ActionLabel => recovery ? Msg.T("RestoreReviewedOriginal") : Msg.T("StartReviewedUpdate");
    public string ConfirmationLabel => recovery ? Msg.T("IConfirmThisDeviceAndThe") : Msg.T("IConfirmThisDeviceAndThe2");
    public bool CanChoose => factory is not null && Choices.Count > 0;
    public bool CanConfirm => engine?.State == HostUpdateState.Ready && !running;
    public bool CanStart => CanConfirm && confirmed && (!uncertain || recovery);
    public bool CanCancel => running || engine?.State == HostUpdateState.Ready;
    public bool CanReviewRecovery => !IsProduction && uncertain && !running && selected is not null;
    // ---- L9 tester flow: step list, plain summary, next step, support file ----
    // The one tester support contact (D-213). Every message that sends a tester to the support file uses SupportContact.
    internal const string SupportEmail = "admin@limitedunderground.com";
    internal static string SupportAt => Msg.F("SupportAt", SupportEmail);
    internal static string AdmissionStorageMessage => Msg.F("TheLoaderCouldNotReadOr", SupportAt);
    internal static string SupportContact => Msg.F("EmailTheSupportFileAndA", SupportEmail);
    internal static string[] StepLabels => new[] { Msg.T("CheckTheBoard"), Msg.T("WriteTheFirmware"), Msg.T("VerifyTheWrittenBytes"), Msg.T("CheckThatItStarts") };
    public IReadOnlyList<LoaderStep> Steps => BuildSteps();
    public double ProgressValue => Steps.Count(s => s.Status == LoaderStepStatus.Done) / (double)StepLabels.Length;
    public string Summary => engine is null ? Msg.T("NoFirmwareReleaseIsReadyTo") :
        engine.State switch
        {
            HostUpdateState.Verified =>
                Msg.F("InstalledReleaseGenerationOn2Firmware", LoaderProductCatalog.Trail.DisplayName, engine.ReleaseManifest.Generation, (IsProduction && qualificationBoardName == Msg.T("BoardA") ? Msg.T("BoardALower") : Msg.T("TheSelectedBoard"))),
            HostUpdateState.Recovered =>
                Msg.F("RestoredReleaseGenerationFirmwareAndStartup", LoaderProductCatalog.Trail.DisplayName, engine.ReleaseManifest.Generation),
            HostUpdateState.OutcomeUnknown or HostUpdateState.RecoveryReview =>
                Msg.F("TheFirmwareNowOnTheBoard", LoaderProductCatalog.Trail.DisplayName, engine.ReleaseManifest.Generation),
            _ => recovery ? Msg.F("PutBackReleaseOnSelectedBoard", LoaderProductCatalog.Trail.DisplayName, engine.ReleaseManifest.Generation) :
                Msg.F("InstallReleaseOnSelectedBoard", LoaderProductCatalog.Trail.DisplayName, engine.ReleaseManifest.Generation),
        };
    public string NextStep => NextStepText();
    public bool CanSaveSupportFile => engine is not null || uncertain || admissionStorageFailed;
    public bool IsBusy => running;
    public bool IsIndeterminate => running;
    public bool Confirmed { get => confirmed; set { confirmed = value && CanConfirm; Changed(); } }
    public LoaderDeviceChoice? SelectedChoice
    {
        get => selected;
        set
        {
            if (ReferenceEquals(selected, value)) return;
            Retire();
            selected = value is not null && Choices.Any(c => ReferenceEquals(c, value)) ? value : null;
            recovery = false;
            if (selected is null) { heading = uncertain ? Msg.T("PreviousAttemptOutcomeUnknown") : Msg.T("ChooseTheIntendedDevice"); detail = uncertain ? Msg.T("NoDeviceIsSelectedAnEarlier") : Msg.T("NoDeviceIsSelectedAnEarlier2"); }
            else Prepare(false);
            Changed();
        }
    }
    private void Retire()
    {
        revision++;
        lastStage = -1;
        if (running) uncertain = true;
        try { engine?.Cancel(); } catch (Exception) { uncertain = true; }
        engine = null; running = false; confirmed = false; admissionStorageFailed = false;
    }
    internal void Invalidate()
    {
        Retire(); selected = null; Choices = Array.Empty<LoaderDeviceChoice>(); recovery = false;
        heading = uncertain ? Msg.T("PreviousAttemptOutcomeUnknown") : Msg.T("InstallationUnavailable");
        detail = uncertain ? Msg.T("ThePreviousAttemptWasInterruptedDo") :
            Msg.T("TheProductFileOrSessionChanged");
        Changed();
    }
    private void Prepare(bool forRecovery)
    {
        if (selected is null || factory is null) return;
        try
        {
            engine = factory(forRecovery, selected.Selection);
            if (!forRecovery && engine.State == HostUpdateState.RecoveryReview)
            { uncertain = true; Refresh(); return; }
            if (!engine.Select(selected.Selection)) { Refresh(); return; }
            recovery = forRecovery;
            if (uncertain && !forRecovery)
            { heading = Msg.T("RecoveryReviewRequired"); detail = Msg.T("APreviousAttemptIsUnresolvedReview"); }
            else Refresh();
        }
        catch (Exception) when (admissionStorageFailed && !uncertain)
        { engine = null; heading = Msg.T("PreflightBlocked"); detail = Msg.F("NothingWasWritten", AdmissionStorageMessage); }
        catch (Exception)
        { engine = null; heading = uncertain ? Msg.T("PreviousAttemptOutcomeUnknown") : Msg.T("PreflightBlocked"); detail = uncertain ? Msg.T("ThisPreflightFailedAndAnEarlier") : Msg.T("TheRequiredDeviceFileAuthorityOr"); }
    }
    internal void ReviewRecovery()
    {
        if (!CanReviewRecovery) return;
        Retire(); recovery = true; Prepare(true); Changed();
    }
    internal void Cancel()
    {
        if (!CanCancel) return;
        try { engine?.Cancel(); } catch (Exception) { uncertain = true; }
        confirmed = false;
        if (running) { uncertain = true; heading = Msg.T("StoppingOutcomeUnknown"); detail = Msg.T("NoFurtherCommandsWillBeScheduled"); }
        else Refresh();
        Changed();
    }
    // Panel timer tick. While an attempt runs, refresh progress. While Ready and idle, passively
    // revalidate the selected device and authority so a disconnect, reconnect or authority change
    // clears the confirmation immediately rather than surfacing only when Start is pressed.
    internal void Poll()
    {
        if (running) { Refresh(); return; }
        if (engine is null || engine.State != HostUpdateState.Ready) return;
        if (!engine.Revalidate()) { confirmed = false; Refresh(); }
    }
    internal Task WhenQuiescent => engine?.WhenQuiescent ?? Task.CompletedTask;

    internal async Task StartAsync()
    {
        if (!CanStart || engine is null) return;
        var operation = engine; var operationRevision = revision;
        var token = operation.Confirm(); confirmed = false; running = true; lastStage = 1; Changed();
        try { await operation.RunAsync(token); }
        catch (Exception)
        {
            if (revision != operationRevision || !ReferenceEquals(engine, operation)) return;
            uncertain = true; running = false; heading = Msg.T("OutcomeUnknownRecoveryReviewRequired");
            detail = Msg.T("TheAttemptDidNotFinishReliably");
            Changed(); return;
        }
        if (revision != operationRevision || !ReferenceEquals(engine, operation)) return;
        running = false; Refresh();
    }
    internal void Refresh()
    {
        if (engine is null) { Changed(); return; }
        var state = engine.State;
        int stage = StageOf(state);
        if (running && stage > lastStage) lastStage = stage;
        if (state is HostUpdateState.OutcomeUnknown or HostUpdateState.RecoveryReview) uncertain = true;
        (heading, detail) = state switch
        {
            HostUpdateState.Ready => (recovery ? Msg.T("RecoveryChecksPassed") : Msg.T("PreflightChecksPassed"), recovery ?
                Msg.T("ReviewTheSelectedDeviceAndExact") :
                Msg.T("ReviewTheTargetAndSelectedDevice")),
            HostUpdateState.Writing or HostUpdateState.Recovering => (recovery ? Msg.T("RestoringOriginal") : Msg.T("WritingUpdate"), Msg.T("WriteProgressIsNotVerificationDo")),
            HostUpdateState.Readback or HostUpdateState.RecoveryReadback => (Msg.T("WrittenVerifyingBytes"), Msg.T("CheckingTheDeviceSOwnChecksum")),
            HostUpdateState.BootWait or HostUpdateState.RecoveryBootWait => (Msg.T("BytesVerifiedCheckingStartup"), Msg.T("WaitingForTheExactFirmwareIdentity")),
            HostUpdateState.Verified => (Msg.T("UpdateVerified"), Msg.T("TheWrittenImageChecksumProtectedRegions")),
            HostUpdateState.Recovered => (Msg.T("OriginalRestored"), Msg.T("TheIndependentlyVerifiedOriginalStartedCorrectly")),
            HostUpdateState.OutcomeUnknown => (Msg.T("OutcomeUnknownRecoveryReviewRequired"), UnknownCause(engine) + " " + (engine.BytesVerified ?
                Msg.T("ImageBytesWereVerifiedButThe") :
                Msg.T("TheAttemptMayHaveChangedThe"))),
            HostUpdateState.RecoveryReview => (Msg.T("RecoveryReviewRequired"), Msg.T("AnEarlierAttemptIsUnresolvedSelect")),
            HostUpdateState.NoWriteStopped => NoWriteStatus(engine),
            _ => (Msg.T("ChooseTheIntendedDevice"), Msg.T("NothingIsSelectedAutomaticallyAnExplicit"))
        };
        if (uncertain && state == HostUpdateState.NoWriteStopped)
        { heading = Msg.T("PreviousAttemptOutcomeUnknown"); detail = Msg.T("ThisSelectionDidNotStartA"); }
        if (state == HostUpdateState.Recovered) uncertain = false;
        Changed();
    }
    private static int StageOf(HostUpdateState state) => state switch
    {
        HostUpdateState.Ready => 0,
        HostUpdateState.Writing or HostUpdateState.Recovering => 1,
        HostUpdateState.Readback or HostUpdateState.RecoveryReadback => 2,
        HostUpdateState.BootWait or HostUpdateState.RecoveryBootWait => 3,
        HostUpdateState.Verified or HostUpdateState.Recovered => 4,
        _ => -1,
    };

    private IReadOnlyList<LoaderStep> BuildSteps()
    {
        var status = new LoaderStepStatus[StepLabels.Length];
        var state = engine?.State ?? HostUpdateState.DeviceUnselected;
        int stage = StageOf(state);
        if (engine is null || state == HostUpdateState.DeviceUnselected)
        {
            if (uncertain) { for (int i = 0; i < status.Length; i++) status[i] = LoaderStepStatus.NotReached; }
        }
        else if (state == HostUpdateState.NoWriteStopped)
        {
            status[0] = LoaderStepStatus.Failed;
            for (int i = 1; i < status.Length; i++) status[i] = LoaderStepStatus.NotReached;
        }
        else if (state is HostUpdateState.OutcomeUnknown or HostUpdateState.RecoveryReview)
        {
            // Stopped at the furthest step reached; verified bytes mean the write and the byte check passed.
            int failed = engine.BytesVerified || engine.Refusal is "boot-identity-health" or "completion-marker" ? 3 :
                engine.Refusal == "independent-readback" ? 2 : Math.Max(lastStage, engine.AttemptStarted ? 1 : 0);
            for (int i = 0; i < status.Length; i++)
                status[i] = i < failed ? LoaderStepStatus.Done : i == failed ? LoaderStepStatus.Failed : LoaderStepStatus.NotReached;
        }
        else
        {
            for (int i = 0; i < status.Length; i++)
                status[i] = i < stage || (i == 0 && stage == 0) ? LoaderStepStatus.Done :
                    i == stage && running ? LoaderStepStatus.Active : LoaderStepStatus.Waiting;
        }
        return StepLabels.Select((label, i) => new LoaderStep(label, status[i])).ToArray();
    }

    private string NextStepText()
    {
        if (engine is null)
            return uncertain || admissionStorageFailed ? Msg.F("DoNotRetrySaveASupport", SupportContact) :
                Choices.Count == 0 ? Msg.T("ConnectOneHeltecV4BoardAnd") : Msg.T("ChooseTheBoardToInstallOn");
        return engine.State switch
        {
            HostUpdateState.Ready when uncertain && !recovery => Msg.F("AnEarlierInstallDidNotFinish", SupportContact),
            HostUpdateState.Ready => Msg.T("TickTheConfirmationBoxThenPress"),
            HostUpdateState.Writing or HostUpdateState.Readback or HostUpdateState.BootWait or
            HostUpdateState.Recovering or HostUpdateState.RecoveryReadback or HostUpdateState.RecoveryBootWait =>
                Msg.T("KeepTheBoardPluggedInUntil"),
            HostUpdateState.Verified => Msg.T("DoneTheBoardIsRunningThe"),
            HostUpdateState.Recovered => Msg.F("ThePreviousFirmwareIsBackSave", SupportContact),
            HostUpdateState.NoWriteStopped when uncertain || admissionStorageFailed || engine.UncertaintyMarkerRetained =>
                Msg.F("StopHereSaveASupportFile", SupportContact),
            HostUpdateState.NoWriteStopped when engine.Refusal == "prewrite-check" =>
                Msg.T("NothingWasWrittenCheckThatOnly"),
            HostUpdateState.NoWriteStopped when engine.BindingFault is HostBindingFault.DeviceChanged =>
                Msg.T("NothingWasWrittenConnectOnlyThe"),
            HostUpdateState.NoWriteStopped when engine.BindingFault is HostBindingFault.DeviceDisconnected =>
                Msg.T("NothingWasWrittenPlugTheBoard"),
            HostUpdateState.NoWriteStopped => Msg.F("NothingWasWrittenSaveASupport", SupportContact),
            HostUpdateState.OutcomeUnknown when engine.Refusal == "board-changed" =>
                Msg.F("DoNotRetryConnectOnlyThe", SupportContact),
            HostUpdateState.OutcomeUnknown or HostUpdateState.RecoveryReview when IsProduction =>
                Msg.F("DoNotUnplugRetryOrReset", SupportContact),
            HostUpdateState.OutcomeUnknown or HostUpdateState.RecoveryReview =>
                Msg.F("DoNotUnplugRetryOrReset2", SupportContact),
            _ => Msg.T("ChooseTheBoardToInstallOn"),
        };
    }

    // Plain-text support file (fixed fields only). Never includes ports, serial numbers, MAC
    // addresses, paths, keys or other device identifiers (AGENTS.md "Fail-closed safety and privacy").
    internal string SupportReport(DateTimeOffset now, string loaderVersion)
    {
        var lines = new List<string>
        {
            Msg.T("LimitedUndergroundFirmwareLoaderSupportFile"),
            Msg.F("CreatedUTC0YyyyMMDd", now.UtcDateTime),
            Msg.F("LoaderVersion", loaderVersion),
            Msg.F("Session", (IsProduction ? Msg.T("SessionQualificationRelease") : IsFixture ? Msg.T("SessionSimulatedReview") : Msg.T("SessionPreview"))),
            Msg.F("Mode", (recovery ? Msg.T("ModePutBack") : Msg.T("ModeInstall"))),
            Msg.F("Status", Heading),
            Msg.F("Detail", Detail),
            Msg.T("Steps") + string.Join("; ", Steps.Select(s => $"{s.Label}: {s.StatusText}")),
            Msg.F("EarlierAttemptUnresolved", (uncertain ? Msg.T("Yes") : Msg.T("No"))),
        };
        if (engine is not null)
        {
            lines.Add(Msg.F("EngineState", engine.State));
            lines.Add(Msg.F("StopReasonCode", (engine.Refusal.Length == 0 ? Msg.T("None") : engine.Refusal)));
            lines.Add(Msg.F("BindingCheck", engine.BindingFault));
            lines.Add(Msg.F("WriteStarted", (engine.AttemptStarted ? Msg.T("Yes") : Msg.T("No"))));
            lines.Add(Msg.F("BytesVerified", (engine.BytesVerified ? Msg.T("Yes") : Msg.T("No"))));
            lines.Add(Msg.F("StartUpChecks", engine.StartupChecks));
            lines.Add(Msg.F("SafetyJournalKeptItsRecord", (engine.UncertaintyMarkerRetained ? Msg.T("Yes") : Msg.T("No"))));
            lines.Add(Msg.F("ReleaseGeneration", engine.ReleaseManifest.Generation));
            lines.Add(Msg.F("ReleaseCompatibility", engine.ReleaseManifest.Compatibility));
            lines.Add(Msg.F("ImageBytes", engine.ReleaseManifest.ImageLength));
            lines.Add(Msg.F("ImageSHA256", engine.ReleaseManifest.ImageDigest));
        }
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    // Fixed status text chosen from the engine's fixed refusal and binding-fault codes only.
    // No adapter, exception or device-identifying text can reach these strings.
    private (string Heading, string Detail) NoWriteStatus(HostUpdateEngine engine)
    {
        var fault = engine.BindingFault;
        string heading = !engine.AttemptStarted && fault == HostBindingFault.DeviceDisconnected ? Msg.T("DeviceDisconnected") :
            !engine.AttemptStarted && fault == HostBindingFault.DeviceChanged ? Msg.T("DeviceChangedSelectItAgain") :
            Msg.T("StoppedBeforeWriting");
        string next = fault is HostBindingFault.DeviceDisconnected or HostBindingFault.DeviceChanged or HostBindingFault.DeviceUnselected
            ? Msg.T("ReconnectOrChooseTheIntendedDevice")
            : Msg.T("ReviewTheChecksBeforeANew");
        string journal = engine.UncertaintyMarkerRetained
            ? Msg.T("TheSafetyJournalCouldNotConfirm")
            : "";
        if (admissionStorageFailed) return (heading, Msg.F("NoUpdateCommandWasSent", AdmissionStorageMessage) + journal);
        return (heading, StopCause(engine) + Msg.T("NoUpdateCommandWasSent2") + journal + " " + next);
    }

    private static string StopCause(HostUpdateEngine engine) => engine.Refusal switch
    {
        "exclusive-owner" => Msg.T("AnotherLoaderOperationCurrentlyOwnsThe"),
        "uncertainty-marker" => Msg.T("TheSafetyJournalCouldNotRecord"),
        "deadline" => Msg.T("TheOperationTimeLimitExpiredBefore"),
        "confirmation-consumed" => Msg.T("ThatConfirmationWasAlreadyUsed"),
        "adapter-cancel-failure" => Msg.T("CancellationCouldNotBeConfirmedCleanly"),
        "adapter-or-authority-failure" => Msg.T("ARequiredCheckFailedUnexpectedly"),
        "prewrite-check" => Msg.T("TheBoardDidNotAnswerThe"),
        "board-changed" => BoardChanged,
        _ => FaultSentence(engine.BindingFault),
    };

    private string UnknownCause(HostUpdateEngine engine)
    {
        if (admissionStorageFailed) return AdmissionStorageMessage;
        bool bindingChanged = engine.BindingFault is not (HostBindingFault.None or HostBindingFault.Cancelled);
        return engine.Refusal switch
        {
            "board-changed" when engine.WriteConfirmed => Msg.F("TheApprovedBoardWasWrittenBefore", BoardChanged),
            "board-changed" => Msg.F("NothingWasWrittenToEitherBoard", BoardChanged),
            "independent-readback" => Msg.T("ReadbackDidNotMatchTheAdmitted"),
            "boot-identity-health" => Msg.T("StartupDidNotReportTheExact"),
            "deadline" => Msg.T("TheDeviceDidNotFinishWithin"),
            "completion-marker" => Msg.T("EveryCheckPassedButTheSafety"),
            "adapter-or-authority-failure" => Msg.T("TheDeviceConnectionReportedAFailure"),
            "adapter-cancel-failure" => Msg.T("CancellationCouldNotBeConfirmedWhile"),
            _ when bindingChanged => Msg.T("TheConnectionOrAuthorityChangedDuring") + FaultSentence(engine.BindingFault),
            "cancelled" => Msg.T("TheAttemptWasCancelledAfterA"),
            _ => Msg.T("TheAttemptStoppedWhileACommand"),
        };
    }

    private static string BoardChanged => Msg.T("ADifferentBoardAnsweredOnThe");

    private static string FaultSentence(HostBindingFault fault) => fault switch
    {
        HostBindingFault.Cancelled => Msg.T("TheAttemptWasCancelled"),
        HostBindingFault.AuthorityChanged => Msg.T("TheProductSessionInspectedFileOr"),
        HostBindingFault.DeviceUnselected => Msg.T("NoDeviceIsSelected"),
        HostBindingFault.DeviceDisconnected => Msg.T("TheSelectedDeviceIsNoLonger"),
        HostBindingFault.DeviceChanged => Msg.T("TheConnectedDeviceChangedOrReconnected"),
        HostBindingFault.DeviceNotSupported => Msg.T("TheSelectedDeviceDoesNotMatch"),
        HostBindingFault.ProfileIncomplete => Msg.T("TheAdapterTimingAndSideEffect"),
        HostBindingFault.JournalState => Msg.T("AnUnresolvedEarlierAttemptOrA"),
        HostBindingFault.CheckFailed => Msg.T("TheDeviceOrAuthorityCheckCould"),
        _ => Msg.T("SelectionFileAuthorityOrConfirmationIs"),
    };

    private void Changed([CallerMemberName] string? ignored = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}

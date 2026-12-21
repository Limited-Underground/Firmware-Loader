using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace LimitedUnderground.FirmwareLoader;

public partial class MainWindow : Window
{
    private readonly LoaderSessionController session = new(
        LoaderProductionProviders.Factories,
        LoaderProductionProviders.SignerTrustPolicies);
    private CancellationTokenSource? dailyCancellation;

    public MainWindow()
    {
        InitializeComponent();
        Title = LoaderProductCatalog.WindowTitle;
        PublishSession();
    }

    protected override void OnClosed(EventArgs eventArgs)
    {
        dailyCancellation?.Cancel();
        ClearInspection();
        session.Dispose();
        base.OnClosed(eventArgs);
    }

    private void ProductChoiceButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is not Button { Tag: string engineeringKey } ||
            !session.SelectProduct(engineeringKey))
        {
            return;
        }

        ClearInspection();
        PublishSession();
    }

    private void BackButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        ClearInspection();
        session.ReturnToProductChoice();
        PublishSession();
    }

    private void ChooseBundleButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;

        var dialog = new OpenFileDialog
        {
            Title = Msg.T("ChooseAFirmwareCandidateToInspect"),
            Filter = Msg.T("FirmwareCandidateArchivesZipZipAll"),
            CheckFileExists = true,
            AddToRecent = false,
            Multiselect = false,
            ValidateNames = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        ClearInspection();
        OfflineBundleInspectionOutcome outcome;
        try
        {
            using var candidate = new FileStream(
                dialog.FileName,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            outcome = OfflineBundleInspectionWorkflow.Inspect(session, candidate);
        }
        catch (IOException)
        {
            outcome = OfflineBundleInspectionWorkflow.FileUnavailable();
        }
        catch (UnauthorizedAccessException)
        {
            outcome = OfflineBundleInspectionWorkflow.FileUnavailable();
        }

        PublishInspection(outcome);
    }

    private void PublishInspection(OfflineBundleInspectionOutcome outcome)
    {
        InspectionHeading.Text = outcome.Heading;
        InspectionSummary.Text = outcome.Summary;
        InspectionProduct.Text = Msg.F("Product", outcome.ProductKey);
        InspectionTarget.Text = Msg.F("Target", outcome.TargetKey);
        InspectionGeneration.Text = Msg.F("ReleaseGeneration", outcome.ReleaseGeneration);
        InspectionImageBytes.Text = Msg.F("ImageBytes", outcome.ImageBytes);
        InspectionStructure.Text = Msg.F("Structure", outcome.StructureStatus);
        InspectionDigest.Text = outcome.Published
            ? Msg.F("ImageSHA2562", outcome.ImageDigestStatus, outcome.ImageSha256)
            : Msg.F("ImageSHA256", outcome.ImageDigestStatus);
        InspectionSignature.Text = Msg.F("Signature", outcome.SignatureStatus);
        InspectionTrust.Text = Msg.F("SignerTrust", outcome.SignerTrustStatus);
        InspectionAdmission.Text = Msg.F("InstallationAdmission", outcome.AdmissionStatus);
        InspectionResultPanel.Visibility = Visibility.Visible;
        InspectionHeading.Focus();
    }

    private static string PreviewFooter => Msg.T("CheckingTheBoardRestartsItInstalling");
    private static string QualificationFooter => Msg.T("QUALIFICATIONINSTALLBoardAOnlyConfirm");

    private void ClearInspection()
    {
        SafetyFooter.Text = PreviewFooter;
        dailySupport = null;
        DailySupportButton.Visibility = Visibility.Collapsed;
        ShowNextStep(string.Empty);
        UpdatePanel.Invalidate();
        UpdatePanel.Visibility = Visibility.Collapsed;
        InspectionResultPanel.Visibility = Visibility.Collapsed;
        InspectionHeading.Text = string.Empty;
        InspectionSummary.Text = string.Empty;
        InspectionProduct.Text = string.Empty;
        InspectionTarget.Text = string.Empty;
        InspectionGeneration.Text = string.Empty;
        InspectionImageBytes.Text = string.Empty;
        InspectionStructure.Text = string.Empty;
        InspectionDigest.Text = string.Empty;
        InspectionSignature.Text = string.Empty;
        InspectionTrust.Text = string.Empty;
        InspectionAdmission.Text = string.Empty;
    }

    private void PublishSession()
    {
        var snapshot = session.Snapshot;
        ProductChoicePanel.Visibility = snapshot.HasProduct
            ? Visibility.Collapsed
            : Visibility.Visible;
        SelectedProductPanel.Visibility = snapshot.HasProduct
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (snapshot.Product is null)
        {
            SelectedProductName.Text = string.Empty;
            SelectedProductDescription.Text = string.Empty;
            SelectedProductStatus.Text = string.Empty;
            ContinueButton.IsEnabled = false;
            return;
        }

        SelectedProductName.Text = snapshot.Product.DisplayName;
        SelectedProductDescription.Text = snapshot.Product.Description;
        SelectedProductStatus.Text = snapshot.OfflineBundleInspectionAvailable
            ? Msg.T("ConnectOnlyYourAssignedMeshTrailBoard")
            : snapshot.Status;
        ContinueButton.IsEnabled = snapshot.OfflineBundleInspectionAvailable;
        InstallReleaseButton.IsEnabled = snapshot.OfflineBundleInspectionAvailable;
    }

    private BoardCheckConsent ConfirmBoardCheck()
    {
        string message = Msg.T("ConnectOnlyYourAssignedMeshTrailBoard2");
        if (MessageBox.Show(this, message, Msg.T("RestartAndCheckTheBoard"), MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            return BoardCheckConsent.Granted;

        ShowInstallMessage(Msg.T("BoardCheckCancelled"), Msg.T("TheLoaderDidNotContactThe"));
        return BoardCheckConsent.Declined;
    }

    // L7 step 5 (D-063, D-065): the one qualification install path. It runs only with administrator
    // rights (the operation journal and board A pin are administrator-only) and only for board A.
    private async void InstallReleaseButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        ClearInspection();
        if (!MachineRecoveryStorePolicy.IsElevatedAdministrator() || MachineRecoveryStorePolicy.HasDailyState || DailyLoaderClient.HasRegisteredTask())
        {
            await RunDailyQualificationAsync();
            return;
        }
        var runtime = PackagedFlashRuntime.OpenInstalled();
        string helper = Path.Combine(AppContext.BaseDirectory, "flash-helper", "lu_flash_helper.py");
        if (runtime is null || !ProcessFlashHelperRunner.FileMatches(helper, BenchFlash.HelperSha256))
        {
            ShowInstallMessage(Msg.T("FlashToolUnavailable"), Msg.T("TheFirmwareLoaderPackageIsIncomplete"));
            return;
        }
        try { _ = MachineRecoveryStorePolicy.Open(); }
        catch (Exception)
        {
            ShowInstallMessage(Msg.T("RecoveryStorageUnavailable"), Msg.T("RunTheFirmwareLoaderSetupIf"));
            return;
        }
        var dialog = new OpenFolderDialog { Title = Msg.T("ChooseTheSignedReleaseFolder"), Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;

        var consent = ConfirmBoardCheck();
        if (consent != BoardCheckConsent.Granted) return;
        var pin = new QualificationBoardPin(QualificationBoardPin.RootPath);
        var install = runtime.CreateHelperInstall(helper);
        var board = BenchFlash.CreateBoard(new ProcessFlashHelperRunner(install));
        InstallReleaseButton.IsEnabled = false;
        ShowInstallMessage(Msg.T("Step1Of4CheckingThe"), Msg.T("TheBoardMayRestartSeveralTimes"));
        try
        {
            var prepared = await QualificationInstaller.PrepareAsync(session, dialog.FolderName, consent, board, pin,
                MachineRecoveryStorePolicy.Open, BenchFlash.HelperSha256, install.PythonSha256, ReleaseTrustAnchor.PublicKeySpki(),
                () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                () => MessageBox.Show(this, Msg.T("NoBoardAIsSetOn"),
                    Msg.T("SetBoardA"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes,
                CancellationToken.None);
            ShowInstallMessage(prepared.Heading, prepared.Detail);
            if (prepared.Workflow is not null)
            {
                UpdatePanel.Workflow = prepared.Workflow;
                UpdatePanel.Visibility = Visibility.Visible;
                SafetyFooter.Text = QualificationFooter;
            }
        }
        catch (Exception)
        {
            ShowInstallMessage(Msg.T("PreparationStopped"), Msg.F("TheBoardOrTheFlashTool", LoaderUpdateWorkflow.SupportAt));
        }
        finally
        {
            InstallReleaseButton.IsEnabled = session.Snapshot.OfflineBundleInspectionAvailable;
        }
    }

    // L9 tester flow (D-132 assigned board, standard Windows account). The scheduled worker owns the
    // board; this window shows each step's message and "what to do now" line, and offers a support
    // file whenever the attempt ends. Inspection and installation have separate confirmations.
    private async Task RunDailyQualificationAsync()
    {
        // Setup is checked before the folder dialog so an unprepared PC says so at once.
        int task = DailyLoaderClient.TaskAccess();
        if (task != 0)
        {
            ShowDailyStop(Msg.T("DailyQualificationUnavailable"),
                Msg.F("NothingWasWrittenThisPCIs", LoaderUpdateWorkflow.SupportAt, task), false);
            return;
        }
        var dialog = new OpenFolderDialog { Title = Msg.T("ChooseTheSignedReleaseFolder"), Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        var files = QualificationReleaseFiles.TryRead(dialog.FolderName);
        if (files is null)
        {
            ShowDailyStop(Msg.T("ReleaseFolderNotUsable"), Msg.T("NothingWasWrittenChooseTheAssigned"), false);
            return;
        }

        var consent = ConfirmBoardCheck();
        if (consent != BoardCheckConsent.Granted) return;
        using var lifetime = new CancellationTokenSource();
        dailyCancellation = lifetime;
        var cancellation = lifetime.Token;
        InstallReleaseButton.IsEnabled = ContinueButton.IsEnabled = BackButton.IsEnabled = false;
        SafetyFooter.Text = Msg.T("QUALIFICATIONINSTALLApprovedMeshTrailBoardsOnly");
        ShowInstallMessage(Msg.T("CheckingTheReleaseAndBoard"), Msg.T("KeepTheBoardPluggedInWhile"));
        bool confirmationSent = false;
        QualificationOperationStatus? last = null;
        try
        {
            var connection = await DailyLoaderClient.ConnectAsync(cancellation);
            await using var worker = connection.Client;
            if (worker is null)
            {
                if (connection.Reference == DailyLoaderClient.VersionMismatch)
                {
                    ShowDailyStop(Msg.T("FirmwareLoaderVersionsDoNotMatch"),
                        Msg.T("TheBoardWasNotContactedAsk"), false);
                    return;
                }
                ShowDailyStop(Msg.T("DailyQualificationUnavailable"),
                    Msg.F("NothingWasWrittenAskToCheck", LoaderUpdateWorkflow.SupportAt, connection.Reference), false);
                return;
            }
            var ready = last = await worker.CheckBoardAsync(files, consent, cancellation);
            if (!ready.CanChooseBoard || ready.BoardLabel is null)
            {
                ShowDailyStatus(ready, false);
                return;
            }
            ShowInstallMessage(ready.Heading, ready.Detail);
            if (MessageBox.Show(this,
                Msg.F("ChooseForThisAttemptMakeSure", ready.BoardLabel),
                Msg.T("ChooseTheBoard"), MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
            {
                ShowDailyCancelled();
                return;
            }

            var selected = last = await worker.SelectBoardAsync(cancellation);
            if (!selected.CanConfirm)
            {
                ShowDailyStatus(selected, false);
                return;
            }
            ShowInstallMessage(selected.Heading, selected.Detail);
            if (MessageBox.Show(this,
                selected.ReleaseSummary + Msg.T("ConfirmThisBoardAndSignedRelease"),
                Msg.T("ConfirmFirmwareUpdate"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                ShowDailyCancelled();
                return;
            }

            ShowInstallMessage(Msg.T("UpdatingTheAssignedBoard"), Msg.T("KeepTheCableConnectedWhileThe"));
            confirmationSent = true;
            var result = last = await worker.ConfirmAndRunAsync(cancellation);
            ShowDailyStatus(result, true);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or
            TimeoutException or OperationCanceledException or System.Text.Json.JsonException)
        {
            if (confirmationSent)
                ShowDailyStop(Msg.T("OutcomeUnknown"),
                    Msg.F("TheLoaderLostContactWithThe", LoaderUpdateWorkflow.SupportContact), true, last);
            else
                ShowDailyStop(Msg.T("DailyQualificationUnavailable"),
                    Msg.F("NothingWasWrittenTheLoaderLost", LoaderUpdateWorkflow.SupportAt), false, last);
        }
        finally
        {
            dailyCancellation = null;
            if (!cancellation.IsCancellationRequested)
            {
                BackButton.IsEnabled = true;
                InstallReleaseButton.IsEnabled = ContinueButton.IsEnabled = session.Snapshot.OfflineBundleInspectionAvailable;
            }
        }
    }

    private Func<DateTimeOffset, string>? dailySupport;

    // A worker status: heading, then the release line and detail, then the bold next step.
    private void ShowDailyStatus(QualificationOperationStatus status, bool confirmationSent)
    {
        ShowInstallMessage(status.Heading, string.Join("\n", new[] { status.ReleaseSummary, status.Detail }
            .Where(text => !string.IsNullOrWhiteSpace(text))));
        ShowNextStep(string.IsNullOrWhiteSpace(status.NextStep)
            ? Msg.F("IfTheMessageAboveDoesNot", LoaderUpdateWorkflow.SupportContact)
            : status.NextStep);
        OfferSupportFile(string.IsNullOrEmpty(status.SupportFile)
            ? now => LoaderSupportFile.ForMessage(now, LoaderSupportFile.LoaderVersion, status.Heading, status.Detail, confirmationSent)
            : _ => status.SupportFile);
    }

    // A stop seen only by this window (setup, connection, folder). The last worker status, if any,
    // is added to the support file.
    private void ShowDailyStop(string heading, string detail, bool confirmationSent, QualificationOperationStatus? last = null)
    {
        ShowInstallMessage(heading, detail);
        ShowNextStep(string.Empty);
        string Own(DateTimeOffset now) => LoaderSupportFile.ForMessage(now, LoaderSupportFile.LoaderVersion, heading, detail, confirmationSent);
        OfferSupportFile(last is { SupportFile.Length: > 0 }
            ? now => Own(now) + Environment.NewLine + Msg.T("LastWorkerReport") + Environment.NewLine + last.SupportFile
            : Own);
    }

    private void ShowDailyCancelled()
    {
        ShowInstallMessage(Msg.T("CancelledNothingWasWritten"), Msg.F("TheCheckRequestedARestartOf", LoaderUpdateWorkflow.SupportAt));
        ShowNextStep(Msg.T("ToTryAgainChooseInstallSigned"));
        dailySupport = null;
        DailySupportButton.Visibility = Visibility.Collapsed;
    }

    private void ShowNextStep(string text)
    {
        InstallNextStep.Text = text;
        InstallNextStep.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OfferSupportFile(Func<DateTimeOffset, string> text)
    {
        dailySupport = text;
        DailySupportButton.Visibility = Visibility.Visible;
    }

    private void DailySupportButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (dailySupport is { } text) LoaderUpdatePanel.SaveSupportText(this, text);
    }

    private void ShowInstallMessage(string heading, string detail)
    {
        InspectionHeading.Text = heading;
        InspectionSummary.Text = detail;
        InspectionResultPanel.Visibility = Visibility.Visible;
    }
}

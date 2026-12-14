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
            Title = "Choose a firmware candidate to inspect",
            Filter = "Firmware candidate archives (*.zip)|*.zip|All files (*.*)|*.*",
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
        InspectionProduct.Text = $"Product: {outcome.ProductKey}";
        InspectionTarget.Text = $"Target: {outcome.TargetKey}";
        InspectionGeneration.Text = $"Release generation: {outcome.ReleaseGeneration}";
        InspectionImageBytes.Text = $"Image bytes: {outcome.ImageBytes}";
        InspectionStructure.Text = $"Structure: {outcome.StructureStatus}";
        InspectionDigest.Text = outcome.Published
            ? $"Image SHA-256: {outcome.ImageDigestStatus} — {outcome.ImageSha256}"
            : $"Image SHA-256: {outcome.ImageDigestStatus}";
        InspectionSignature.Text = $"Signature: {outcome.SignatureStatus}";
        InspectionTrust.Text = $"Signer trust: {outcome.SignerTrustStatus}";
        InspectionAdmission.Text = $"Installation admission: {outcome.AdmissionStatus}";
        InspectionResultPanel.Visibility = Visibility.Visible;
        InspectionHeading.Focus();
    }

    private const string PreviewFooter = "Checking the board restarts it. Installing firmware requires a separate confirmation.";
    private const string QualificationFooter = "QUALIFICATION INSTALL — board A only. Confirm the board and release before starting the write.";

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
            ? "Connect only your assigned MeshTrail board, then choose Install signed qualification release. The Loader asks before restarting the board to check it and again before installing firmware."
            : snapshot.Status;
        ContinueButton.IsEnabled = snapshot.OfflineBundleInspectionAvailable;
        InstallReleaseButton.IsEnabled = snapshot.OfflineBundleInspectionAvailable;
    }

    private BoardCheckConsent ConfirmBoardCheck()
    {
        const string message = "Connect only your assigned MeshTrail board. Checking it interrupts the running firmware. " +
            "The Loader will reset the board into download mode and run a temporary program in RAM to read its identity and checksums. " +
            "It will request a normal restart after each check.\n\n" +
            "This does not install firmware. You will be asked separately before a write.\n\nRestart and check the board now?";
        if (MessageBox.Show(this, message, "Restart and check the board", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            return BoardCheckConsent.Granted;

        ShowInstallMessage("Board check cancelled", "The Loader did not contact the board.");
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
            ShowInstallMessage("Flash tool unavailable", "The Firmware Loader package is incomplete or damaged. Ask for a verified copy of the package.");
            return;
        }
        try { _ = MachineRecoveryStorePolicy.Open(); }
        catch (Exception)
        {
            ShowInstallMessage("Recovery storage unavailable", "Run the Firmware Loader setup. If you already did, ask an administrator to check the recovery storage.");
            return;
        }
        var dialog = new OpenFolderDialog { Title = "Choose the signed release folder", Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;

        var consent = ConfirmBoardCheck();
        if (consent != BoardCheckConsent.Granted) return;
        var pin = new QualificationBoardPin(QualificationBoardPin.RootPath);
        var install = runtime.CreateHelperInstall(helper);
        var board = BenchFlash.CreateBoard(new ProcessFlashHelperRunner(install));
        InstallReleaseButton.IsEnabled = false;
        ShowInstallMessage("Step 1 of 4: checking the release and the board", "The board may restart several times during the check. This takes about a minute. Keep the board plugged in.");
        try
        {
            var prepared = await QualificationInstaller.PrepareAsync(session, dialog.FolderName, consent, board, pin,
                MachineRecoveryStorePolicy.Open, BenchFlash.HelperSha256, install.PythonSha256, ReleaseTrustAnchor.PublicKeySpki(),
                () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                () => MessageBox.Show(this, "No board A is set on this PC yet. Set the connected board as board A? Only board A can install the qualification release, and this cannot be changed from the Loader later.",
                    "Set board A", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes,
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
            ShowInstallMessage("Preparation stopped", "The board or the flash tool did not respond as expected during preparation. No update was started. Contact " + LoaderUpdateWorkflow.SupportAt + " with this message and the time it happened.");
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
            ShowDailyStop("Daily qualification unavailable",
                $"Nothing was written. This PC is not set up for your Windows account. Ask {LoaderUpdateWorkflow.SupportAt} to check the setup and the Windows account assigned to this PC. Reference: T-{task:X8}.", false);
            return;
        }
        var dialog = new OpenFolderDialog { Title = "Choose the signed release folder", Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        var files = QualificationReleaseFiles.TryRead(dialog.FolderName);
        if (files is null)
        {
            ShowDailyStop("Release folder not usable", "Nothing was written. Choose the assigned signed release folder (firmware\\install, or firmware\\restore when told to restore) and keep its four files together: release.json, release.sig, raw.bin and padded.bin.", false);
            return;
        }

        var consent = ConfirmBoardCheck();
        if (consent != BoardCheckConsent.Granted) return;
        using var lifetime = new CancellationTokenSource();
        dailyCancellation = lifetime;
        var cancellation = lifetime.Token;
        InstallReleaseButton.IsEnabled = ContinueButton.IsEnabled = BackButton.IsEnabled = false;
        SafetyFooter.Text = "QUALIFICATION INSTALL — approved MeshTrail boards only. A write requires your confirmation.";
        ShowInstallMessage("Checking the release and board", "Keep the board plugged in while it restarts during the check. The first check after the PC starts can take a few minutes.");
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
                    ShowDailyStop("Firmware Loader versions do not match",
                        "The board was not contacted. Ask your administrator to install the Loader and its background worker " +
                        "together from the same approved package, then reopen the installed Loader.", false);
                    return;
                }
                ShowDailyStop("Daily qualification unavailable",
                    $"Nothing was written. Ask {LoaderUpdateWorkflow.SupportAt} to check the setup and the Windows account assigned to this PC. Reference: {connection.Reference}.", false);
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
                $"Choose {ready.BoardLabel} for this attempt. Make sure only the assigned board is connected.",
                "Choose the board", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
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
                selected.ReleaseSummary + "\n\nConfirm this board and signed release for one attempt.",
                "Confirm firmware update", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                ShowDailyCancelled();
                return;
            }

            ShowInstallMessage("Updating the assigned board", "Keep the cable connected while the Loader writes, verifies the firmware and checks startup.");
            confirmationSent = true;
            var result = last = await worker.ConfirmAndRunAsync(cancellation);
            ShowDailyStatus(result, true);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or
            TimeoutException or OperationCanceledException or System.Text.Json.JsonException)
        {
            if (confirmationSent)
                ShowDailyStop("Outcome unknown",
                    "The Loader lost contact with the update after you confirmed it, so the firmware now on the board is unconfirmed. " +
                    "Do not unplug, retry, reset or restore the board. Save a support file. " + LoaderUpdateWorkflow.SupportContact, true, last);
            else
                ShowDailyStop("Daily qualification unavailable",
                    "Nothing was written. The Loader lost contact with its setup during the check. Choose the signed release again. If it happens again, ask " +
                    LoaderUpdateWorkflow.SupportAt + " to check the MeshTrail setup on this PC.", false, last);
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
            ? "If the message above does not say how to fix this, save a support file. " + LoaderUpdateWorkflow.SupportContact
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
            ? now => Own(now) + Environment.NewLine + "Last worker report:" + Environment.NewLine + last.SupportFile
            : Own);
    }

    private void ShowDailyCancelled()
    {
        ShowInstallMessage("Cancelled — nothing was written", "The check requested a restart of the existing firmware. You stopped before installation. If the board has not restarted normally, contact " + LoaderUpdateWorkflow.SupportAt + ".");
        ShowNextStep("To try again, choose Install signed qualification release.");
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

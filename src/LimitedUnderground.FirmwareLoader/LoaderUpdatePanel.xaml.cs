using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LimitedUnderground.FirmwareLoader;

public partial class LoaderUpdatePanel : UserControl
{
    private readonly DispatcherTimer timer;
    public LoaderUpdatePanel()
    {
        InitializeComponent();
        Workflow = new LoaderUpdateWorkflow();
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background,
            (_, _) => Workflow.Poll(), Dispatcher);
        timer.Stop();
        Loaded += (_, _) => timer.Start();
        Unloaded += (_, _) => { timer.Stop(); Workflow.Invalidate(); };
    }
    internal LoaderUpdateWorkflow Workflow { get => (LoaderUpdateWorkflow)DataContext; set => DataContext = value; }
    internal void Invalidate() => Workflow.Invalidate();
    internal Task LastOperation { get; private set; } = Task.CompletedTask;
    private async void Start_Click(object sender, RoutedEventArgs e) { LastOperation = Workflow.StartAsync(); await LastOperation; }
    private void Cancel_Click(object sender, RoutedEventArgs e) => Workflow.Cancel();
    private void Recovery_Click(object sender, RoutedEventArgs e) => Workflow.ReviewRecovery();

    internal static string LoaderVersion => LoaderSupportFile.LoaderVersion;

    // The user chooses where the file goes; its contents are fixed fields (LoaderUpdateWorkflow.SupportReport).
    private void Support_Click(object sender, RoutedEventArgs e)
    {
        if (!Workflow.CanSaveSupportFile) return;
        SaveSupportText(Window.GetWindow(this), now => Workflow.SupportReport(now, LoaderVersion));
    }

    // I-400: the save dialog opens in the user's Documents folder (Desktop if Windows has none), never
    // in the last folder chosen elsewhere in the Loader, so support files stay out of the signed
    // release folder. Its own ClientGuid keeps its remembered folder apart from the release dialog.
    internal static readonly Guid SupportFileDialogId = new("3b1f6f0e-7a51-4c55-9d8e-4c0b2f1e9a40");
    internal static string SupportFileFolder()
    {
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return documents.Length > 0 ? documents : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    }
    internal static SaveFileDialog SupportFileDialog(DateTimeOffset now) => new()
    {
        Title = "Save a support file",
        FileName = $"loader-support-{now.UtcDateTime:yyyyMMdd-HHmmss}.txt",
        Filter = "Text files (*.txt)|*.txt",
        AddExtension = true,
        OverwritePrompt = true,
        InitialDirectory = SupportFileFolder(),
        ClientGuid = SupportFileDialogId,
    };

    // Shared by the board A panel and the assigned-board (tester) flow in MainWindow.
    internal static void SaveSupportText(Window? owner, Func<DateTimeOffset, string> text)
    {
        var now = DateTimeOffset.UtcNow;
        var dialog = SupportFileDialog(now);
        if (dialog.ShowDialog(owner) != true) return;
        try { File.WriteAllText(dialog.FileName, text(now)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(owner!, "The support file could not be saved there. Choose another folder.",
                "Support file not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}

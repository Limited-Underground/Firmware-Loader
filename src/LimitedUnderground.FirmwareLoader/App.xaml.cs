using System.Windows;

namespace LimitedUnderground.FirmwareLoader;

internal enum LoaderStartMode { Window, MachineSetup, DailyWorker, ResolveRecoveryRecord }

internal static class LoaderCommandLine
{
    // Exact routing: only these argument shapes leave the window path.
    internal static LoaderStartMode ModeFor(string[] args) => args switch
    {
        [LoaderMachineSetup.Argument] => LoaderStartMode.MachineSetup,
        [DailyLoaderWorker.Argument] => LoaderStartMode.DailyWorker,
        [RecoveryRecordResolver.Argument, ..] => LoaderStartMode.ResolveRecoveryRecord,
        _ => LoaderStartMode.Window,
    };
}

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        switch (LoaderCommandLine.ModeFor(e.Args))
        {
            case LoaderStartMode.MachineSetup:
                Shutdown((int)LoaderMachineSetup.Install());
                return;
            case LoaderStartMode.DailyWorker:
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Shutdown(await DailyLoaderWorker.RunAsync());
                return;
            case LoaderStartMode.ResolveRecoveryRecord:
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Shutdown(await RecoveryRecordResolver.RunAsync(e.Args)); // RunAsync never throws; 22 on any failure
                return;
        }

        MainWindow = new MainWindow();
        MainWindow.Show();
    }
}

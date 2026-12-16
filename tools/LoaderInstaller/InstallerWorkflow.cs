namespace LimitedUnderground.FirmwareLoader.Setup;

internal sealed record InstallerOptions(string? PackageRoot, string? ManifestSha256, string? AssignmentFile,
    bool ReplaceAssignment = false, bool Uninstall = false,
    string? PreviousPackage = null, string? PreviousManifestSha256 = null)
{
    internal static InstallerOptions? Parse(string[] args)
    {
        if (args is ["--uninstall"]) return new(null, null, null, Uninstall: true);
        string? package = null, manifest = null, assignment = null, previous = null, previousDigest = null;
        bool replace = false;
        for (int i = 0; i < args.Length; i++)
        {
            string option = args[i];
            if (option == "--replace-assignment" && !replace)
            {
                replace = true;
                continue;
            }
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                return null;
            switch (option)
            {
                case "--package" when package is null: package = args[++i]; break;
                case "--manifest-sha256" when manifest is null: manifest = args[++i]; break;
                case "--previous-package" when previous is null: previous = args[++i]; break;
                case "--previous-manifest-sha256" when previousDigest is null: previousDigest = args[++i]; break;
                case "--assignment-file" when assignment is null: assignment = args[++i]; break;
                default: return null;
            }
        }
        return package is null || manifest is null || assignment is null || (previous is null) != (previousDigest is null)
            ? null : new(package, manifest, assignment, replace, PreviousPackage: previous, PreviousManifestSha256: previousDigest);
    }
}

internal sealed record InstallResult(int ExitCode, string Message);
internal sealed class InstallerRefusalException(string message) : Exception(message);

internal interface IInstallerHost
{
    bool IsAdministrator { get; }
    string SetupLockName { get; }
    void EnsureInstalled(VerifiedPayload payload, VerifiedPayload? previous);
    string Provision(string? assignmentFile, bool replaceAssignment, bool uninstall);
}

internal static class InstallerWorkflow
{
    internal const string Usage = "Use --package <directory> --manifest-sha256 <approved SHA-256> --assignment-file <approved JSON> [--replace-assignment] [--previous-package <directory> --previous-manifest-sha256 <approved prior SHA-256>], or --uninstall.";

    internal static InstallResult Run(InstallerOptions options, IInstallerHost host)
    {
        if (!host.IsAdministrator)
            return new(3, "Run Firmware Loader setup as a Windows administrator.");
        bool upgrade = options.PreviousPackage is not null || options.PreviousManifestSha256 is not null;
        if (upgrade && (options.Uninstall || string.IsNullOrWhiteSpace(options.PreviousPackage) ||
            !VerifiedPayload.IsDigest(options.PreviousManifestSha256))) return new(2, Usage);
        if (options.Uninstall && (options.PackageRoot is not null || options.ManifestSha256 is not null ||
            options.AssignmentFile is not null || options.ReplaceAssignment))
            return new(2, Usage);

        if (!options.Uninstall)
        {
            if (string.IsNullOrWhiteSpace(options.AssignmentFile))
                return new(2, "Supply the administrator-owned approved board assignment JSON file.");
            if (string.IsNullOrWhiteSpace(options.PackageRoot) || !VerifiedPayload.IsDigest(options.ManifestSha256))
                return new(2, "Supply the package directory and the approved uppercase manifest SHA-256.");
        }

        try
        {
            // The script serializes each separate provisioning call. Keep a single
            // cross-session guard across task removal, publication and provisioning.
            // Only the creator proceeds. A concurrent setup never waits or takes over.
            using var setup = new Mutex(false, host.SetupLockName, out bool created);
            if (!created) return new(1, "Another Firmware Loader setup is in progress.");
            if (!options.Uninstall)
            {
                using var payload = VerifiedPayload.Open(options.PackageRoot!, options.ManifestSha256!);
                using var previous = upgrade ? VerifiedPayload.Open(options.PreviousPackage!, options.PreviousManifestSha256!) : null;
                host.EnsureInstalled(payload, previous);
            }
            return new(0, host.Provision(options.AssignmentFile, options.ReplaceAssignment, options.Uninstall));
        }
        catch (InstallerRefusalException ex) { return new(1, ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or WaitHandleCannotBeOpenedException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            if (upgrade)
                return new(1, "The Loader upgrade stopped. Close the Loader, keep both packages and the assignment, and repeat the same approved setup command.");
            return new(1, "Firmware Loader setup could not verify or prepare its files. Ask the installation administrator to check the package and setup.");
        }
    }
}

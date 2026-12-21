using System.Globalization;
using System.Resources;

namespace LimitedUnderground.FirmwareLoader;

// I-122: the window's fixed text lives in UiText.resx, so it can be translated later (D-096)
// without touching the XAML. XAML reads it with {x:Static local:UiText.Key}. Written by hand
// (not generated) because WPF's first markup pass cannot see generated resource classes.
// A test checks that this list and UiText.resx name the same keys.
public static class UiText
{
    private static readonly ResourceManager Resources = new("LimitedUnderground.FirmwareLoader.UiText", typeof(UiText).Assembly);
    internal static string Get(string key) =>
        Resources.GetString(key, CultureInfo.CurrentUICulture) ?? throw new InvalidOperationException("missing window text: " + key);

    public static string WindowTitle => Get(nameof(WindowTitle));
    public static string BrandLine => Get(nameof(BrandLine));
    public static string AppTitle => Get(nameof(AppTitle));
    public static string SystemQuestion => Get(nameof(SystemQuestion));
    public static string SystemIntro => Get(nameof(SystemIntro));
    public static string TrailInspectionAvailable => Get(nameof(TrailInspectionAvailable));
    public static string DisplayChoiceName => Get(nameof(DisplayChoiceName));
    public static string DisplayName => Get(nameof(DisplayName));
    public static string DisplayDescription => Get(nameof(DisplayDescription));
    public static string DisplayNotAvailable => Get(nameof(DisplayNotAvailable));
    public static string ChooseBundle => Get(nameof(ChooseBundle));
    public static string ChooseBundleHelp => Get(nameof(ChooseBundleHelp));
    public static string InstallRelease => Get(nameof(InstallRelease));
    public static string InstallReleaseHelp => Get(nameof(InstallReleaseHelp));
    public static string SaveSupportFile => Get(nameof(SaveSupportFile));
    public static string SaveSupportFileHelp => Get(nameof(SaveSupportFileHelp));
    public static string BackToSystemChoice => Get(nameof(BackToSystemChoice));
    public static string SafetyFooter => Get(nameof(SafetyFooter));
    public static string InstallFirmware => Get(nameof(InstallFirmware));
    public static string ChooseBoard => Get(nameof(ChooseBoard));
    public static string InstallSteps => Get(nameof(InstallSteps));
    public static string StepsProgress => Get(nameof(StepsProgress));
    public static string CancelAttempt => Get(nameof(CancelAttempt));
    public static string ReviewRecovery => Get(nameof(ReviewRecovery));
    public static string Details => Get(nameof(Details));
}
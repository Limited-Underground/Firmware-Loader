using System.Globalization;
using System.Resources;

namespace LimitedUnderground.FirmwareLoader;

// I-122 step 2: the status, step and refusal messages the Loader builds in code live in
// Messages.resx, so they can be translated later (D-096). Msg.T reads a message; Msg.F fills
// its {0}, {1} ... places (the e-mail address, a board name, a release generation).
// A test checks that every key used in the code exists in Messages.resx and is used, and that
// the window code holds no user-facing literal text.
internal static class Msg
{
    private static readonly ResourceManager Resources = new("LimitedUnderground.FirmwareLoader.Messages", typeof(Msg).Assembly);

    internal static string T(string key) =>
        Resources.GetString(key, CultureInfo.CurrentUICulture) ?? throw new InvalidOperationException("missing message: " + key);

    internal static string F(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(key), args);
}

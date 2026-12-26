using System;

/// <summary>
/// Single entry point for command-line switches.
///
/// Every subsystem used to call Environment.GetCommandLineArgs() itself (and several did it
/// in Update), which both scattered the accepted flag names and allocated a fresh string
/// array on each call. Args are read once here; the helpers cover the three shapes the pet
/// actually uses: bare flags (-hdr), key/value pairs (--savefile path) and prefixed values
/// (-fps=144).
/// </summary>
public static class PetLaunchArgs
{
    private static readonly string[] Args = Environment.GetCommandLineArgs();

    /// <summary>
    /// Sign-in auto-start runs hidden in the tray (nothing on screen until the user asks for the
    /// pet from the tray icon). Manual launches keep the normal visible startup.
    /// </summary>
    public static bool SilentStart
    {
        get { return Has("-silent") || Has("-tray") || Has("-minimized"); }
    }

    public static bool Has(string flag)
    {
        for (int i = 0; i < Args.Length; i++)
            if (string.Equals(Args[i], flag, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Value following a separate switch, e.g. --savefile my.json.</summary>
    public static string Value(string flag)
    {
        for (int i = 0; i < Args.Length - 1; i++)
            if (string.Equals(Args[i], flag, StringComparison.OrdinalIgnoreCase))
                return Args[i + 1].Trim('"');
        return null;
    }

    /// <summary>Value attached with '=', e.g. -fps=144.</summary>
    public static bool TryPrefixedValue(string prefix, out int value)
    {
        value = 0;
        for (int i = 0; i < Args.Length; i++)
        {
            if (Args[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(Args[i].Substring(prefix.Length), out value))
                return true;
        }
        return false;
    }

    /// <summary>Instance index used by the dance headless test, default 0.</summary>
    public static int InstanceIndex
    {
        get
        {
            int index;
            return int.TryParse(Value("--instance"), out index) && index > 0 ? index : 0;
        }
    }
}

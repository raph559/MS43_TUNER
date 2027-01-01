using System;

namespace MS43Logger.AvaloniaApp;

/// <summary>What differs between Windows and Linux in what the desktop app says and shows.</summary>
public static class HostSystem
{
    /// <summary>
    /// The system draws the window's title bar and buttons. On Linux an app cannot take their place on every desktop, so the
    /// header leaves out its own window buttons there.
    /// </summary>
    public static bool DrawsWindowFrame { get; } = OperatingSystem.IsLinux();

    /// <summary>What a serial port is called: "COM port" on Windows.</summary>
    public static string SerialPortName { get; } = OperatingSystem.IsWindows() ? "COM port" : "serial port";

    /// <summary>The theme choice that tracks the system's light or dark setting.</summary>
    public static string FollowTheme { get; } = OperatingSystem.IsWindows() ? "Follow Windows" : "Follow system";

    /// <summary>
    /// A folder as the system gives it, or its usual place in the home folder: Linux gives none for a folder that does not
    /// exist yet (a new account's Documents), and a path without one would land where the app was started.
    /// </summary>
    internal static string FolderOr(string given, string home, string usual) => given.Length > 0 ? given : System.IO.Path.Combine(home, usual);

    /// <summary>The account's <paramref name="folder"/>, never empty.</summary>
    public static string Folder(Environment.SpecialFolder folder, string usual) =>
        FolderOr(Environment.GetFolderPath(folder), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), usual);
}

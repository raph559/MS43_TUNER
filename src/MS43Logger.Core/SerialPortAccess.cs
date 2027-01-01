namespace MS43Logger.Core;

/// <summary>
/// Why a serial port could not be opened on Linux. .NET throws there, whatever the reason, the exception Windows gives for a
/// port another program holds, with the real reason inside.
/// </summary>
public static class SerialPortAccess
{
    private const int NoSuchFile = 2, PermissionDenied = 13;            // ENOENT, EACCES

    /// <summary>The port belongs to a group this account is not in.</summary>
    public static bool IsNotAllowed(Exception error) => ReasonOf(error) == PermissionDenied;

    /// <summary>There is no such port: the cable was unplugged, or the name is wrong.</summary>
    public static bool IsMissing(Exception error) => ReasonOf(error) == NoSuchFile;

    /// <summary>The way out of <see cref="IsNotAllowed"/>, without a final period.</summary>
    public static string NotAllowedText(string port) =>
        $"Linux does not let this account use {port}. Add it to the dialout group (uucp on Arch), then sign in again";

    private static int ReasonOf(Exception error) => error is UnauthorizedAccessException { InnerException: IOException reason } ? reason.HResult : 0;
}

using GamingCafe.ClientAgent.LockScreen;

namespace GamingCafe.ClientAgent.Security;

/// <summary>
/// Read-only answer to "may the installer stop this PC's service right now?". An upgrade stops the Agent and the Lock Screen;
/// doing that in the middle of a paid session would cut the customer off. Install-ClientSuite.ps1 runs the new Agent with
/// <c>--check-session-guard</c> before it changes or stops anything.
///
/// The Agent keeps an encrypted record of its last session state (<see cref="SessionOrderingStore"/>). It is an
/// anti-staleness hint, not an entitlement, which is exactly right here: it can only make the installer wait, never unlock
/// anything. An IDLE record is clear. A missing or unreadable record is unknown, because it does not prove that a paid
/// session has ended. An administrator can explicitly authorize an interruption when repair is necessary.
/// </summary>
internal static class InstallSessionGuard
{
    public const int Clear = 0;
    public const int SessionInProgress = 3;
    public const int Unknown = 4;

    public static int CheckForInstaller() => Check(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe"), Console.Out);

    internal static int Check(string directory, TextWriter output)
    {
        try
        {
            var snapshot = new SessionOrderingStore(directory).PeekForInstaller();
            if (snapshot is null)
            {
                output.WriteLine("UNKNOWN");
                return Unknown;
            }
            if (snapshot.State == "IDLE")
            {
                output.WriteLine("CLEAR");
                return Clear;
            }

            output.WriteLine("SESSION_IN_PROGRESS " + snapshot.State);
            return SessionInProgress;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            output.WriteLine("UNKNOWN");
            return Unknown;
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace GamingCafe.ClientAgent.LockScreen;

public interface IInteractiveSessionLauncher
{
    bool EnsureCompanionRunning();
    bool IsCompanionRunningInSession(uint sessionId);
    bool StopUnresponsiveCompanion(int processId);
}

/// <summary>
/// Launches GamingCafe.LockScreen.exe from Session 0 Windows Service into the active
/// interactive user's Windows session using supported WTS/CreateProcessAsUser APIs.
/// </summary>
public class InteractiveSessionLauncher : IInteractiveSessionLauncher
{
    private readonly ILogger<InteractiveSessionLauncher> _logger;
    private readonly string? _explicitExecutablePath;

    public const string CompanionProcessName = "GamingCafe.LockScreen";

    public InteractiveSessionLauncher(ILogger<InteractiveSessionLauncher> logger, string? explicitExecutablePath = null)
    {
        _logger = logger;
        _explicitExecutablePath = explicitExecutablePath;
    }

    public bool IsCompanionRunningInSession(uint sessionId)
    {
        if (sessionId == 0 || sessionId == 0xFFFFFFFF)
            return false;

        try
        {
            var procs = Process.GetProcessesByName(CompanionProcessName);
            foreach (var p in procs)
            {
                try
                {
                    if (!p.HasExited && (uint)p.SessionId == sessionId)
                        return true;
                }
                catch { }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch { }

        return false;
    }

    public bool EnsureCompanionRunning()
    {
        uint activeSessionId = WTSGetActiveConsoleSessionId();
        // Never launch UI in Session 0 or when no physical console session is attached
        if (activeSessionId == 0 || activeSessionId == 0xFFFFFFFF)
        {
            return false;
        }

        if (IsCompanionRunningInSession(activeSessionId))
        {
            return true;
        }

        string? exePath = ResolveCompanionExecutablePath();
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
        {
            _logger.LogDebug("LockScreen companion executable not found; skipping interactive launch.");
            return false;
        }

        return LaunchInSession(activeSessionId, exePath);
    }

    public bool StopUnresponsiveCompanion(int processId)
    {
        var session = WTSGetActiveConsoleSessionId();
        if (session is 0 or uint.MaxValue || processId <= 0) return false;
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "GamingCafe", "LockScreen", "GamingCafe.LockScreen.exe");
        try
        {
            using var process = Process.GetProcessById(processId);
            if (process.HasExited || (uint)process.SessionId != session ||
                !string.Equals(process.MainModule?.FileName, installed, StringComparison.OrdinalIgnoreCase)) return false;
            process.Kill();
            return process.WaitForExit(5000);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            _logger.LogWarning("Unable to stop unresponsive LockScreen process: {ErrorType}", ex.GetType().Name);
            return false;
        }
    }

    public string? ResolveCompanionExecutablePath()
    {
        if (!string.IsNullOrWhiteSpace(_explicitExecutablePath) && File.Exists(_explicitExecutablePath))
            return _explicitExecutablePath;

        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GamingCafe", "LockScreen", "GamingCafe.LockScreen.exe"),
            Path.Combine(AppContext.BaseDirectory, "GamingCafe.LockScreen.exe"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "LockScreen", "GamingCafe.LockScreen.exe"))
        ];

        return candidates.FirstOrDefault(File.Exists);
    }

    private bool LaunchInSession(uint sessionId, string exePath)
    {
        IntPtr userToken = IntPtr.Zero;
        IntPtr duplicatedToken = IntPtr.Zero;
        IntPtr envBlock = IntPtr.Zero;

        try
        {
            if (!WTSQueryUserToken(sessionId, out userToken))
            {
                int err = Marshal.GetLastWin32Error();
                _logger.LogDebug("WTSQueryUserToken failed for session {SessionId} (Win32={Err}). User may not be logged in yet.", sessionId, err);
                return false;
            }

            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>() };
            if (!DuplicateTokenEx(userToken, MAXIMUM_ALLOWED, ref sa, SECURITY_IMPERSONATION_LEVEL.SecurityIdentification, TOKEN_TYPE.TokenPrimary, out duplicatedToken))
            {
                _logger.LogWarning("DuplicateTokenEx failed (Win32={Err}).", Marshal.GetLastWin32Error());
                return false;
            }

            if (!CreateEnvironmentBlock(out envBlock, duplicatedToken, false))
            {
                _logger.LogWarning("CreateEnvironmentBlock failed (Win32={Err}).", Marshal.GetLastWin32Error());
                return false;
            }

            var si = new STARTUPINFO
            {
                cb = Marshal.SizeOf<STARTUPINFO>(),
                lpDesktop = "winsta0\\default"
            };

            string? workingDir = Path.GetDirectoryName(exePath);
            bool created = CreateProcessAsUser(
                duplicatedToken,
                exePath,
                $"\"{exePath}\"",
                ref sa,
                ref sa,
                false,
                CREATE_UNICODE_ENVIRONMENT | NORMAL_PRIORITY_CLASS,
                envBlock,
                workingDir,
                ref si,
                out var pi);

            if (!created)
            {
                _logger.LogWarning("CreateProcessAsUser failed for {Exe} in session {SessionId} (Win32={Err}).", exePath, sessionId, Marshal.GetLastWin32Error());
                return false;
            }

            CloseHandle(pi.hProcess);
            CloseHandle(pi.hThread);
            _logger.LogInformation("Launched GamingCafe.LockScreen.exe in interactive Windows Session {SessionId} (PID: {Pid}).", sessionId, pi.dwProcessId);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Exception launching LockScreen companion in session {SessionId}.", sessionId);
            return false;
        }
        finally
        {
            if (envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);
            if (duplicatedToken != IntPtr.Zero) CloseHandle(duplicatedToken);
            if (userToken != IntPtr.Zero) CloseHandle(userToken);
        }
    }

    private const uint MAXIMUM_ALLOWED = 0x02000000;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint NORMAL_PRIORITY_CLASS = 0x00000020;

    private enum SECURITY_IMPERSONATION_LEVEL { SecurityAnonymous, SecurityIdentification, SecurityImpersonation, SecurityDelegation }
    private enum TOKEN_TYPE { TokenPrimary = 1, TokenImpersonation }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public bool bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr phToken);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr hExistingToken, uint dwDesiredAccess, ref SECURITY_ATTRIBUTES lpTokenAttributes, SECURITY_IMPERSONATION_LEVEL ImpersonationLevel, TOKEN_TYPE TokenType, out IntPtr phNewToken);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUser(IntPtr hToken, string lpApplicationName, string lpCommandLine, ref SECURITY_ATTRIBUTES lpProcessAttributes, ref SECURITY_ATTRIBUTES lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment, string? lpCurrentDirectory, ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}

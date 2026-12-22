using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SharpMind.Studio.Core.Work;

internal enum ProcessStopOutcome
{
    Stopped,
    AlreadyExited,
    IdentityMismatch,
    Failed,
}

internal readonly record struct ProcessStopResult(ProcessStopOutcome Outcome, string Message);

/// <summary>
/// Strong identity checks for background processes. Stop operations only ever
/// target a process whose creation timestamp (and image path when available)
/// still matches the record captured at start.
/// </summary>
internal static class ProcessIdentity
{
    private const uint ProcessTerminate = 0x0001;
    private const uint ProcessSetQuota = 0x0100;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x00100000;
    private const uint StillActive = 259;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;

        public readonly long ToTicks() => ((long)High << 32) | Low;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(
        IntPtr process,
        out FileTime creation,
        out FileTime exit,
        out FileTime kernel,
        out FileTime user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(
        IntPtr process,
        uint flags,
        StringBuilder buffer,
        ref uint size);

    public static long GetStartStamp(Process process)
    {
        if (OperatingSystem.IsWindows()
            && TryGetWindowsCreationTicks(process.Id, out long ticks))
        {
            return ticks;
        }

        try
        {
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch
        {
            return 0;
        }
    }

    public static string? GetImagePath(Process process)
    {
        try
        {
            string? path = process.MainModule?.FileName;
            return string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
        }
        catch
        {
            return null;
        }
    }

    public static bool IsAliveWithIdentity(int pid, long startStamp, string? imagePath)
    {
        if (startStamp <= 0) return false;
        if (OperatingSystem.IsWindows())
        {
            IntPtr handle = OpenProcess(
                ProcessQueryLimitedInformation | Synchronize, inheritHandle: false, pid);
            if (handle == IntPtr.Zero) return false;
            try
            {
                return VerifyHandle(handle, startStamp, imagePath);
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        try
        {
            using Process process = Process.GetProcessById(pid);
            if (process.HasExited) return false;
            long stamp = process.StartTime.ToUniversalTime().Ticks;
            if (Math.Abs(stamp - startStamp) > TimeSpan.TicksPerSecond) return false;
            if (!string.IsNullOrWhiteSpace(imagePath))
            {
                string? actual = GetImagePath(process);
                if (actual is not null && !PathEquals(actual, imagePath)) return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static ProcessStopResult StopVerified(
        int pid,
        long startStamp,
        string? imagePath,
        bool entireTree,
        int waitMilliseconds)
    {
        if (startStamp <= 0)
            return new ProcessStopResult(ProcessStopOutcome.IdentityMismatch,
                "The process has no verified identity stamp.");

        waitMilliseconds = Math.Clamp(waitMilliseconds, 0, 30_000);
        if (OperatingSystem.IsWindows())
        {
            IntPtr handle = OpenProcess(
                ProcessTerminate | ProcessQueryLimitedInformation | Synchronize,
                inheritHandle: false,
                pid);
            if (handle == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 87)
                    return new ProcessStopResult(ProcessStopOutcome.AlreadyExited,
                        "The process has already exited.");
                return new ProcessStopResult(ProcessStopOutcome.Failed,
                    $"Could not open the process: {new Win32Exception(error).Message}");
            }

            try
            {
                if (!VerifyHandle(handle, startStamp, imagePath, out ProcessStopOutcome check))
                {
                    return check switch
                    {
                        ProcessStopOutcome.AlreadyExited => new ProcessStopResult(
                            ProcessStopOutcome.AlreadyExited, "The process has already exited."),
                        _ => new ProcessStopResult(
                            ProcessStopOutcome.IdentityMismatch,
                            "The process identity no longer matches the SharpMind record; it was not stopped."),
                    };
                }

                if (!TerminateProcess(handle, 1))
                {
                    int error = Marshal.GetLastWin32Error();
                    return new ProcessStopResult(ProcessStopOutcome.Failed,
                        $"TerminateProcess failed: {new Win32Exception(error).Message}");
                }
                WaitForSingleObject(handle, (uint)waitMilliseconds);
                return new ProcessStopResult(ProcessStopOutcome.Stopped, "Process stopped.");
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        try
        {
            using Process process = Process.GetProcessById(pid);
            if (process.HasExited)
                return new ProcessStopResult(ProcessStopOutcome.AlreadyExited,
                    "The process has already exited.");

            long stamp = process.StartTime.ToUniversalTime().Ticks;
            if (Math.Abs(stamp - startStamp) > TimeSpan.TicksPerSecond)
            {
                return new ProcessStopResult(ProcessStopOutcome.IdentityMismatch,
                    "The process identity no longer matches the SharpMind record; it was not stopped.");
            }
            if (!string.IsNullOrWhiteSpace(imagePath))
            {
                string? actual = GetImagePath(process);
                if (actual is not null && !PathEquals(actual, imagePath))
                {
                    return new ProcessStopResult(ProcessStopOutcome.IdentityMismatch,
                        "The process executable no longer matches the SharpMind record; it was not stopped.");
                }
            }

            process.Kill(entireTree);
            process.WaitForExit(waitMilliseconds);
            return new ProcessStopResult(ProcessStopOutcome.Stopped, "Process stopped.");
        }
        catch (ArgumentException)
        {
            return new ProcessStopResult(ProcessStopOutcome.AlreadyExited,
                "The process has already exited.");
        }
        catch (InvalidOperationException)
        {
            return new ProcessStopResult(ProcessStopOutcome.AlreadyExited,
                "The process has already exited.");
        }
        catch (Exception ex)
        {
            return new ProcessStopResult(ProcessStopOutcome.Failed,
                $"Could not stop the process: {ex.GetBaseException().Message}");
        }
    }

    public static IntPtr TryCreateJob()
    {
        if (!OperatingSystem.IsWindows()) return IntPtr.Zero;
        return CreateJobObjectW(IntPtr.Zero, null);
    }

    public static bool TryAssignJob(IntPtr job, int pid)
    {
        if (!OperatingSystem.IsWindows() || job == IntPtr.Zero) return false;
        IntPtr process = OpenProcess(
            ProcessSetQuota | ProcessTerminate | ProcessQueryLimitedInformation,
            inheritHandle: false,
            pid);
        if (process == IntPtr.Zero) return false;
        try
        {
            return AssignProcessToJobObject(job, process);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    public static bool TryTerminateJob(IntPtr job)
    {
        if (!OperatingSystem.IsWindows() || job == IntPtr.Zero) return false;
        return TerminateJobObject(job, 1);
    }

    public static void CloseJob(IntPtr job)
    {
        if (OperatingSystem.IsWindows() && job != IntPtr.Zero)
            CloseHandle(job);
    }

    private static bool TryGetWindowsCreationTicks(int pid, out long ticks)
    {
        ticks = 0;
        if (!OperatingSystem.IsWindows()) return false;
        IntPtr handle = OpenProcess(
            ProcessQueryLimitedInformation, inheritHandle: false, pid);
        if (handle == IntPtr.Zero) return false;
        try
        {
            if (!GetProcessTimes(handle, out FileTime creation, out _, out _, out _))
                return false;
            ticks = creation.ToTicks();
            return ticks > 0;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static bool VerifyHandle(
        IntPtr handle,
        long startStamp,
        string? imagePath,
        out ProcessStopOutcome outcome)
    {
        if (!GetProcessTimes(handle, out FileTime creation, out _, out _, out _))
        {
            outcome = ProcessStopOutcome.Failed;
            return false;
        }
        if (creation.ToTicks() != startStamp)
        {
            outcome = ProcessStopOutcome.IdentityMismatch;
            return false;
        }
        if (GetExitCodeProcess(handle, out uint exitCode) && exitCode != StillActive)
        {
            outcome = ProcessStopOutcome.AlreadyExited;
            return false;
        }
        if (!string.IsNullOrWhiteSpace(imagePath))
        {
            string? actual = QueryImagePath(handle);
            if (actual is not null && !PathEquals(actual, imagePath))
            {
                outcome = ProcessStopOutcome.IdentityMismatch;
                return false;
            }
        }
        outcome = ProcessStopOutcome.Stopped;
        return true;
    }

    private static bool VerifyHandle(IntPtr handle, long startStamp, string? imagePath) =>
        VerifyHandle(handle, startStamp, imagePath, out _);

    private static string? QueryImagePath(IntPtr handle)
    {
        var buffer = new StringBuilder(1024);
        uint size = (uint)buffer.Capacity;
        if (!QueryFullProcessImageNameW(handle, 0, buffer, ref size)) return null;
        string path = buffer.ToString(0, (int)size);
        return string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
    }

    private static bool PathEquals(string left, string right) =>
        string.Equals(
            Path.GetFullPath(left),
            Path.GetFullPath(right),
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);
}

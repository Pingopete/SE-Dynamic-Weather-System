// What tools\game-test.ps1 needs and PowerShell cannot do by itself. (The script compiles this when it runs.)
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

public static class WsGameRun
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Basic
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public UIntPtr Least, Most;
        public uint Processes;
        public UIntPtr Affinity;
        public uint Priority, Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Extended
    {
        public Basic Limits;
        public ulong Reads, Writes, Others, ReadBytes, WrittenBytes, OtherBytes;
        public UIntPtr PerProcess, PerJob, PeakProcess, PeakJob;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Counts
    {
        public long User, Kernel, PeriodUser, PeriodKernel;
        public uint Faults, Total, Active, Ended;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Startup
    {
        public int Size;
        public string Reserved, Desktop, Title;
        public int X, Y, Wide, High, CharsWide, CharsHigh, Fill, Flags;
        public short Show, Reserved2;
        public IntPtr Reserved3, In, Out, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Started
    {
        public IntPtr Process, Thread;
        public int Id, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput
    {
        public uint Size, Time;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateJobObject(IntPtr security, string name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref Extended info, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool QueryInformationJobObject(IntPtr job, int kind, out Counts info, int size, IntPtr back);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateJobObject(IntPtr job, uint code);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string program, StringBuilder line, IntPtr a, IntPtr b, bool inherit, uint flags, IntPtr environment, string folder, ref Startup how, out Started made);
    [DllImport("kernel32.dll")] private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr what, uint ms);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool isIn);
    [DllImport("kernel32.dll")] private static extern uint SetErrorMode(uint mode);
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    [DllImport("kernel32.dll")] private static extern uint GetTickCount();
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);

    [DllImport("kernel32.dll")] private static extern bool GetProcessAffinityMask(IntPtr process, out UIntPtr its, out UIntPtr all);
    [DllImport("kernel32.dll")] private static extern bool SetProcessAffinityMask(IntPtr process, UIntPtr mask);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr process, out long made, out long ended, out long kernel, out long user);

    private const uint Suspended = 0x00000004, NoWindow = 0x08000000, AboveNormal = 0x00008000, KillOnClose = 0x2000;
    private static IntPtr _job, _process;

    /// <summary>
    /// Starts a program in a job of its own, and gives its process number. It is put into the job before its first instruction, so whatever it starts is in there too;
    /// and the job ends with the last hold on it, which is this script's: should the script die, the game does not stay behind.
    /// (The error mode goes over to it: no box from Windows if it falls over, which would wait on the screen to be clicked.)
    /// It gets every processor, whatever this script was given, and goes before other work that keeps the PC busy meanwhile: the owner's game has the PC to itself.
    /// </summary>
    public static int Start(string program, string arguments, string folder)
    {
        SetErrorMode(0x8003);
        _job = CreateJobObject(IntPtr.Zero, null);
        var limits = new Extended();
        limits.Limits.Flags = KillOnClose;
        if (_job == IntPtr.Zero || !SetInformationJobObject(_job, 9, ref limits, Marshal.SizeOf(typeof(Extended))))
            throw new Win32Exception();
        var how = new Startup();
        how.Size = Marshal.SizeOf(typeof(Startup));
        Started made;
        if (!CreateProcess(program, new StringBuilder("\"" + program + "\" " + arguments), IntPtr.Zero, IntPtr.Zero, false, Suspended | NoWindow | AboveNormal, IntPtr.Zero, folder, ref how, out made))
            throw new Win32Exception();
        if (!AssignProcessToJobObject(_job, made.Process))
        {
            int error = Marshal.GetLastWin32Error();
            TerminateProcess(made.Process, 1);
            throw new Win32Exception(error);
        }

        _process = made.Process;
        UIntPtr its, all;
        if (GetProcessAffinityMask(_process, out its, out all))
            SetProcessAffinityMask(_process, all);
        _idle = _whole = _its = 0;
        Busy();
        ResumeThread(made.Thread);
        CloseHandle(made.Thread);
        return made.Id;
    }

    public static bool Runs()
    {
        return _process != IntPtr.Zero && WaitForSingleObject(_process, 0) == 258;
    }

    public static string Code()
    {
        uint code;
        GetExitCodeProcess(_process, out code);
        return code == 0 ? "0" : "0x" + code.ToString("X8");
    }

    /// <summary>How many programs of the job still run.</summary>
    public static int Alive()
    {
        Counts c;
        return _job != IntPtr.Zero && QueryInformationJobObject(_job, 1, out c, Marshal.SizeOf(typeof(Counts)), IntPtr.Zero) ? (int)c.Active : 0;
    }

    /// <summary>Whether a program is one of those this script has started. (One that cannot be asked is not.)</summary>
    public static bool Ours(int id)
    {
        if (_job == IntPtr.Zero)
            return false;
        IntPtr process = OpenProcess(0x1000, false, id);
        if (process == IntPtr.Zero)
            return false;
        try
        {
            bool isIn;
            return IsProcessInJob(process, _job, out isIn) && isIn;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    /// <summary>Ends whatever of the job still runs, and nothing else.</summary>
    public static void End()
    {
        if (_job == IntPtr.Zero)
            return;
        TerminateJobObject(_job, 1);
        WaitForSingleObject(_process, 20000);
    }

    private static long _idle, _whole, _its;

    /// <summary>How busy the processor was since this was last asked, in hundredths: with everything, and with the program that was started.</summary>
    public static double[] Busy()
    {
        long idle, kernel, user, made, ended, itsKernel = 0, itsUser = 0;
        GetSystemTimes(out idle, out kernel, out user);     // (the kernel's time has the idle time in it)
        if (_process != IntPtr.Zero)
            GetProcessTimes(_process, out made, out ended, out itsKernel, out itsUser);
        long whole = kernel + user, its = itsKernel + itsUser;
        double span = Math.Max(whole - _whole, 1);
        var busy = new[] { 100.0 * (1.0 - (idle - _idle) / span), 100.0 * (its - _its) / span };
        _idle = idle;
        _whole = whole;
        _its = its;
        return busy;
    }

    /// <summary>Seconds since somebody last used the mouse or the keyboard.</summary>
    public static double Idle()
    {
        var info = new LastInput();
        info.Size = 8;
        return GetLastInputInfo(ref info) ? unchecked(GetTickCount() - info.Time) / 1000.0 : 1e9;
    }

    /// <summary>Keeps the PC and its screen from going to sleep, until it is called off or this process ends.</summary>
    public static void Awake(bool on)
    {
        SetThreadExecutionState(on ? 0x80000003 : 0x80000000);
    }

    /// <summary>Every file under a folder, with its size and the time it was last written.</summary>
    public static Dictionary<string, string> List(string folder)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var left = new Stack<DirectoryInfo>();
        left.Push(new DirectoryInfo(folder));
        while (left.Count > 0)
        {
            DirectoryInfo at = left.Pop();
            try
            {
                foreach (FileSystemInfo one in at.EnumerateFileSystemInfos())
                {
                    var file = one as FileInfo;
                    if (file != null)
                        all[file.FullName] = file.Length + " " + file.LastWriteTimeUtc.Ticks;
                    else
                        left.Push((DirectoryInfo)one);
                }
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (IOException)
            {
                // (It went while it was being read: the list after the test says so.)
            }
        }

        return all;
    }

    public static string[] Changed(Dictionary<string, string> before, Dictionary<string, string> now)
    {
        var changed = new List<string>();
        foreach (KeyValuePair<string, string> one in now)
        {
            string had;
            if (!before.TryGetValue(one.Key, out had))
                changed.Add("new: " + one.Key);
            else if (had != one.Value)
                changed.Add("written: " + one.Key);
        }

        foreach (KeyValuePair<string, string> one in before)
            if (!now.ContainsKey(one.Key))
                changed.Add("gone: " + one.Key);
        return changed.ToArray();
    }

    private static long _read;

    /// <summary>The whole lines that have been added to a text file since the last time, while another program writes it.</summary>
    public static string More(string file)
    {
        if (!File.Exists(file))
            return "";
        using (var from = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (from.Length <= _read)
                return "";
            from.Position = _read;
            var bytes = new byte[from.Length - _read];
            int n = from.Read(bytes, 0, bytes.Length), end = n > 0 ? Array.LastIndexOf(bytes, (byte)'\n', n - 1) + 1 : 0;
            _read += end;
            return Encoding.UTF8.GetString(bytes, 0, end);
        }
    }

    /// <summary>Whether a program file has a text in it, in the form programs keep their texts. (For the switches the test leans on.)</summary>
    public static bool Holds(string file, string text)
    {
        byte[] all = File.ReadAllBytes(file), want = Encoding.Unicode.GetBytes(text);
        for (int at = Array.IndexOf(all, want[0]); at >= 0 && at + want.Length <= all.Length; at = Array.IndexOf(all, want[0], at + 1))
        {
            int n = 1;
            while (n < want.Length && all[at + n] == want[n])
                n++;
            if (n == want.Length)
                return true;
        }

        return false;
    }
}

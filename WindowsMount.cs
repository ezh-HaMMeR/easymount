using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

internal static class WindowsMount
{
    private const string WinFspUrl =
        "https://github.com/winfsp/winfsp/releases/download/v2.2/winfsp-2.2.26323.msi";
    private const string WinFspSha256 =
        "36CE01F9EEDBBE6842B7FB4BEDC79D7D4F71983E8ACEB6877B46A07B331C7E19";
    private const uint CreateNewProcessGroup = 0x200;
    private const uint CreateUnicodeEnvironment = 0x400;
    private const uint CreateNewConsole = 0x10;
    private const uint StartfUseShowWindow = 1;
    private const uint CtrlBreakEvent = 1;

    internal static bool EnsureWinFsp(string home, Func<string, bool> confirm, DriveReport report)
    {
        if (WinFspIsInstalled()) return true;
        if (!confirm("Для монтирования нужен WinFsp. Скачать подписанный драйвер и установить через UAC?"))
            return false;

        string msi = Path.Combine(home, "winfsp-" + Guid.NewGuid().ToString("N") + ".msi");
        try
        {
            report("Загрузка WinFsp с GitHub…");
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            using (var downloader = new WebClient())
                downloader.DownloadFile(WinFspUrl, msi);
            using (var package = new FileStream(msi, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                using (var sha256 = SHA256.Create())
                {
                    string hash = BitConverter.ToString(sha256.ComputeHash(package)).Replace("-", "");
                    if (hash != WinFspSha256)
                        throw new InvalidDataException("Контрольная сумма MSI WinFsp не совпала. Установка отменена.");
                }
                ProcessStartInfo start = WinFspInstaller(msi);
                report("Подтвердите установку WinFsp в диалоге Windows.");
                using (Process installer = Process.Start(start))
                {
                    installer.WaitForExit();
                    if (installer.ExitCode == 3010 || installer.ExitCode == 1641)
                    {
                        report("Для подключения дисков после установки WinFsp перезагрузите Windows.", isError: true);
                        return false;
                    }
                    if (installer.ExitCode != 0)
                    {
                        string details = new Win32Exception(installer.ExitCode).Message;
                        throw new InvalidOperationException(
                            string.Format("Установка WinFsp завершилась с кодом {0}. {1}", installer.ExitCode, details));
                    }
                }
            }
            if (!WinFspIsInstalled())
                throw new InvalidOperationException("Windows Installer завершился, но файлы WinFsp не найдены.");
            return true;
        }
        finally { File.Delete(msi); }
    }

    private static ProcessStartInfo WinFspInstaller(string msi)
    {
        // Windows Installer expects bare switches and a quoted package path.
        return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
            "/i \"" + msi + "\" /qn /norestart")
        {
            UseShellExecute = true,
            Verb = "runas"
        };
    }

    private static bool WinFspIsInstalled()
    {
        // cgofuse reads this 32-bit registry view even from an x64 rclone process.
        using (RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
        using (RegistryKey key = machine.OpenSubKey(@"SOFTWARE\WinFsp"))
        {
            string directory = key == null ? null : key.GetValue("InstallDir") as string;
            return !string.IsNullOrEmpty(directory)
                && File.Exists(Path.Combine(directory, "bin", "winfsp-x64.dll"))
                && File.Exists(Path.Combine(directory, "bin", "winfsp-x64.sys"));
        }
    }

    internal static string Obscure(string rclone, string password)
    {
        var start = new ProcessStartInfo(rclone, "obscure -")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        using (Process child = Process.Start(start))
        {
            child.StandardInput.WriteLine(password);
            child.StandardInput.Close();
            string result = child.StandardOutput.ReadToEnd().Trim();
            child.WaitForExit();
            if (child.ExitCode != 0 || result.Length == 0)
                throw new InvalidOperationException("rclone не смог обработать пароль.");
            return result;
        }
    }

    internal static void EnsureMountConsole()
    {
        if (GetConsoleProcessList(new uint[1], 1) != 0) return;

        // The windowed app needs a shared console for targeted CTRL+BREAK on unmount.
        // Start a hidden console host so Explorer never shows a console alongside the window.
        string host = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "EasyMount.MountHost.exe");
        var startup = new StartupInfo
        {
            Size = Marshal.SizeOf(typeof(StartupInfo)),
            Flags = StartfUseShowWindow,
            ShowWindow = 0
        };
        var commandLine = new StringBuilder(CommandLine(new[] { host }));
        ProcessInfo result;
        if (!CreateProcessW(host, commandLine, IntPtr.Zero, IntPtr.Zero, false,
            CreateNewConsole, IntPtr.Zero, Path.GetDirectoryName(host), ref startup, out result))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось запустить скрытую консоль монтирования.");
        try
        {
            int error = 0;
            var timer = Stopwatch.StartNew();
            do
            {
                if (AttachConsole((uint)result.ProcessId))
                {
                    Console.InputEncoding = new UTF8Encoding(false);
                    return;
                }
                error = Marshal.GetLastWin32Error();
                Thread.Sleep(25);
            } while (timer.ElapsedMilliseconds < 3000);
            throw new Win32Exception(error, "Не удалось подключиться к скрытой консоли монтирования.");
        }
        finally
        {
            CloseHandle(result.Thread);
            CloseHandle(result.Process);
        }
    }

    internal static Process Start(string rclone, Profile profile, string password, string cache, string log)
    {
        var environment = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            string name = (string)entry.Key;
            if (!name.StartsWith("RCLONE_", StringComparison.OrdinalIgnoreCase))
                environment[name] = (string)entry.Value;
        }
        environment["RCLONE_CONFIG_DAV_TYPE"] = "webdav";
        environment["RCLONE_CONFIG_DAV_VENDOR"] = "other";
        environment["RCLONE_CONFIG_DAV_URL"] = profile.Address;
        environment["RCLONE_CONFIG_DAV_USER"] = profile.User;
        environment["RCLONE_CONFIG_DAV_PASS"] = password;

        var commandLine = new StringBuilder(CommandLine(new[]
        {
            rclone, "mount", "dav:", profile.Drive, "--config", "NUL",
            "--cache-dir", cache, "--vfs-cache-mode", "writes", "--vfs-write-back", "0s",
            "--volname", profile.Name, "--vfs-links", "--log-level", "INFO", "--log-file", log
        }));
        // A separate group lets the menu send CTRL+BREAK to a single rclone mount.
        string block = string.Join("\0", environment.Select(entry => entry.Key + "=" + entry.Value)) + "\0\0";
        IntPtr pointer = Marshal.StringToHGlobalUni(block);
        var startup = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)) };
        ProcessInfo result;
        try
        {
            if (!CreateProcessW(rclone, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                CreateNewProcessGroup | CreateUnicodeEnvironment, pointer,
                Path.GetDirectoryName(rclone), ref startup, out result))
                throw new Win32Exception();
        }
        finally { Marshal.FreeHGlobal(pointer); }
        try
        {
            Process child = Process.GetProcessById(result.ProcessId);
            try
            {
                GC.KeepAlive(child.Handle);
                return child;
            }
            catch
            {
                child.Dispose();
                throw;
            }
        }
        finally
        {
            CloseHandle(result.Thread);
            CloseHandle(result.Process);
        }
    }

    private static string CommandLine(IEnumerable<string> arguments)
    {
        // Escape backslashes before quotes and at the end of each quoted argument.
        return string.Join(" ", arguments.Select(argument =>
            "\"" + Regex.Replace(argument, "(\\\\*)(\"|$)", match =>
                match.Groups[1].Value + match.Groups[1].Value
                + (match.Groups[2].Length == 0 ? "" : "\\\"")) + "\""));
    }

    internal static bool IsDrivePresent(string drive)
    {
        if (string.IsNullOrEmpty(drive) || drive.Length != 2 || drive[0] < 'A' || drive[0] > 'Z')
            throw new InvalidDataException("Недопустимая буква диска в профиле.");
        uint drives = GetLogicalDrives();
        if (drives == 0) throw new Win32Exception();
        return (drives & (1u << (drive[0] - 'A'))) != 0;
    }

    internal static void RequestStop(Process child)
    {
        if (GenerateConsoleCtrlEvent(CtrlBreakEvent, (uint)child.Id)) return;
        int error = Marshal.GetLastWin32Error();
        if (!child.HasExited) throw new Win32Exception(error);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        internal int Size;
        internal IntPtr Reserved, Desktop, Title;
        internal uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        internal ushort ShowWindow, ReservedSize;
        internal IntPtr ReservedPointer, StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        internal IntPtr Process, Thread;
        internal int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateProcessW(string application, StringBuilder commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint creationFlags,
        IntPtr environment, string currentDirectory, ref StartupInfo startup, out ProcessInfo result);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetLogicalDrives();

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList([Out] uint[] processList, uint count);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GenerateConsoleCtrlEvent(uint controlEvent, uint groupId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}

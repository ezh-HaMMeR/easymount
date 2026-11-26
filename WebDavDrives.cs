using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal sealed class Profile
{
    public string Id { get; set; }
    public string Name { get; set; }
    public string Address { get; set; }
    public string User { get; set; }
    public string Password { get; set; }
    public string Drive { get; set; }
}

internal enum MountState { Disconnected, Connecting, Connected, Disconnecting }

internal delegate void DriveReport(string message, bool isError = false);

internal sealed class DriveSessionAlreadyRunningException : InvalidOperationException
{
    internal DriveSessionAlreadyRunningException(IOException error)
        : base("EasyMount уже запущен. Откройте окно через значок в трее или завершите другой экземпляр.", error)
    {
    }
}

internal sealed class DriveSession : IDisposable
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private readonly string home;
    private readonly string profileFile;
    private readonly string rclone;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer();
    private readonly Dictionary<string, Process> mounts = new Dictionary<string, Process>();
    private readonly HashSet<string> stopping = new HashSet<string>();
    private List<Profile> profiles;
    private readonly FileStream sessionLock;

    internal IList<Profile> Profiles { get { return profiles.AsReadOnly(); } }
    internal string DataDirectory { get { return home; } }
    internal bool HasMounts { get { return mounts.Count != 0; } }
    internal bool IsActive(Profile profile) { return mounts.ContainsKey(profile.Id); }


    internal DriveSession()
    {
        home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WebDavDrives");
        profileFile = Path.Combine(home, "profiles.json");
        rclone = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "rclone.exe");
        Directory.CreateDirectory(home);
        try
        {
            sessionLock = new FileStream(Path.Combine(home, "session.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error)
        {
            if ((error.HResult & 0xFFFF) == 32)
                throw new DriveSessionAlreadyRunningException(error);
            throw;
        }
        try
        {
            profiles = File.Exists(profileFile)
                ? json.Deserialize<List<Profile>>(File.ReadAllText(profileFile, Utf8))
                : new List<Profile>();
            if (profiles == null || profiles.Any(p => p == null || !IsProfileId(p.Id))
                || profiles.Select(p => p.Id).Distinct().Count() != profiles.Count)
                throw new InvalidDataException("Повреждён файл профилей " + profileFile);
        }
        catch
        {
            sessionLock.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        sessionLock.Dispose();
    }

    internal MountState GetState(Profile profile)
    {
        if (stopping.Contains(profile.Id)) return MountState.Disconnecting;
        if (!IsActive(profile)) return MountState.Disconnected;
        return WindowsMount.IsDrivePresent(profile.Drive) ? MountState.Connected : MountState.Connecting;
    }

    internal static string StateText(MountState state)
    {
        switch (state)
        {
            case MountState.Connecting: return "Подключается";
            case MountState.Connected: return "Подключено";
            case MountState.Disconnecting: return "Отключается";
            default: return "Отключено";
        }
    }

    private static bool IsProfileId(string value)
    {
        Guid id;
        return Guid.TryParseExact(value, "N", out id);
    }

    internal static string ReadPassword(Profile profile)
    {
        if (string.IsNullOrEmpty(profile.Password)) return "";
        byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(profile.Password),
            null, DataProtectionScope.CurrentUser);
        try { return Utf8.GetString(plain); }
        finally { Array.Clear(plain, 0, plain.Length); }
    }

    internal Profile SaveProfile(Profile previous, string name, string address, string drive,
        string user, string password, Func<string, bool> confirm, bool reuseSavedPassword = false)
    {
        if (previous != null && IsActive(previous))
            throw new InvalidOperationException("Сначала отключите диск.");
        name = name.Trim();
        address = address.Trim();
        user = user.Trim();
        if (name.Length == 0 || name.Length > 32 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Введите название диска длиной до 32 символов без символов, запрещённых в именах файлов Windows.");
        Uri uri;
        if (!Uri.TryCreate(address, UriKind.Absolute, out uri) || uri.Host.Length == 0
            || (uri.Scheme != "https" && uri.Scheme != "http")
            || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Query.Length != 0)
            throw new ArgumentException("Введите URL http:// или https:// с адресом сервера и путём.");
        drive = drive.Trim().ToUpperInvariant();
        if (drive.Length == 1) drive += ":";
        if (drive.Length != 2 || drive[0] < 'A' || drive[0] > 'Z' || drive[1] != ':')
            throw new ArgumentException("Введите букву диска от A до Z.");
        bool sameAccount = previous != null && previous.Address == uri.AbsoluteUri && previous.User == user;
        if (reuseSavedPassword && !sameAccount && user.Length != 0
            && !confirm("URL или пользователь изменились. Использовать сохранённый пароль для новых реквизитов?"))
            return null;
        if (uri.Scheme == "http" && user.Length != 0
            && !confirm("HTTP передаёт учётные данные без шифрования. Сохранить подключение?"))
            return null;

        string secret = "";
        if (user.Length != 0 && password.Length != 0)
        {
            if (reuseSavedPassword)
                secret = previous.Password;
            else
            {
                if (password.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                    throw new ArgumentException("Пароль должен содержать одну строку.");
                byte[] plain = Utf8.GetBytes(password);
                try { secret = Convert.ToBase64String(ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser)); }
                finally { Array.Clear(plain, 0, plain.Length); }
            }
        }

        var profile = new Profile
        {
            Id = sameAccount ? previous.Id : Guid.NewGuid().ToString("N"),
            Name = name,
            Address = uri.AbsoluteUri,
            User = user,
            Password = secret,
            Drive = drive
        };
        var updated = new List<Profile>(profiles);
        if (previous == null) updated.Add(profile);
        else updated[updated.IndexOf(previous)] = profile;
        Save(updated);
        return profile;
    }

    internal void DeleteProfile(Profile profile)
    {
        if (IsActive(profile))
            throw new InvalidOperationException("Сначала отключите диск.");
        var updated = new List<Profile>(profiles);
        updated.Remove(profile);
        Save(updated);
    }

    private void Save(List<Profile> updated)
    {
        string temporary = profileFile + ".tmp";
        try
        {
            File.WriteAllText(temporary, json.Serialize(updated), Utf8);
            if (File.Exists(profileFile)) File.Replace(temporary, profileFile, null);
            else File.Move(temporary, profileFile);
            profiles = updated;
        }
        finally { File.Delete(temporary); }
    }

    internal string LogPath(Profile profile)
    {
        return Path.Combine(home, "logs", profile.Id + ".log");
    }

    internal void Mount(Profile profile, Func<string, bool> confirmInstall, DriveReport report)
    {
        if (mounts.ContainsKey(profile.Id))
            throw new InvalidOperationException("Подключение уже запущено.");
        if (profiles.Any(p => p.Drive == profile.Drive && mounts.ContainsKey(p.Id))
            || WindowsMount.IsDrivePresent(profile.Drive))
            throw new InvalidOperationException("Буква " + profile.Drive + " уже занята.");
        if (!File.Exists(rclone))
            throw new FileNotFoundException("Рядом с EasyMount.exe должен быть файл rclone.exe.");
        if (!WindowsMount.EnsureWinFsp(home, confirmInstall, report)) return;
        WindowsMount.EnsureMountConsole();

        Directory.CreateDirectory(Path.Combine(home, "logs"));
        string plainPassword = ReadPassword(profile);
        string password = plainPassword.Length == 0 ? "" : WindowsMount.Obscure(rclone, plainPassword);
        report("Подключение диска " + profile.Drive + "…");
        Process child = WindowsMount.Start(rclone, profile, password,
            Path.Combine(home, "cache", profile.Id), LogPath(profile));
        mounts.Add(profile.Id, child);
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed.TotalSeconds < 15)
        {
            if (child.HasExited)
            {
                ReapExitedMounts(report);
                return;
            }
            if (WindowsMount.IsDrivePresent(profile.Drive))
            {
                report("Диск " + profile.Drive + " подключён.");
                return;
            }
            Thread.Sleep(125);
        }
        report("rclone ещё запускается. Проверьте состояние подключения позже.");
        report("Журнал: " + LogPath(profile));
    }

    internal void ReapExitedMounts(DriveReport report)
    {
        foreach (Profile profile in profiles)
        {
            Process child;
            if (mounts.TryGetValue(profile.Id, out child) && child.HasExited)
            {
                if (!stopping.Contains(profile.Id))
                    report(string.Format("rclone для диска {0} завершился (код {1}). Журнал: {2}",
                        profile.Drive, child.ExitCode, LogPath(profile)), isError: true);
                mounts.Remove(profile.Id);
                stopping.Remove(profile.Id);
                child.Dispose();
            }
        }
    }

    internal bool Stop(Profile profile, DriveReport report)
    {
        Process child;
        if (!mounts.TryGetValue(profile.Id, out child))
        {
            report("Диск " + profile.Drive + " отключён.");
            return true;
        }
        try
        {
            if (!child.HasExited && !stopping.Contains(profile.Id))
            {
                WindowsMount.RequestStop(child);
                stopping.Add(profile.Id);
            }
            if (!child.WaitForExit(8000))
            {
                report("Диск " + profile.Drive + " пока не удалось отключить. Проверьте его состояние позже.", isError: true);
                return false;
            }
            mounts.Remove(profile.Id);
            stopping.Remove(profile.Id);
            child.Dispose();
            report("Диск " + profile.Drive + " отключён.");
            return true;
        }
        catch (Win32Exception error)
        {
            report("Не удалось отключить диск " + profile.Drive + ". " + error.Message, isError: true);
            return false;
        }
    }

    internal bool StopAll(DriveReport report)
    {
        bool stopped = true;
        foreach (Profile profile in profiles.Where(p => mounts.ContainsKey(p.Id)).ToList())
            stopped = Stop(profile, report) && stopped;
        return stopped;
    }
}

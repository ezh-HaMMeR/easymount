using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class StartupPreferences
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "EasyMount";
    internal const string MinimizeArgument = "-minimize";
    private readonly string startHiddenFile;

    internal StartupPreferences(string directory)
    {
        startHiddenFile = Path.Combine(directory, "start-hidden");
    }

    internal bool StartHidden
    {
        get { return File.Exists(startHiddenFile); }
        set
        {
            bool previous = StartHidden;
            if (value == previous) return;
            WriteStartHidden(value);
            try { SynchronizeStartupCommand(); }
            catch
            {
                WriteStartHidden(previous);
                throw;
            }
        }
    }

    private void WriteStartHidden(bool value)
    {
        if (value) File.WriteAllBytes(startHiddenFile, new byte[0]);
        else File.Delete(startHiddenFile);
    }

    internal bool RunAtSignIn
    {
        get
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && key.GetValue(RunValue) != null;
        }
        set
        {
            if (value)
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
                    key.SetValue(RunValue, StartupCommand(), RegistryValueKind.String);
            }
            else
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (key != null) key.DeleteValue(RunValue, false);
                }
            }
        }
    }

    internal void SynchronizeStartupCommand()
    {
        string previous;
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
            previous = key == null ? null : key.GetValue(RunValue) as string;
        if (string.IsNullOrEmpty(previous) || previous[0] != '"') return;

        int closingQuote = previous.IndexOf('"', 1);
        if (closingQuote < 0 ||
            !previous.Substring(1, closingQuote - 1).EndsWith(@"\EasyMount.exe", StringComparison.OrdinalIgnoreCase))
            return;
        string arguments = previous.Substring(closingQuote + 1).Trim();
        if (arguments.Length > 0 && !arguments.Equals(MinimizeArgument, StringComparison.OrdinalIgnoreCase))
            return;

        string expected = StartupCommand();
        if (string.Equals(previous, expected, StringComparison.OrdinalIgnoreCase)) return;
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey, true))
        {
            if (key != null && string.Equals(key.GetValue(RunValue) as string, previous, StringComparison.Ordinal))
                key.SetValue(RunValue, expected, RegistryValueKind.String);
        }
    }

    private string StartupCommand()
    {
        string command = "\"" + Application.ExecutablePath + "\"";
        if (StartHidden) command += " " + MinimizeArgument;
        if (command.Length > 260)
            throw new InvalidOperationException("Путь к EasyMount.exe слишком длинный для автозапуска Windows.");
        return command;
    }
}

internal sealed class SettingsWindow : Form
{
    internal SettingsWindow(StartupPreferences preferences, Icon icon)
    {
        Text = "Настройки";
        Icon = icon;
        Font = new Font("Segoe UI", 9);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(385, 135);
        BackColor = Color.FromArgb(244, 247, 251);

        var options = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill,
            Padding = new Padding(16, 11, 16, 10)
        };
        var startup = new CheckBox { Text = "Запускать вместе с Windows", AutoSize = true };
        var hidden = new CheckBox
        {
            Text = "Запускать в свёрнутом виде", AutoSize = true, Checked = preferences.StartHidden
        };
        try { startup.Checked = preferences.RunAtSignIn; }
        catch (UnauthorizedAccessException) { DisableStartupOption(startup); }
        catch (System.Security.SecurityException) { DisableStartupOption(startup); }
        startup.Click += (sender, args) => Apply(startup, value => preferences.RunAtSignIn = value);
        hidden.Click += (sender, args) => Apply(hidden, value => preferences.StartHidden = value);

        var done = new Button
        {
            Text = "Готово", Size = new Size(90, 30), DialogResult = DialogResult.OK,
            Margin = new Padding(3, 10, 3, 3)
        };
        options.Controls.AddRange(new Control[] { startup, hidden, done });
        Controls.Add(options);
        AcceptButton = CancelButton = done;
    }

    private static void DisableStartupOption(CheckBox startup)
    {
        startup.Text += " (недоступно)";
        startup.Enabled = false;
    }

    private void Apply(CheckBox option, Action<bool> save)
    {
        try { save(option.Checked); }
        catch (Exception error)
        {
            option.Checked = !option.Checked;
            MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

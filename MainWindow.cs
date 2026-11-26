using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class MainWindow : Form
{
    private readonly DriveSession session;
    private readonly StartupPreferences preferences;
    private readonly string layoutPath;
    private readonly Icon brand;
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
    private readonly ToolTip tooltips = new ToolTip();
    private readonly Image githubIcon = LoadImage("GitHub.png");
    private readonly Image telegramIcon = LoadImage("Telegram.png");
    private readonly DataGridView grid = new DataGridView();
    private readonly Button add = new Button { Text = "Добавить" };
    private readonly Button edit = new Button { Text = "Изменить" };
    private readonly Button delete = new Button { Text = "Удалить" };
    private readonly Button open = new Button { Text = "Открыть диск" };
    private readonly Button connect = new Button { Text = "Подключить" };
    private readonly Label status = new Label
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
        ForeColor = Color.FromArgb(153, 44, 44)
    };
    private readonly Timer timer = new Timer { Interval = 750 };
    private bool busy;
    private bool readyToClose;
    private bool hideOnFirstShow;
    private bool exiting;
    private bool layoutLoaded;
    private float layoutScale = 1;

    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool minimized = args.Any(arg => arg.Equals(StartupPreferences.MinimizeArgument, StringComparison.OrdinalIgnoreCase));
        string showEventName;
        using (WindowsIdentity user = WindowsIdentity.GetCurrent())
            showEventName = @"Local\EasyMount.ShowWindow." + user.User.Value;
        try
        {
            using (var session = new DriveSession())
            using (var showRequest = new System.Threading.EventWaitHandle(false,
                System.Threading.EventResetMode.AutoReset, showEventName))
            using (var window = new MainWindow(session, minimized, showRequest))
            {
                if (!minimized) window.SynchronizeStartupCommand();
                Application.Run(window);
            }
        }
        catch (DriveSessionAlreadyRunningException error)
        {
            if (!minimized && !RequestExistingWindow(showEventName))
                MessageBox.Show(error.Message, "EasyMount", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "EasyMount", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static bool RequestExistingWindow(string eventName)
    {
        System.Threading.EventWaitHandle request;
        if (!System.Threading.EventWaitHandle.TryOpenExisting(eventName, out request)) return false;
        using (request) return request.Set();
    }

    private MainWindow(DriveSession session, bool minimized, System.Threading.EventWaitHandle showRequest)
    {
        this.session = session;
        preferences = new StartupPreferences(session.DataDirectory);
        layoutPath = Path.Combine(session.DataDirectory, "window-layout.json");
        hideOnFirstShow = minimized;
        Text = "EasyMount " + Application.ProductVersion;
        using (var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("EasyMount.ico"))
            brand = new Icon(stream, SystemInformation.SmallIconSize);
        Icon = brand;
        Font = new Font("Segoe UI", 9);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(840, 500);
        MinimumSize = new Size(640, 350);
        BackColor = Color.FromArgb(244, 247, 251);
        KeyPreview = true;

        var layout = new TableLayoutPanel
        {
            ColumnCount = 1, RowCount = 3, Dock = DockStyle.Fill, Padding = new Padding(12)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);

        var toolbar = ButtonRow(FlowDirection.LeftToRight);
        toolbar.Controls.AddRange(new Control[] { add, edit, delete });
        var top = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, AutoSize = true,
            Margin = Padding.Empty, Padding = new Padding(0, 0, 0, 7)
        };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(toolbar, 0, 0);
        var settings = new Button
        {
            Text = "\uE713", AccessibleName = "Настройки", Size = new Size(31, 31), Margin = Padding.Empty,
            Font = new Font("Segoe MDL2 Assets", 11)
        };
        tooltips.SetToolTip(settings, "Настройки");
        settings.Click += (sender, args) =>
        {
            using (var dialog = new SettingsWindow(preferences, brand))
                dialog.ShowDialog(this);
        };
        top.Controls.Add(settings, 1, 0);
        layout.Controls.Add(top, 0, 0);

        ConfigureGrid();
        layout.Controls.Add(grid, 0, 1);
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true, Padding = new Padding(0, 7, 0, 0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var links = ButtonRow(FlowDirection.LeftToRight);
        links.Controls.Add(LinkButton("Домашняя страница", githubIcon, "https://github.com/ezh-HaMMeR/easymount"));
        links.Controls.Add(LinkButton("Связь с автором", telegramIcon, "https://t.me/freaksty1e"));
        footer.Controls.Add(links, 0, 0);
        footer.Controls.Add(status, 1, 0);
        var actions = ButtonRow(FlowDirection.RightToLeft);
        actions.Controls.AddRange(new Control[] { connect, open });
        footer.Controls.Add(actions, 2, 0);
        layout.Controls.Add(footer, 0, 2);

        foreach (Button button in new[] { add, edit, delete, open, connect })
        {
            button.AutoSize = true;
            button.MinimumSize = new Size(84, 31);
            button.Margin = new Padding(0, 0, 7, 0);
        }
        connect.MinimumSize = new Size(112, 31);
        connect.Margin = new Padding(7, 0, 0, 0);
        connect.FlatStyle = FlatStyle.Flat;
        connect.FlatAppearance.BorderSize = 0;
        connect.BackColor = Color.FromArgb(29, 91, 166);
        connect.ForeColor = Color.White;
        status.Margin = new Padding(8, 0, 6, 0);

        add.Click += (sender, args) => EditProfile(null);
        edit.Click += (sender, args) => EditProfile(Selected);
        delete.Click += (sender, args) => DeleteProfile();
        connect.Click += async (sender, args) => await ToggleConnection();
        open.Click += (sender, args) => OpenDrive();
        grid.SelectionChanged += (sender, args) => UpdateActions();
        grid.CellDoubleClick += async (sender, args) =>
        {
            if (args.RowIndex < 0 || busy || Selected == null) return;
            if (open.Enabled) OpenDrive();
            else if (!session.IsActive(Selected)) await ToggleConnection();
        };
        KeyDown += HandleShortcut;
        FormClosing += HandleClosing;
        trayMenu.Items.Add("Открыть EasyMount", null, (sender, args) => RestoreWindow());
        trayMenu.Items.Add(new ToolStripSeparator());
        ToolStripItem exit = trayMenu.Items.Add("Выход");
        exit.Click += async (sender, args) => await ExitFromTray();
        trayMenu.Opening += (sender, args) => exit.Enabled = !busy && !exiting;
        tray = new NotifyIcon { Text = "EasyMount", Icon = brand, ContextMenuStrip = trayMenu, Visible = true };
        tray.MouseDoubleClick += (sender, args) =>
        {
            if (args.Button == MouseButtons.Left) RestoreWindow();
        };
        timer.Tick += (sender, args) =>
        {
            if (showRequest.WaitOne(0)) RestoreWindow();
            if (!busy) UpdateStates();
        };
        timer.Start();
        ReloadRows(null);
    }

    private void SynchronizeStartupCommand()
    {
        try { preferences.SynchronizeStartupCommand(); }
        catch (UnauthorizedAccessException error) { ReportStartupError(error); }
        catch (System.Security.SecurityException error) { ReportStartupError(error); }
        catch (IOException error) { ReportStartupError(error); }
        catch (InvalidOperationException error) { ReportStartupError(error); }
    }

    private void ReportStartupError(Exception error)
    {
        Report("Не удалось обновить команду автозапуска. " + error.Message, isError: true);
    }

    private Profile Selected
    {
        get { return grid.SelectedRows.Count == 0 ? null : (Profile)grid.SelectedRows[0].Tag; }
    }

    private static FlowLayoutPanel ButtonRow(FlowDirection direction)
    {
        return new FlowLayoutPanel
        {
            FlowDirection = direction, WrapContents = false, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = Padding.Empty
        };
    }

    private static Image LoadImage(string resource)
    {
        using (var stream = typeof(MainWindow).Assembly.GetManifestResourceStream(resource))
        using (var source = Image.FromStream(stream))
        {
            var scaled = new Bitmap(18, 18, PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(scaled))
            using (var attributes = new ImageAttributes())
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                graphics.DrawImage(source, new Rectangle(0, 0, scaled.Width, scaled.Height),
                    0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
            }
            return scaled;
        }
    }

    private Button LinkButton(string title, Image icon, string url)
    {
        var button = new Button
        {
            AccessibleName = title, Image = icon, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            Size = new Size(29, 31), Margin = new Padding(0, 0, 3, 0)
        };
        button.FlatAppearance.BorderSize = 0;
        tooltips.SetToolTip(button, title);
        button.Click += (sender, args) => OpenPath(url);
        return button;
    }

    private void ConfigureGrid()
    {
        grid.Name = "Connections";
        grid.AccessibleName = "Подключения WebDAV";
        grid.Dock = DockStyle.Fill;
        grid.Margin = Padding.Empty;
        grid.BackgroundColor = SystemColors.Window;
        grid.ReadOnly = true;
        grid.RowHeadersVisible = false;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = Color.FromArgb(220, 228, 239);
        grid.DefaultCellStyle.Padding = new Padding(4, 3, 4, 3);
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(217, 232, 249);
        grid.DefaultCellStyle.SelectionForeColor = SystemColors.ControlText;
        AddColumn("Название", 22, 90);
        AddColumn("URL WebDAV", 35, 136);
        AddColumn("Пользователь", 19, 105);
        AddColumn("Диск", 8, 52);
        AddColumn("Состояние", 20, 118);
        grid.Paint += (sender, args) =>
        {
            if (grid.Rows.Count != 0) return;
            var space = grid.ClientRectangle;
            space.Y += grid.ColumnHeadersHeight;
            space.Height -= grid.ColumnHeadersHeight;
            TextRenderer.DrawText(args.Graphics, "Добавьте первое подключение WebDAV.", grid.Font, space,
                SystemColors.GrayText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        };
    }

    private void AddColumn(string label, float weight, int minimum)
    {
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = label, FillWeight = weight, MinimumWidth = minimum,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
    }

    private void ReloadRows(Profile select)
    {
        grid.Rows.Clear();
        int selectedIndex = 0;
        foreach (Profile profile in session.Profiles)
        {
            int index = grid.Rows.Add(profile.Name, profile.Address, profile.User, profile.Drive, null);
            grid.Rows[index].Tag = profile;
            grid.Rows[index].Cells[1].ToolTipText = profile.Address;
            if (profile == select) selectedIndex = index;
        }
        if (grid.Rows.Count > 0) grid.CurrentCell = grid.Rows[selectedIndex].Cells[0];
        UpdateStates();
    }

    private void UpdateStates()
    {
        session.ReapExitedMounts(Report);
        foreach (DataGridViewRow row in grid.Rows)
        {
            var state = session.GetState((Profile)row.Tag);
            var cell = row.Cells[4];
            if (cell.Tag is MountState && (MountState)cell.Tag == state) continue;
            cell.Tag = state;
            cell.Value = "●  " + DriveSession.StateText(state);
            Color color = state == MountState.Connected ? Color.FromArgb(23, 112, 72)
                : state == MountState.Disconnected ? Color.FromArgb(91, 103, 120)
                : Color.FromArgb(133, 87, 22);
            cell.Style.ForeColor = color;
            cell.Style.SelectionForeColor = color;
        }
        UpdateActions();
    }

    private void UpdateActions()
    {
        Profile selected = Selected;
        bool active = !busy && selected != null && session.IsActive(selected);
        add.Enabled = !busy;
        edit.Enabled = delete.Enabled = !busy && selected != null && !active;
        connect.Enabled = !busy && selected != null && session.GetState(selected) != MountState.Disconnecting;
        connect.Text = active ? "Отключить" : "Подключить";
        open.Enabled = active && session.GetState(selected) == MountState.Connected;
    }

    private void EditProfile(Profile profile)
    {
        using (var dialog = new ProfileWindow(session, profile) { Icon = brand })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            ReloadRows(dialog.SavedProfile);
        }
    }

    private void DeleteProfile()
    {
        Profile profile = Selected;
        if (profile == null || !Ask("Удалить подключение «" + profile.Name + "»?")) return;
        try
        {
            session.DeleteProfile(profile);
            ReloadRows(null);
        }
        catch (Exception error) { ShowError(error); }
    }

    private async Task ToggleConnection()
    {
        Profile profile = Selected;
        if (profile == null || busy) return;
        await RunOperation(report =>
        {
            if (session.IsActive(profile)) return session.Stop(profile, report);
            session.Mount(profile, message => (bool)Invoke(new Func<bool>(() => Ask(message))), report);
            return true;
        });
    }

    private async Task<bool> RunOperation(Func<DriveReport, bool> operation)
    {
        busy = true;
        UseWaitCursor = true;
        UpdateActions();
        Report("", isError: true);
        IProgress<string> errors = new Progress<string>(message => Report(message, isError: true));
        try
        {
            return await Task.Run(() => operation((message, isError) =>
            {
                if (isError) errors.Report(message);
            }));
        }
        catch (Exception error) { Report(error.Message, isError: true); return false; }
        finally
        {
            busy = false;
            UseWaitCursor = false;
            UpdateStates();
        }
    }

    protected override void SetVisibleCore(bool value)
    {
        if (value && hideOnFirstShow)
        {
            hideOnFirstShow = false;
            if (!IsHandleCreated) CreateHandle();
            value = false;
        }
        base.SetVisibleCore(value);
    }

    protected override void OnLoad(EventArgs args)
    {
        base.OnLoad(args);
        using (var graphics = CreateGraphics()) layoutScale = graphics.DpiX / 96f;
        WindowLayout saved = WindowLayout.Load(layoutPath, grid.Columns.Count);
        if (saved != null)
        {
            Rectangle workArea = Screen.FromControl(this).WorkingArea;
            Size = new Size(
                (int)Math.Min(workArea.Width, Math.Round(saved.Width * layoutScale)),
                (int)Math.Min(workArea.Height, Math.Round(saved.Height * layoutScale)));
            if (saved.ColumnWidths != null)
            {
                float total = saved.ColumnWidths.Sum();
                for (int i = 0; i < grid.Columns.Count; i++)
                    grid.Columns[i].FillWeight = 100 * saved.ColumnWidths[i] / total;
            }
            if (saved.Maximized) WindowState = FormWindowState.Maximized;
        }
        layoutLoaded = true;
    }

    private void SaveLayout()
    {
        if (!layoutLoaded) return;
        Size normalSize = WindowState == FormWindowState.Normal ? Size : RestoreBounds.Size;
        var saved = new WindowLayout
        {
            Width = (int)Math.Round(normalSize.Width / layoutScale),
            Height = (int)Math.Round(normalSize.Height / layoutScale),
            Maximized = WindowState == FormWindowState.Maximized,
            ColumnWidths = grid.Columns.Cast<DataGridViewColumn>().Select(column => column.Width).ToArray()
        };
        try { saved.Save(layoutPath); }
        catch (IOException error) { Report("Не удалось сохранить размеры окна. " + error.Message, isError: true); }
        catch (UnauthorizedAccessException error) { Report("Не удалось сохранить размеры окна. " + error.Message, isError: true); }
    }

    private void HandleClosing(object sender, FormClosingEventArgs args)
    {
        SaveLayout();
        if (readyToClose || args.CloseReason != CloseReason.UserClosing) return;
        args.Cancel = true;
        Hide();
    }

    private void RestoreWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    private async Task ExitFromTray()
    {
        if (busy || exiting) return;
        exiting = true;
        try
        {
            if (session.HasMounts)
            {
                RestoreWindow();
                if (!Ask("Отключить все WebDAV-диски и выйти из EasyMount?")) return;
                if (!await RunOperation(session.StopAll)) return;
            }
            readyToClose = true;
            Close();
        }
        finally { exiting = false; }
    }

    private void HandleShortcut(object sender, KeyEventArgs args)
    {
        if (args.Control && args.KeyCode == Keys.N && add.Enabled) add.PerformClick();
        else if (args.KeyCode == Keys.F2 && edit.Enabled) edit.PerformClick();
        else if (args.KeyCode == Keys.Delete && delete.Enabled) delete.PerformClick();
        else return;
        args.SuppressKeyPress = true;
    }

    private void OpenDrive()
    {
        if (open.Enabled && Selected != null) OpenPath(Selected.Drive + "\\");
    }

    private void OpenPath(string path)
    {
        try { using (Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })) { } }
        catch (Exception error) { ShowError(error); }
    }

    private bool Ask(string message)
    {
        return MessageBox.Show(this, message, Text, MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    private void ShowError(Exception error)
    {
        MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private void Report(string message, bool isError)
    {
        if (!isError) return;
        status.Text = message;
        status.AccessibleDescription = message;
        tooltips.SetToolTip(status, message);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tray.Dispose();
            trayMenu.Dispose();
            timer.Dispose();
            tooltips.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            brand.Dispose();
            githubIcon.Dispose();
            telegramIcon.Dispose();
        }
    }
}

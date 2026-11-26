using System;
using System.Drawing;
using System.Linq;
using System.Security.Cryptography;
using System.Windows.Forms;

internal sealed class ProfileWindow : Form
{
    private readonly TextBox name = new TextBox { MaxLength = 32 };
    private readonly TextBox address = new TextBox();
    private readonly ComboBox drive = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox user = new TextBox();
    private readonly TextBox password = new TextBox { UseSystemPasswordChar = true };

    internal Profile SavedProfile { get; private set; }

    internal ProfileWindow(DriveSession session, Profile profile)
    {
        Text = profile == null ? "Новое подключение WebDAV" : "Изменить подключение WebDAV";
        Font = new Font("Segoe UI", 9);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(494, 258);
        Padding = new Padding(14);

        var fields = new TableLayoutPanel
        {
            ColumnCount = 2, RowCount = 7, Dock = DockStyle.Fill, Margin = Padding.Empty
        };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 114));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(fields);
        AddField(fields, 0, "Название", name);
        AddField(fields, 1, "URL WebDAV", address);
        AddField(fields, 2, "Буква диска", drive);
        AddField(fields, 3, "Пользователь", user);
        AddField(fields, 4, "Пароль", password);

        string[] letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ".Select(letter => letter + ":").ToArray();
        drive.Items.AddRange(letters);
        drive.SelectedItem = profile == null ? letters.Reverse().FirstOrDefault(letter =>
            !session.Profiles.Any(existing => existing.Drive == letter) && !WindowsMount.IsDrivePresent(letter))
            : profile.Drive;
        string savedPassword = "";
        string hint = "Для анонимного доступа оставьте пользователя и пароль пустыми.";
        if (profile != null)
        {
            name.Text = profile.Name;
            address.Text = profile.Address;
            user.Text = profile.User;
            try
            {
                savedPassword = DriveSession.ReadPassword(profile);
                password.Text = savedPassword;
                if (savedPassword.Length != 0)
                    hint = "Чтобы удалить сохранённый пароль, очистите поле.";
            }
            catch (CryptographicException) { hint = "Сохранённый пароль недоступен. Введите его заново."; }
            catch (FormatException) { hint = "Сохранённый пароль недоступен. Введите его заново."; }
        }

        var help = new Label
        {
            Text = hint, AutoSize = true, ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 4, 0, 6), Dock = DockStyle.Fill
        };
        fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        fields.Controls.Add(help, 0, 5);
        fields.SetColumnSpan(help, 2);

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Dock = DockStyle.Fill,
            Margin = Padding.Empty, Padding = new Padding(0, 4, 0, 0)
        };
        var save = new Button { Text = "Сохранить", AutoSize = true };
        var cancel = new Button { Text = "Отмена", AutoSize = true, DialogResult = DialogResult.Cancel };
        buttons.Controls.AddRange(new Control[] { save, cancel });
        fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        fields.Controls.Add(buttons, 0, 6);
        fields.SetColumnSpan(buttons, 2);
        AcceptButton = save;
        CancelButton = cancel;
        ActiveControl = name;
        save.Click += (sender, args) =>
        {
            try
            {
                string enteredPassword = password.Text;
                SavedProfile = session.SaveProfile(profile, name.Text, address.Text, drive.Text, user.Text,
                    enteredPassword, message => MessageBox.Show(this, message, Text, MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes,
                    reuseSavedPassword: savedPassword.Length != 0 && enteredPassword == savedPassword);
                if (SavedProfile != null) DialogResult = DialogResult.OK;
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
    }

    private static void AddField(TableLayoutPanel fields, int row, string label, Control field)
    {
        fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        field.AccessibleName = label;
        field.Dock = DockStyle.Fill;
        field.Margin = new Padding(0, 1, 0, 7);
        fields.Controls.Add(field, 1, row);
    }
}

using System.Runtime.InteropServices;
using Vroomserv.Helper.Core;

namespace Vroomserv.Helper;

internal sealed class MainWindow : Form
{
    private readonly HelperService _service;
    private readonly NotifyIcon _tray;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 300 };

    private readonly Label _state = Label(Theme.Cream, 13, FontStyle.Bold);
    private readonly Label _message = Label(Theme.Tan);

    private readonly TableLayoutPanel _pairing;
    private readonly TextBox _server = Input();
    private readonly TextBox _code = Input();
    private readonly Button _pair = Theme.Button("Pair", primary: true);
    private readonly Label _pairError = Label(Theme.Tan);

    private readonly Label _serverValue = Label(Theme.Text);
    private readonly Label _folder = Label(Theme.Text);
    private readonly Label _cars = Label(Theme.Cream, 20, FontStyle.Bold);
    private readonly Label _tracks = Label(Theme.Cream, 20, FontStyle.Bold);
    private readonly Label _scan = Label(Theme.Muted);
    private readonly TransferList _transfers = new() { Dock = DockStyle.Top };
    private readonly Button _rescan = Theme.Button("Rescan");
    private readonly Button _disconnect = Theme.Button("Disconnect");

    private bool _quitting;
    private bool _keepingAwake;

    public MainWindow(HelperService service)
    {
        _service = service;
        SuspendLayout();

        Text = "Vroom Helper";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(500, 720);
        MinimumSize = new Size(440, 480);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Font(9.75f);
        using (var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("app.ico")!) Icon = new Icon(stream);

        _pairing = Section("Pair with the server",
            Label(Theme.Muted, text: "Get a code from the Admin page of the web app."),
            Label(Theme.Text, text: "Server address"), _server,
            Label(Theme.Text, text: "Pairing code"), _code,
            _pair, _pairError);
        _code.CharacterCasing = CharacterCasing.Upper;
        _code.MaxLength = 16;
        _pairError.Visible = false;
        _server.PlaceholderText = "localhost:8100";
        _server.Text = service.Settings.ServerUrl ?? "";
        _pair.Click += async (_, _) => await PairAsync();

        var change = Theme.Button("Change folder");
        change.Click += (_, _) => ChooseFolder();

        var counts = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2, Margin = Padding.Empty };
        counts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        counts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        counts.Controls.Add(_cars, 0, 0);
        counts.Controls.Add(_tracks, 1, 0);
        counts.Controls.Add(Label(Theme.Muted, text: "cars"), 0, 1);
        counts.Controls.Add(Label(Theme.Muted, text: "tracks"), 1, 1);

        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty };
        _rescan.Click += (_, _) => _ = _service.RescanAsync();
        _disconnect.Click += async (_, _) => await DisconnectAsync();
        buttons.Controls.AddRange([_rescan, _disconnect]);

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoScroll = true, ColumnCount = 1, Padding = new Padding(16, 12, 16, 12),
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.Controls.AddRange([
            _state, _message, _pairing,
            Section("Server", _serverValue),
            Section("Assetto Corsa folder", _folder, change),
            Section("On this PC", counts, _scan),
            Section("Transfers", _transfers),
            buttons,
        ]);

        Controls.Add(body);
        Controls.Add(new Header { Dock = DockStyle.Top });
        ResumeLayout(false);
        PerformLayout();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => ShowFromTray());
        menu.Items.Add("Rescan", null, (_, _) => _ = _service.RescanAsync());
        menu.Items.Add("Quit", null, (_, _) => { _quitting = true; Close(); });
        _tray = new NotifyIcon { Icon = Icon, Text = "Vroom Helper", ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => ShowFromTray();

        _timer.Tick += (_, _) => ShowState();
        _timer.Start();
        ShowState();
    }

    public void ShowFromTray()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.DarkTitleBar(Handle);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_quitting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            if (!_service.Settings.TrayHintShown)
            {
                _tray.ShowBalloonTip(5000, "Vroom Helper is still running",
                    "It is in the tray, next to the clock. Right-click its icon to quit.", ToolTipIcon.Info);
                _service.Settings.TrayHintShown = true;
                _service.Settings.Save();
            }
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Stop();
        KeepAwake(false);
        _tray.Visible = false;
        _tray.Dispose();
        base.OnFormClosed(e);
    }

    private void ShowState()
    {
        var state = _service.State;
        _state.Text = state switch
        {
            ConnectionState.Connected => "●  Connected",
            ConnectionState.Connecting => "●  Connecting",
            ConnectionState.Waiting => "●  Not connected, trying again",
            _ => "●  Not paired",
        };
        _state.ForeColor = state == ConnectionState.Connected ? Theme.Green
            : state == ConnectionState.NotPaired ? Theme.Muted : Theme.Tan;
        Set(_message, _service.Message);

        var paired = state != ConnectionState.NotPaired;
        _pairing.Visible = !paired;
        _serverValue.Parent!.Visible = paired;
        _disconnect.Visible = paired;

        _serverValue.Text = _service.Settings.ServerUrl ?? "";
        _folder.Text = _service.Settings.AcFolder ?? "Not found";
        _cars.Text = _service.Scan?.Cars.Count.ToString() ?? "-";
        _tracks.Text = _service.Scan?.Tracks.Count.ToString() ?? "-";
        var scanning = _service.Scanning;
        Set(_scan, scanning is null ? null
            : scanning.Total == 0 ? "Scanning" : $"Scanning: {scanning.Done} of {scanning.Total} folders");
        _rescan.Enabled = scanning is null;

        var transfers = _service.Transfers;
        _transfers.Show([.. transfers.OrderBy(t => t.Title).Select(t => (t.Title, t.Sent, t.Total))]);
        KeepAwake(transfers.Count > 0);
    }

    private async Task PairAsync()
    {
        _pair.Enabled = false;
        Set(_pairError, null);
        try
        {
            await _service.PairAsync(_server.Text, _code.Text);
            _code.Clear();
        }
        catch (PairingRejectedException e) { Set(_pairError, e.Message); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Set(_pairError, "The server cannot be reached. Check the address.");
        }
        finally
        {
            _pair.Enabled = true;
            ShowState();
        }
    }

    private async Task DisconnectAsync()
    {
        var answer = MessageBox.Show(this, "Disconnect from the server? You will need a new pairing code to connect again.",
            "Vroom Helper", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (answer != DialogResult.OK) return;
        await _service.DisconnectAsync();
        ShowState();
    }

    private void ChooseFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose the assettocorsa folder",
            UseDescriptionForTitle = true,
            SelectedPath = _service.Settings.AcFolder ?? "",
        };
        if (dialog.ShowDialog(this) == DialogResult.OK && !_service.UseAcFolder(dialog.SelectedPath))
            MessageBox.Show(this, "That folder does not hold Assetto Corsa. Choose the folder named assettocorsa.",
                "Vroom Helper", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>Stops Windows going to sleep, only while something is being sent.</summary>
    private void KeepAwake(bool on)
    {
        if (on == _keepingAwake) return;
        _keepingAwake = on;
        const uint continuous = 0x80000000, systemRequired = 0x00000001;
        _ = SetThreadExecutionState(on ? continuous | systemRequired : continuous);
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private static void Set(Label label, string? text)
    {
        label.Text = text ?? "";
        label.Visible = text is not null;
    }

    private static Label Label(Color colour, float size = 9.75f, FontStyle style = FontStyle.Regular, string text = "") => new()
    {
        Text = text, AutoSize = true, ForeColor = colour, Font = Theme.Font(size, style),
        Margin = new Padding(0, 2, 0, 2), UseMnemonic = false,
    };

    private static TextBox Input() => new()
    {
        Dock = DockStyle.Top, BackColor = Theme.Background, ForeColor = Theme.Text,
        BorderStyle = BorderStyle.FixedSingle, Font = Theme.Font(11), Margin = new Padding(0, 2, 0, 6),
    };

    /// <summary>A panel with a tan heading over its controls.</summary>
    private static TableLayoutPanel Section(string title, params Control[] controls)
    {
        var panel = new TableLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Top, ColumnCount = 1, BackColor = Theme.Panel,
            Padding = new Padding(14, 10, 14, 10), Margin = new Padding(0, 6, 0, 6),
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.Controls.Add(Label(Theme.Tan, 9, FontStyle.Bold, title));
        panel.Controls.AddRange(controls);
        return panel;
    }
}

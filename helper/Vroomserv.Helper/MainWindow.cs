using System.Diagnostics;
using System.Runtime.InteropServices;
using Vroomserv.Helper.Core;

namespace Vroomserv.Helper;

internal sealed class MainWindow : Form
{
    private readonly HelperService _service;
    private readonly LocalServer _local;
    private readonly NotifyIcon _tray;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 300 };

    private readonly Label _state = Label(Theme.Cream, 13, FontStyle.Bold);
    private readonly Label _message = Label(Theme.Tan);
    private readonly Label _sharing = Label(Theme.Muted, text: "Connecting shares every car and track mod in this game " +
        "folder with everyone on the server. Content sold with the game or its DLC cannot be downloaded.");

    private readonly TableLayoutPanel _pairing;
    private readonly TextBox _server = Input();
    private readonly TextBox _code = Input();
    private readonly Button _pair = Theme.Button("Pair", primary: true);
    private readonly Label _pairError = Label(Theme.Tan);

    private readonly TableLayoutPanel _run;
    private readonly TableLayoutPanel _account = Column();
    private readonly TextBox _name = Input();
    private readonly TextBox _password = Input();
    private readonly Button _start = Theme.Button("Start the server", primary: true);
    private readonly Label _runError = Label(Theme.Tan);

    private readonly TableLayoutPanel _here;
    private readonly Label _hereState = Label(Theme.Cream, 11, FontStyle.Bold);
    private readonly Label _hereProblem = Label(Theme.Tan);
    private readonly TableLayoutPanel _addresses = new() { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2, Margin = new Padding(0, 4, 0, 4) };
    private readonly (Label Text, Button Copy)[] _rows = new (Label, Button)[6];
    private IReadOnlyList<ServerAddress> _shown = [];
    private long _addressesRead;
    private readonly Label _noGame = Label(Theme.Tan);
    private readonly Label _firewall = Label(Theme.Muted, text: "Windows may ask to allow access. Allow it, so friends can join.");
    private readonly Button _open = Theme.Button("Open the web page", primary: true);
    private readonly Button _again = Theme.Button("Start again", primary: true);
    private readonly Button _stop = Theme.Button("Stop the server");
    private bool _pairingHere;
    private string? _pairHereError;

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

    public MainWindow(HelperService service, LocalServer server)
    {
        _service = service;
        _local = server;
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
            Label(Theme.Muted, text: "Get a code from the My Vroom Helper page of the web app."),
            Label(Theme.Text, text: "Server address"), _server,
            Label(Theme.Text, text: "Pairing code"), _code,
            _pair, _pairError);
        _code.CharacterCasing = CharacterCasing.Upper;
        _code.MaxLength = 16;
        _pairError.Visible = false;
        _server.PlaceholderText = "localhost:8100";
        _server.Text = service.Settings.ServerUrl ?? "";
        _pair.Click += async (_, _) => await PairAsync();

        _account.Controls.AddRange([
            Label(Theme.Text, text: "Username"), _name,
            Label(Theme.Text, text: "First password (8 or more characters)"), _password,
        ]);
        _name.Text = "admin";
        _name.MaxLength = 32;
        _password.UseSystemPasswordChar = true;
        _runError.Visible = false;
        _start.Click += async (_, _) => await StartServerAsync(byUser: true);
        _run = Section("Run the server on this PC",
            Label(Theme.Muted, text: "No other server is needed: this PC runs the web page and the races."),
            _account, _start, _runError);

        _addresses.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _addresses.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        // Made here, not as they are needed, so that they are scaled with the rest of the window.
        for (var i = 0; i < _rows.Length; i++)
        {
            var row = i;
            var text = Label(Theme.Text);
            text.Anchor = AnchorStyles.Left;
            var copy = Theme.Button("Copy");
            copy.MinimumSize = new Size(70, 28);
            copy.Font = Theme.Font(9, FontStyle.Bold);
            copy.Click += (_, _) => Copy(_shown[row].Address);
            _rows[i] = (text, copy);
            text.Visible = copy.Visible = false;
            _addresses.Controls.Add(text, 0, i);
            _addresses.Controls.Add(copy, 1, i);
        }
        _open.Click += (_, _) => Process.Start(new ProcessStartInfo(_local.Url) { UseShellExecute = true });
        _again.Click += async (_, _) => await StartServerAsync(byUser: true);
        _stop.Click += async (_, _) => await StopServerAsync();
        var serverButtons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty };
        serverButtons.Controls.AddRange([_open, _again, _stop]);
        _here = Section("Server on this PC", _hereState, _hereProblem, _addresses, _noGame, serverButtons, _firewall);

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
            _state, _message, _here, _sharing, _pairing, _run,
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
        menu.Items.Add("Quit", null, (_, _) => Quit());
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

    /// <summary>Starts the server again if it was running here before. Never a race.</summary>
    public void StartRememberedServer()
    {
        if (_service.Settings.RunServer && _local.HasData) _ = StartServerAsync(byUser: false);
    }

    private async Task StartServerAsync(bool byUser)
    {
        var first = !_local.HasData;
        var name = _name.Text.Trim();
        if (first && (name.Length == 0 || _password.Text.Length < 8))
        {
            Set(_runError, name.Length == 0 ? "Enter a username." : "Choose a password of 8 characters or more.");
            return;
        }
        Set(_runError, null);
        _pairHereError = null;

        var paired = _service.Settings.GetToken() is not null;
        var here = _local.IsHere(_service.Settings.ServerUrl);
        var replace = byUser && paired && !here && AcFolder.IsValid(_service.Settings.AcFolder);
        if (replace && MessageBox.Show(this,
                $"Vroom Helper is paired with another server, {_service.Settings.ServerUrl}. Use the server on this PC instead? " +
                "You will need a new pairing code to go back.",
                "Vroom Helper", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        // A new server does not know an old pairing with this PC.
        if (first && paired && here) await _service.DisconnectAsync();

        var starting = first ? _local.StartAsync(name, _password.Text) : _local.StartAsync();
        ShowState();
        await starting;
        if (_local.State == ServerState.Running)
        {
            _password.Clear();
            _service.Settings.RunServer = true;
            _service.Settings.Save();
            if (replace) await _service.DisconnectAsync();
            else if (here) await _service.ReconnectAsync();
        }
        ShowState();
        // Not on "Stop the server", where a stray key press would end a race.
        if (_local.State == ServerState.Running) ActiveControl = _open;
    }

    private async Task StopServerAsync()
    {
        if (!ConfirmStop("Stop the server on this PC? A running race stops with it.")) return;
        _service.Settings.RunServer = false;
        _service.Settings.Save();
        _stop.Enabled = false;
        await Task.Run(_local.Stop);
        _stop.Enabled = true;
        ShowState();
    }

    private async Task PairHereAsync()
    {
        _pairingHere = true;
        try { await _local.PairAsync(_service); }
        catch (Exception e) when (e is PairingRejectedException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            _pairHereError = "This PC could not be paired. Get a code from the My Vroom Helper page of the web app.";
        }
        finally { _pairingHere = false; }
    }

    /// <returns>True while running the server on this PC is offered.</returns>
    private bool ShowServer(bool paired)
    {
        var state = _local.State;
        var here = _local.IsHere(_service.Settings.ServerUrl);
        var form = state == ServerState.Stopped || (state == ServerState.Failed && !_local.HasData);
        var offered = form && (!paired || here || _service.Unreachable || state == ServerState.Failed);
        _run.Visible = offered;
        _here.Visible = !form;
        _account.Visible = !_local.HasData;
        if (form && state == ServerState.Failed) Set(_runError, _local.Problem);

        var running = state == ServerState.Running;
        _hereState.Text = running ? "●  Running" : state == ServerState.Starting ? "●  Starting" : "●  Stopped";
        _hereState.ForeColor = running ? Theme.Green : Theme.Tan;
        Set(_hereProblem, state == ServerState.Failed ? _local.Problem : _pairHereError);
        _addresses.Visible = _open.Visible = running;
        _firewall.Visible = state != ServerState.Failed;
        _again.Visible = state == ServerState.Failed;
        _stop.Visible = state != ServerState.Failed;
        var noGame = running && !paired && !AcFolder.IsValid(_service.Settings.AcFolder);
        Set(_noGame, noGame
            ? "Assetto Corsa was not found on this PC. Choose its folder below, or pair the PC that has it with a code from the My Vroom Helper page."
            : null);

        if (!running) _addressesRead = 0;
        else if (Environment.TickCount64 - _addressesRead > 5000) ShowAddresses();
        if (running && !paired && !_pairingHere) _ = PairHereAsync();
        return offered;
    }

    private void ShowAddresses()
    {
        _addressesRead = Environment.TickCount64;
        var found = _local.Addresses().Take(_rows.Length).ToList();
        if (found.SequenceEqual(_shown)) return;
        _shown = found;
        for (var i = 0; i < _rows.Length; i++)
        {
            var (text, copy) = _rows[i];
            text.Visible = copy.Visible = i < found.Count;
            if (i >= found.Count) continue;
            text.Text = $"{found[i].Address}\n{found[i].Label}";
            copy.AccessibleName = $"Copy {found[i].Address}";
        }
    }

    private static void Copy(string text)
    {
        try { Clipboard.SetText(text); }
        catch (ExternalException) { } // another program holds the clipboard; press again
    }

    private bool ConfirmStop(string question) =>
        MessageBox.Show(this, question, "Vroom Helper", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.OK;

    private void Quit()
    {
        if (_local.State is ServerState.Starting or ServerState.Running)
        {
            ShowFromTray();
            if (!ConfirmStop("Quit Vroom Helper? The server on this PC stops, and a running race stops with it.")) return;
        }
        _quitting = true;
        Close();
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
        _local.Stop();
        KeepAwake(false);
        _tray.Visible = false;
        _tray.Dispose();
        base.OnFormClosed(e);
    }

    private void ShowState()
    {
        var state = _service.State;
        // Not reaching the server here needs no sentence while it is not running: the window says so already.
        var waitingForHere = _service.Unreachable && _local.State != ServerState.Running &&
                             _local.IsHere(_service.Settings.ServerUrl);
        _state.Text = state switch
        {
            ConnectionState.Connected => "●  Connected",
            _ when waitingForHere => "●  Not connected",
            ConnectionState.Connecting => "●  Connecting",
            ConnectionState.Waiting => "●  Not connected, trying again",
            _ => "●  Not paired",
        };
        _state.ForeColor = state == ConnectionState.Connected ? Theme.Green
            : state == ConnectionState.NotPaired || waitingForHere ? Theme.Muted : Theme.Tan;
        Set(_message, waitingForHere ? null : _service.Message);

        var paired = state != ConnectionState.NotPaired;
        var offered = ShowServer(paired);
        var pairing = !paired && !_pairingHere && _local.State != ServerState.Starting;
        _pairing.Visible = pairing;
        _sharing.Visible = pairing || offered; // once, above whichever of the two is shown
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

    /// <summary>Controls one under another, to be shown or hidden together.</summary>
    private static TableLayoutPanel Column()
    {
        var panel = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 1, Margin = Padding.Empty };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return panel;
    }

    private static TextBox Input() => new()
    {
        Dock = DockStyle.Top, BackColor = Theme.Background, ForeColor = Theme.Text,
        BorderStyle = BorderStyle.FixedSingle, Font = Theme.Font(11), Margin = new Padding(0, 2, 0, 6),
    };

    /// <summary>A panel with a tan heading over its controls.</summary>
    private static TableLayoutPanel Section(string title, params Control[] controls)
    {
        var panel = Column();
        panel.BackColor = Theme.Panel;
        panel.Padding = new Padding(14, 10, 14, 10);
        panel.Margin = new Padding(0, 6, 0, 6);
        panel.Controls.Add(Label(Theme.Tan, 9, FontStyle.Bold, title));
        panel.Controls.AddRange(controls);
        return panel;
    }
}

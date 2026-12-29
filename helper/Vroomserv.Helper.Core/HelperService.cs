using System.Collections.Concurrent;
using System.Net;
using System.Runtime.Versioning;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Vroomserv.Shared;

namespace Vroomserv.Helper.Core;

public enum ConnectionState { NotPaired, Connecting, Connected, Waiting }

public sealed class Transfer(string id, string title)
{
    private long _sent;
    public string Id { get; } = id;
    public string Title { get; } = title;
    public long Total { get; internal set; }
    public long Sent => Interlocked.Read(ref _sent);
    internal void Add(long bytes) => Interlocked.Add(ref _sent, bytes);
    internal CancellationTokenSource Cancel { get; } = new();
}

/// <summary>
/// Everything the app does: scanning, the server connection and transfers.
/// The window reads the properties a few times a second.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class HelperService : IAsyncDisposable
{
    private readonly string _dataFolder;
    private readonly Log _log;
    private readonly Scanner _scanner;
    private readonly ConcurrentDictionary<string, Transfer> _transfers = new();
    private readonly SemaphoreSlim _scanLock = new(1);
    private readonly SemaphoreSlim _uploadLock = new(1);
    private readonly TaskCompletionSource _firstScan = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _closing = new();

    private CancellationTokenSource? _connection;
    private Task _connectionTask = Task.CompletedTask;
    private ServerApi? _api;
    private string? _message;
    private bool _tooOld;
    private int _ownRescans;
    private const int MostOwnRescans = 3; // in a row, so a folder that never settles cannot keep it busy
    private const string TooOldMessage = "This Vroom Helper is too old. Download the new one.";
    private const string ChooseFolderMessage = "Assetto Corsa was not found. Choose its folder.";

    public Settings Settings { get; }
    public ScanResult? Scan { get; private set; }
    public ScanProgress? Scanning { get; private set; }
    public ConnectionState State { get; private set; } = ConnectionState.NotPaired;
    /// <summary>One plain sentence about the last problem, or null. A game folder still to be chosen is always said.</summary>
    public string? Message
    {
        get => _tooOld ? TooOldMessage
            : _message ?? (AcFolder.IsValid(Settings.AcFolder) ? null : ChooseFolderMessage);
        private set => _message = value;
    }
    public IReadOnlyCollection<Transfer> Transfers => [.. _transfers.Values];
    /// <summary>Paired, but the last try did not reach the server.</summary>
    public bool Unreachable { get; private set; }
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(30);

    public HelperService(string dataFolder, string? contentManagerFolder = null)
    {
        _dataFolder = dataFolder;
        _log = new Log(dataFolder);
        _scanner = new Scanner(dataFolder, contentManagerFolder ?? OriginalContent.DefaultContentManagerFolder, _log);
        Settings = Settings.Load(dataFolder);
    }

    /// <summary>Finds the game, starts the first scan and connects if this PC is already paired.</summary>
    public void Start()
    {
        _log.Write("Vroom Helper started.");
        if (!AcFolder.IsValid(Settings.AcFolder) && AcFolder.FindThroughSteam() is { } found)
        {
            Settings.AcFolder = found;
            Settings.Save();
        }
        _ = RescanAsync();
        if (Settings.ServerUrl is { } url && Settings.GetToken() is { } token) Connect(url, token);
    }

    public bool UseAcFolder(string folder)
    {
        if (!AcFolder.IsValid(folder)) return false;
        Settings.AcFolder = folder;
        Settings.Save();
        _ = RescanAsync();
        return true;
    }

    public Task RescanAsync()
    {
        _ownRescans = 0;
        return Task.Run(ScanAndUploadAsync); // never on the window's thread
    }

    private async Task ScanAndUploadAsync()
    {
        if (!await _scanLock.WaitAsync(0)) return; // one at a time
        try
        {
            var folder = Settings.AcFolder;
            if (!AcFolder.IsValid(folder))
            {
                Message = ChooseFolderMessage;
                return;
            }
            Scanning = new ScanProgress(0, 0);
            Message = null;
            var progress = new Progress(p => Scanning = p);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Scan = await Task.Run(() => _scanner.Scan(folder!, progress, _closing.Token));
            _log.Write($"Scanned {Scan.Cars.Count} cars and {Scan.Tracks.Count} tracks in {watch.Elapsed.TotalSeconds:0.0} s, {Scan.Rescanned} folders changed.");
            _firstScan.TrySetResult();
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e)
        {
            _log.Write($"Scan failed: {e}");
            Message = "The game folder could not be read. See the log.";
        }
        finally
        {
            Scanning = null;
            _scanLock.Release();
        }
        // The folder was changed while the scan ran.
        if (Settings.AcFolder != Scan?.AcFolder && AcFolder.IsValid(Settings.AcFolder) && Scan is not null) await ScanAndUploadAsync();
        else if (State == ConnectionState.Connected) await UploadCatalogueAsync();
    }

    // Progress<T> would post to the window's thread; a direct call is enough here.
    private sealed class Progress(Action<ScanProgress> report) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value) => report(value);
    }

    public async Task PairAsync(string serverAddress, string code)
    {
        var url = ServerApi.NormalizeUrl(serverAddress)
            ?? throw new PairingRejectedException("Enter the server address, like localhost:8100.");
        using var api = new ServerApi(url);
        var token = await api.PairAsync(code.Trim().ToUpperInvariant());

        await StopConnectionAsync();
        Settings.ServerUrl = url;
        Settings.SetToken(token);
        Settings.Save();
        _log.Write($"Paired with {url}.");
        Connect(url, token);
    }

    /// <summary>Forgets the pairing. A new code is needed to connect again.</summary>
    public async Task DisconnectAsync(string? message = null)
    {
        await StopConnectionAsync();
        foreach (var transfer in _transfers.Values) transfer.Cancel.Cancel();
        Settings.SetToken(null);
        Settings.Save();
        State = ConnectionState.NotPaired;
        Unreachable = false;
        _tooOld = false;
        Message = message;
    }

    /// <summary>Tries the server now, without waiting for the next try.</summary>
    public async Task ReconnectAsync()
    {
        if (State == ConnectionState.Connected || Settings.ServerUrl is not { } url || Settings.GetToken() is not { } token) return;
        await StopConnectionAsync();
        Connect(url, token);
    }

    private void Connect(string url, string token)
    {
        _connection = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _api?.Dispose();
        _api = new ServerApi(url, token);
        State = ConnectionState.Connecting;
        Unreachable = false;
        _tooOld = false;
        Message = null;
        var cancel = _connection.Token;
        _connectionTask = Task.Run(() => RunConnectionAsync(url, token, cancel));
    }

    private async Task StopConnectionAsync()
    {
        _connection?.Cancel();
        await _connectionTask;
    }

    /// <summary>Stays connected until cancelled or refused, waiting longer after each failure.</summary>
    private async Task RunConnectionAsync(string url, string token, CancellationToken cancel)
    {
        var delay = TimeSpan.FromSeconds(1);
        while (!cancel.IsCancellationRequested)
        {
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var hub = new HubConnectionBuilder()
                .WithUrl(url + HelperProtocol.HubPath, o =>
                {
                    o.Headers[HelperProtocol.TokenHeader] = token;
                    o.Headers[HelperProtocol.VersionHeader] = ServerApi.ProtocolVersion;
                })
                .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(ServerApi.Json.Converters[0]))
                .Build();
            hub.On<ModsRequest>(HelperProtocol.SendMods, request => Begin(request.TransferId, Describe(request),
                scan => TransferFiles.ForMods(scan, request)));
            hub.On<string>(HelperProtocol.CancelTransfer, id =>
            {
                if (_transfers.TryGetValue(id, out var transfer)) transfer.Cancel.Cancel();
            });
            hub.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };

            try
            {
                State = ConnectionState.Connecting;
                await hub.StartAsync(cancel);
                State = ConnectionState.Connected;
                Unreachable = false;
                _tooOld = false;
                delay = TimeSpan.FromSeconds(1);
                _log.Write("Connected.");
                Message = null;
                _ = UploadCatalogueAsync();
                await closed.Task.WaitAsync(cancel);
                _log.Write("Connection lost.");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
            {
                _ = Task.Run(Refused, CancellationToken.None);
                return;
            }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.UpgradeRequired)
            {
                _log.Write("The server says this Vroom Helper is too old.");
                _tooOld = true;
                delay = MaxRetryDelay; // only an update or a change on the server helps
            }
            catch (Exception e)
            {
                _tooOld = false;
                _log.Write($"Could not connect: {e.Message}");
                Message = "The server cannot be reached.";
            }

            State = ConnectionState.Waiting;
            Unreachable = !_tooOld;
            try { await Task.Delay(delay, cancel); }
            catch (OperationCanceledException) { return; }
            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxRetryDelay.Ticks));
        }
    }

    private Task Refused()
    {
        _log.Write("The server refused the pairing.");
        return DisconnectAsync("The server no longer accepts this PC. Pair again with a new code.");
    }

    private async Task UploadCatalogueAsync()
    {
        var cancel = _connection?.Token ?? default;
        try
        {
            await _firstScan.Task.WaitAsync(cancel);
            await _uploadLock.WaitAsync(cancel);
            try
            {
                var scan = Scan!;
                var api = _api!;
                var result = await api.PutCatalogueAsync(scan.ToCatalogue(), cancel);
                _log.Write($"Catalogue sent, {result.MissingThumbs.Count} pictures wanted.");
                if (result.RaceServerNeeded is { } program)
                    await SendRaceServerAsync(api, scan.AcFolder, program, cancel);
                if (result.MissingFiles is { Count: > 0 } wanted)
                    await SendRaceFilesAsync(api, scan, wanted, cancel);
                else _ownRescans = 0;
                var failed = 0;
                await Parallel.ForEachAsync(result.MissingThumbs,
                    new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = cancel },
                    async (hash, ct) =>
                    {
                        if (!scan.Thumbs.TryGetValue(hash, out var source)) return;
                        byte[] image;
                        try { image = Thumbnails.Create(Path.Combine(scan.AcFolder, source.Path), source); }
                        catch (Exception e)
                        {
                            _log.Write($"No picture from {source.Path}: {e.Message}");
                            return;
                        }
                        try { await api.PutThumbAsync(source, image, ct); }
                        catch (HttpRequestException e) when (e.StatusCode is { } status && status != HttpStatusCode.Unauthorized)
                        {
                            Interlocked.Increment(ref failed); // the server refused this one, carry on
                        }
                    });
                if (failed > 0) _log.Write($"The server refused {failed} pictures.");
            }
            finally { _uploadLock.Release(); }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (PairingRejectedException) { await Refused(); }
        catch (Exception e)
        {
            _log.Write($"Could not send the catalogue: {e.Message}");
            Message = "The list of cars and tracks could not be sent. Press Rescan to try again.";
        }
    }

    /// <summary>
    /// Sends the race files the server does not have. Files changed since the scan are scanned and sent again;
    /// what fails for another reason is said.
    /// </summary>
    private async Task SendRaceFilesAsync(ServerApi api, ScanResult scan, IReadOnlyList<string> wanted, CancellationToken cancel)
    {
        var before = _message; // a problem said earlier stays
        int done = 0, failed = 0, changed = 0;
        Say();
        await Parallel.ForEachAsync(wanted,
            new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = cancel },
            async (version, ct) =>
            {
                var names = scan.Cars.Values.Where(c => c.Version == version).Select(c => c.Id)
                    .Concat(scan.Tracks.Values.Where(t => t.Version == version).Select(t => t.Id));
                var name = names.FirstOrDefault() ?? "the game";
                try
                {
                    var files = StillThere(scan, version);
                    if (files is not null)
                    {
                        using var zip = new ZipContent(files);
                        try { await api.PutRaceFilesAsync(version, zip, ct); }
                        // It may have changed while it was being sent.
                        catch (HttpRequestException) when (StillThere(scan, version) is null) { files = null; }
                    }
                    if (files is null)
                    {
                        Interlocked.Increment(ref changed);
                        _log.Write($"The race files of {name} have changed since the scan.");
                    }
                }
                catch (Exception e) when (e is not PairingRejectedException && !ct.IsCancellationRequested)
                {
                    Interlocked.Increment(ref failed);
                    _log.Write($"Could not send the race files of {name}: {e.Message}");
                }
                Interlocked.Increment(ref done);
                Say();
            });
        _log.Write($"Sent race files: {wanted.Count} wanted, {failed} failed, {changed} changed.");

        var again = changed > 0 && _ownRescans < MostOwnRescans;
        if (changed == 0) _ownRescans = 0;
        else if (again) _ownRescans++;
        else failed += changed;
        Message = failed switch
        {
            0 => before,
            1 => "1 car or track could not be sent, so events cannot use it yet. See the log.",
            _ => $"{failed} cars or tracks could not be sent, so events cannot use them yet. See the log.",
        };
        if (again) _ = Task.Run(ScanAndUploadAsync); // its upload waits for this one to end

        void Say() => Message = $"Sending race files to the server: {Volatile.Read(ref done)} of {wanted.Count}.";
    }

    /// <summary>The files of a wanted version, or null when what is on disk no longer gives that version.</summary>
    private static List<ZipSource>? StillThere(ScanResult scan, string version)
    {
        List<ZipSource>? files;
        try { files = TransferFiles.ForVersion(scan, version); }
        catch (TransferRefusedException) { return null; } // the folder is gone
        return files is not null && RaceFiles.Version(files.Select(f => new ContentFile(f.EntryName, f.FilePath, f.Size, default))) == version
            ? files
            : null;
    }

    /// <summary>Sends the server the race server program from the game folder. A problem is shown, never fatal.</summary>
    private async Task SendRaceServerAsync(ServerApi api, string acFolder, string name, CancellationToken cancel)
    {
        // Only these two files are ever read, never a path the server chose.
        if (name is not ("acServer" or "acServer.exe")) return;
        var path = Path.Combine(acFolder, "server", name);
        try
        {
            if (!File.Exists(path))
            {
                _log.Write($"No race server program at {path}.");
                Message = $"The race server program, server\\{name}, is missing from the Assetto Corsa folder.";
                return;
            }
            Message = "Sending the race server program to the server.";
            await api.PutRaceServerAsync(path, cancel);
            _log.Write("Sent the race server program.");
            Message = null;
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Conflict)
        {
            Message = null; // it got one meanwhile
        }
        catch (Exception e) when (e is not PairingRejectedException && !cancel.IsCancellationRequested)
        {
            _log.Write($"Could not send the race server program: {e.Message}");
            Message = e is HttpRequestException { StatusCode: not null }
                ? e.Message
                : "The race server program could not be sent. Press Rescan to try again.";
        }
    }

    private string Describe(ModsRequest request)
    {
        var names = request.Items.Select(i =>
            i.Kind == ContentKind.Car
                ? Scan?.Cars.GetValueOrDefault(i.Id ?? "")?.Name
                : Scan?.Tracks.GetValueOrDefault(i.Id ?? "")?.Name).OfType<string>().ToList();
        return names.Count switch { 0 => "Mods", 1 => names[0], _ => $"{names[0]} and {names.Count - 1} more" };
    }

    /// <summary>Starts a transfer and returns at once, so the connection stays free.</summary>
    private void Begin(string transferId, string title, Func<ScanResult, List<ZipSource>> choose)
    {
        var transfer = new Transfer(transferId, title);
        if (!_transfers.TryAdd(transferId, transfer)) return;
        var api = _api!;
        _ = Task.Run(() => SendAsync(api, transfer, choose));
    }

    private async Task SendAsync(ServerApi api, Transfer transfer, Func<ScanResult, List<ZipSource>> choose)
    {
        var cancel = transfer.Cancel.Token;
        ZipContent? zip = null;
        try
        {
            if (Scan is null && Scanning is null)
                throw new TransferRefusedException("Vroom Helper has not found Assetto Corsa on this PC.");
            await _firstScan.Task.WaitAsync(cancel);
            var files = choose(Scan!);
            transfer.Total = files.Sum(f => f.Size);
            zip = new ZipContent(files, transfer.Add);
            _log.Write($"Sending {transfer.Title}: {files.Count} files, {transfer.Total} bytes.");
            await api.PostZipAsync(transfer.Id, zip, cancel);
            _log.Write($"Sent {transfer.Title}.");
        }
        catch (Exception) when (cancel.IsCancellationRequested)
        {
            _log.Write($"Cancelled {transfer.Title}.");
        }
        catch (Exception e)
        {
            _log.Write($"Could not send {transfer.Title}: {zip?.Failure?.Message ?? e.Message}");
            var message = e is TransferRefusedException ? e.Message
                : zip?.Failure is not null ? "Vroom Helper could not read one of the files. Close the game and try again."
                : "The upload from Vroom Helper failed.";
            try { await api.PostErrorAsync(transfer.Id, message); }
            catch (Exception post) { _log.Write($"Could not report the failure: {post.Message}"); }
        }
        finally
        {
            zip?.Dispose();
            _transfers.TryRemove(transfer.Id, out _);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _closing.Cancel();
        foreach (var transfer in _transfers.Values) transfer.Cancel.Cancel();
        await _connectionTask;
        _api?.Dispose();
    }
}

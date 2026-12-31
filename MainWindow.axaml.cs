using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace LocalBridge;

public partial class MainWindow : Window
{
    private const string SharePath = "local";
    private TcpListener? _fileListener;
    private CancellationTokenSource? _fileCts;
    private string? _sharedPath;
    private string? _fileUrl;

    public MainWindow()
    {
        InitializeComponent();
        Closed += (_, _) => Cleanup();
    }

    private async void ChooseFile_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a file to share",
            AllowMultiple = false
        });
        if (files.Count == 0) return;

        _sharedPath = files[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(_sharedPath) || !File.Exists(_sharedPath))
        {
            SelectedFileText.Text = "Could not access this file path.";
            return;
        }

        var info = new FileInfo(_sharedPath);
        SelectedFileText.Text = info.Name;
        FileSizeText.Text = FormatSize(info.Length);
        StartFileServer();
    }

    private void StartFileServer()
    {
        StopFileServer(false);
        try
        {
            var ip = GetLanIPv4();
            if (ip is null)
                throw new InvalidOperationException("No active local network IPv4 address was found.");

            _fileListener = new TcpListener(IPAddress.Any, 0);
            _fileListener.Start(20);
            var port = ((IPEndPoint)_fileListener.LocalEndpoint).Port;
            _fileCts = new CancellationTokenSource();
            _fileUrl = $"http://{ip}:{port}/{SharePath}";
            FileUrlText.Text = _fileUrl;
            FileStatusText.Text = "Sharing is active. Open the link on another device connected to the same local network.";
            CopyFileUrlButton.IsEnabled = true;
            StopFileButton.IsEnabled = true;
            _ = AcceptFileRequestsAsync(_fileCts.Token);
        }
        catch (Exception ex)
        {
            FileUrlText.Text = $"Could not start sharing: {ex.Message}";
            FileStatusText.Text = "Check your network connection and try again.";
        }
    }

    private async Task AcceptFileRequestsAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _fileListener is not null)
        {
            TcpClient client;
            try { client = await _fileListener.AcceptTcpClientAsync(token); }
            catch { break; }
            _ = Task.Run(() => HandleFileRequestAsync(client, token), token);
        }
    }

    private async Task HandleFileRequestAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                await using var stream = client.GetStream();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));

                var requestLine = await ReadHttpLineAsync(stream, timeout.Token);
                while (!timeout.IsCancellationRequested)
                {
                    var line = await ReadHttpLineAsync(stream, timeout.Token);
                    if (line.Length == 0) break;
                }

                var requestParts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var requestPath = requestParts.Length > 1 ? requestParts[1] : "/";
                var requestedPath = requestPath.TrimStart('/');

                if (requestLine.StartsWith("GET ", StringComparison.Ordinal) &&
                    string.Equals(requestedPath, SharePath, StringComparison.OrdinalIgnoreCase) &&
                    _sharedPath is { } path && File.Exists(path))
                {
                    var info = new FileInfo(path);
                    var safeName = Uri.EscapeDataString(info.Name);
                    var header = Encoding.UTF8.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {info.Length}\r\nContent-Disposition: attachment; filename*=UTF-8''{safeName}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header, token);
                    await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    await input.CopyToAsync(stream, 64 * 1024, token);
                    await stream.FlushAsync(token);
                    return;
                }

                var notFound = Encoding.UTF8.GetBytes("This share is no longer available.");
                await WriteResponseAsync(stream, "404 Not Found", "text/plain; charset=utf-8", notFound, token);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch { }
        }
    }

    private static async Task WriteResponseAsync(NetworkStream stream, string status,
        string contentType, byte[] body, CancellationToken token)
    {
        var header = Encoding.UTF8.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(body, token);
        await stream.FlushAsync(token);
    }

    private static async Task<string> ReadHttpLineAsync(NetworkStream stream, CancellationToken token)
    {
        var bytes = new List<byte>(128);
        var one = new byte[1];
        while (bytes.Count < 8192)
        {
            var read = await stream.ReadAsync(one.AsMemory(0, 1), token);
            if (read == 0) break;
            if (one[0] == (byte)'\n') break;
            if (one[0] != (byte)'\r') bytes.Add(one[0]);
        }
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    private void StopFile_Click(object? sender, RoutedEventArgs e) => StopFileServer();

    private void StopFileServer(bool updateUi = true)
    {
        try { _fileCts?.Cancel(); } catch { }
        try { _fileListener?.Stop(); } catch { }
        _fileListener = null;
        _fileCts?.Dispose();
        _fileCts = null;
        _fileUrl = null;
        if (updateUi)
        {
            FileUrlText.Text = "Not sharing";
            FileStatusText.Text = "Sharing stopped.";
            CopyFileUrlButton.IsEnabled = false;
            StopFileButton.IsEnabled = false;
        }
    }

    private async void CopyFileUrl_Click(object? sender, RoutedEventArgs e)
    {
        if (_fileUrl is not null && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(_fileUrl);
    }

    private static IPAddress? GetLanIPv4()
    {
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                            n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .SelectMany(n =>
                {
                    var props = n.GetIPProperties();
                    var hasGateway = props.GatewayAddresses.Any(g =>
                        g.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !g.Address.Equals(IPAddress.Any));
                    return props.UnicastAddresses
                        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork &&
                                    !IPAddress.IsLoopback(a.Address))
                        .Select(a => new { Address = a.Address, HasGateway = hasGateway,
                                           InterfaceType = n.NetworkInterfaceType });
                })
                .OrderByDescending(x => x.HasGateway)
                .ThenBy(x => x.InterfaceType == NetworkInterfaceType.Wireless80211 ? 0 : 1)
                .ToArray();
            return candidates.FirstOrDefault()?.Address;
        }
        catch { return null; }
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.##} {units[unit]}";
    }

    private void Cleanup() => StopFileServer(false);
}
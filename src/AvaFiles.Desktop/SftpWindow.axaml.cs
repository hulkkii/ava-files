using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AvaFiles.Desktop;

public partial class SftpWindow : Window
{
    readonly CancellationTokenSource lifetime = new();

    public SftpWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Host.Focus();
        Closed += (_, _) => lifetime.Cancel();
    }

    void ConnectClick(object? sender, RoutedEventArgs e)
    {
        string host = Host.Text?.Trim() ?? "";
        if (host.StartsWith("ssh ", StringComparison.Ordinal)) host = host[4..].Trim();
        try { Close(Sftp.Parse(Sftp.IsRemote(host) ? host : "sftp://" + host).ToString()); }
        catch (ArgumentException ex) { Message.Text = ex.Message; }
    }

    async void PeersClick(object? sender, RoutedEventArgs e)
    {
        Peers.IsEnabled = false;
        try { await ListPeers(lifetime.Token); }
        catch (OperationCanceledException) { Message.Text = "Tailscale timed out."; }
        catch (Exception ex) { Message.Text = ex.Message; }
        finally { Peers.IsEnabled = true; }
    }

    internal record Peer(string Name, string Dns, string IP, bool Online);

    internal static async Task<List<Peer>> ReadPeers(CancellationToken token)
    {
        // An automatic refresh must never run a program from the browsed folder.
        string executable = OperatingSystem.IsWindows() ? "tailscale.exe" : "tailscale";
        string cli = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(Path.IsPathFullyQualified).Select(dir => Path.Combine(dir, executable)).FirstOrDefault(File.Exists)
            ?? throw new IOException("Install the Tailscale CLI to list devices.");
        using var process = Process.Start(new ProcessStartInfo(cli, "status --json")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        }) ?? throw new IOException("Install the Tailscale CLI to list devices.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var stop = timeout.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        string json = await process.StandardOutput.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        if (process.ExitCode != 0) throw new IOException("Could not read Tailscale status. Check that Tailscale is running.");
        using var status = JsonDocument.Parse(json);
        if (!status.RootElement.TryGetProperty("Peer", out var peers) || peers.ValueKind != JsonValueKind.Object)
            throw new IOException("Connect to Tailscale to list devices.");
        var devices = new List<Peer>();
        foreach (var peer in peers.EnumerateObject())
        {
            var device = peer.Value;
            if (!device.TryGetProperty("TailscaleIPs", out var ips) || ips.ValueKind != JsonValueKind.Array) continue;
            string? ip = ips.EnumerateArray().Select(i => i.GetString()).FirstOrDefault(i => i?.Contains('.') == true);
            if (ip == null) continue;
            string name = device.GetProperty("HostName").GetString() ?? ip;
            string dns = device.TryGetProperty("DNSName", out var d) ? d.GetString()?.TrimEnd('.') ?? "" : "";
            devices.Add(new(name, dns, ip, device.TryGetProperty("Online", out var online) && online.ValueKind == JsonValueKind.True));
        }
        return devices;
    }

    async Task ListPeers(CancellationToken token)
    {
        var menu = new MenuFlyout();
        foreach (var device in await ReadPeers(token))
        {
            var item = new MenuItem { Header = $"{device.Name}   {device.IP}   {(device.Online ? "Online" : "Offline")}" };
            item.Click += (_, _) =>
            {
                string text = Host.Text?.Trim() ?? "";
                Host.Text = text[..(text.LastIndexOf('@') + 1)] + device.IP;
                Host.Focus();
                Message.Text = "Add user@ before the address if your SSH username differs.";
            };
            menu.Items.Add(item);
        }
        Message.Text = menu.Items.Count == 0 ? "No Tailscale devices found." : "Choose a Tailscale device.";
        if (menu.Items.Count > 0 && IsVisible) menu.ShowAt(Peers);
    }
}

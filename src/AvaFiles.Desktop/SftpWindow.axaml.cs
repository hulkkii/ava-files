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

    async Task ListPeers(CancellationToken token)
    {
        using var process = Process.Start(new ProcessStartInfo("tailscale", "status --json")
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
        var menu = new MenuFlyout();
        foreach (var peer in peers.EnumerateObject())
        {
            var device = peer.Value;
            if (!device.TryGetProperty("TailscaleIPs", out var ips) || ips.ValueKind != JsonValueKind.Array) continue;
            string? ip = ips.EnumerateArray().Select(i => i.GetString()).FirstOrDefault(i => i?.Contains('.') == true);
            if (ip == null) continue;
            var name = device.GetProperty("HostName").GetString();
            var item = new MenuItem { Header = $"{name}   {ip}" };
            item.Click += (_, _) =>
            {
                string text = Host.Text?.Trim() ?? "";
                Host.Text = text[..(text.LastIndexOf('@') + 1)] + ip;
                Host.Focus();
                Message.Text = "Add user@ before the address if your SSH username differs.";
            };
            menu.Items.Add(item);
        }
        Message.Text = menu.Items.Count == 0 ? "No Tailscale devices found." : "Choose a Tailscale device.";
        if (menu.Items.Count > 0 && IsVisible) menu.ShowAt(Peers);
    }
}

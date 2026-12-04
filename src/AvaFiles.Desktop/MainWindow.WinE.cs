using System.Runtime.Versioning;
using Avalonia.Controls;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    [SupportedOSPlatform("windows")]
    internal void InitializeWinEOption(WindowsWinEShortcut shortcut)
    {
        WinESeparator.IsVisible = WinEOption.IsVisible = true;
        ((MenuFlyout)ViewButton.Flyout!).Opening += (_, _) => UpdateCheckMark();
        WinEOption.Click += (_, _) =>
        {
            try
            {
                if (!shortcut.TrySetEnabled(WinEOption.IsChecked))
                    Status.Text = "Another app has a Win+E override. Turn it off there first.";
                else
                    Status.Text = WinEOption.IsChecked ? "Win+E shortcut enabled." : "Win+E shortcut disabled.";
            }
            catch (Exception ex) when (WindowsWinEShortcut.IsRegistryError(ex))
            {
                Status.Text = $"Could not change Win+E. {ex.Message}";
            }
            UpdateCheckMark();
        };

        void UpdateCheckMark()
        {
            try
            {
                WinEOption.IsChecked = shortcut.IsEnabled();
                WinEOption.IsEnabled = true;
            }
            catch (Exception ex) when (WindowsWinEShortcut.IsRegistryError(ex))
            {
                WinEOption.IsEnabled = false;
                Status.Text = $"Could not read the Win+E setting. {ex.Message}";
            }
        }
    }
}

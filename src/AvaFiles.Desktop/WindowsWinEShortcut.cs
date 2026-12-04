using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace AvaFiles.Desktop;

[SupportedOSPlatform("windows")]
internal sealed class WindowsWinEShortcut(string executable, string classKey = WindowsWinEShortcut.ExplorerClass)
{
    private const string ExplorerClass = @"Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}";
    private const string Verb = @"\shell\opennewwindow";
    private const string Delegate = "DelegateExecute";
    private readonly string command = $"\"{executable}\"";
    private string CommandKey => classKey + Verb + @"\command";

    internal bool IsEnabled()
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var key = root.OpenSubKey(CommandKey);
        return IsOurCommand(Read(key, "")) && Read(key, Delegate) is "";
    }

    // False means another per-user Win+E override already owns the command.
    internal bool TrySetEnabled(bool enabled)
    {
        using var mutex = new Mutex(false, @"Local\AvaFiles.WinE");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(2))) throw new IOException("Another Win+E change is in progress.");
        }
        catch (AbandonedMutexException) { }

        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            object? previousCommand, previousDelegate;
            using (var key = root.OpenSubKey(CommandKey))
            {
                previousCommand = Read(key, "");
                previousDelegate = Read(key, Delegate);
            }
            bool ours = IsOurCommand(previousCommand) && previousDelegate is null or "";

            if (enabled)
            {
                if (!ours && (previousCommand != null || previousDelegate != null)) return false;
                if (ours && previousDelegate is "") return true;

                try
                {
                    using var key = root.CreateSubKey(CommandKey);
                    key.SetValue("", command, RegistryValueKind.String);
                    try { key.SetValue(Delegate, "", RegistryValueKind.String); }
                    catch (Exception ex) when (IsRegistryError(ex) && previousCommand == null)
                    {
                        key.DeleteValue("", throwOnMissingValue: false);
                        throw;
                    }
                }
                catch (Exception ex) when (IsRegistryError(ex) && previousCommand == null)
                {
                    RemoveEmptyKeys(root);
                    throw;
                }
            }
            else
            {
                if (!ours) return true;
                using (var key = root.OpenSubKey(CommandKey, writable: true)!)
                {
                    key.DeleteValue(Delegate, throwOnMissingValue: false);
                    key.DeleteValue("", throwOnMissingValue: false);
                }
                RemoveEmptyKeys(root);
            }

            if (classKey == ExplorerClass) SHChangeNotify(0x08000000, 0, 0, 0); // SHCNE_ASSOCCHANGED
            return true;
        }
        finally { mutex.ReleaseMutex(); }
    }

    private void RemoveEmptyKeys(RegistryKey root)
    {
        // An empty per-user CLSID would still hide the system CLSID in the merged Classes view.
        foreach (string path in new[] { CommandKey, classKey + Verb, classKey + @"\shell", classKey })
        {
            using (var key = root.OpenSubKey(path))
                if (key == null || key.ValueCount != 0 || key.SubKeyCount != 0) break;
            root.DeleteSubKey(path, throwOnMissingSubKey: false);
        }
    }

    private bool IsOurCommand(object? value) => value is string text && command.Equals(text, StringComparison.OrdinalIgnoreCase);

    private static object? Read(RegistryKey? key, string name) =>
        key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);

    internal static bool IsRegistryError(Exception ex) => ex is IOException or UnauthorizedAccessException or SecurityException;

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void SHChangeNotify(uint eventId, uint flags, nint item1, nint item2);
}

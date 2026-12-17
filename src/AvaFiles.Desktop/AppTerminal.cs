using Avalonia.Input;
using RoyalTerminal.Avalonia.Controls;
using RoyalTerminal.Avalonia.Services;
using RoyalTerminal.Terminal;
using RoyalTerminal.Terminal.Services;

namespace AvaFiles.Desktop;

/// <summary>
/// The drawer's terminal. RoyalTerminal also handles keys that the window already handled, so a shortcut the app
/// reserves (Ctrl+J) would otherwise reach the shell as a line feed. Its input adapter leaves those keys to the app.
/// </summary>
internal sealed class AppTerminal() : TerminalControl(new TerminalSessionService(), new ReservedKeyInputAdapter(new DefaultTerminalInputAdapter()),
    new DefaultTerminalSelectionService(), new DefaultTerminalScrollService(),
    new DefaultVtProcessorFactory([new GhosttyVtProcessorProvider()]), new DefaultPtyFactory())
{
    internal required TerminalCommandSpec Command { get; init; }
    internal required string StartFolder { get; init; }

    protected override Type StyleKeyOverride => typeof(TerminalControl);

    internal static bool IsReserved(Key key, KeyModifiers modifiers) => IsToggle(key, modifiers) || ZoomStep(key, modifiers) != null;

    internal static bool IsToggle(Key key, KeyModifiers modifiers) =>
        key == Key.J && modifiers is KeyModifiers.Control or KeyModifiers.Meta;

    /// <summary>Ctrl+Plus and Ctrl+Minus change the font size by one step, and Ctrl+0 resets it (0). Shift is allowed
    /// because some layouts type + with Shift.</summary>
    internal static int? ZoomStep(Key key, KeyModifiers modifiers) =>
        (modifiers & ~KeyModifiers.Shift) is not (KeyModifiers.Control or KeyModifiers.Meta) ? null : key switch
        {
            Key.OemPlus or Key.Add => 1,
            Key.OemMinus or Key.Subtract => -1,
            Key.D0 or Key.NumPad0 => 0,
            _ => null
        };

    sealed class ReservedKeyInputAdapter(ITerminalInputAdapter inner) : ITerminalInputAdapter
    {
        bool dropText; // A reserved key can still produce text input, such as "j", "+" or a line feed.

        public bool HandleKeyDown(KeyEventArgs e, ITerminalSessionService sessionService, IVtProcessor? vtProcessor)
        {
            dropText = IsReserved(e.Key, e.KeyModifiers);
            return !dropText && inner.HandleKeyDown(e, sessionService, vtProcessor);
        }

        public bool HandleKeyUp(KeyEventArgs e, ITerminalSessionService sessionService) =>
            !IsReserved(e.Key, e.KeyModifiers) && inner.HandleKeyUp(e, sessionService);

        public bool HandleTextInput(TextInputEventArgs e, ITerminalSessionService sessionService)
        {
            if (dropText)
            {
                dropText = false;
                if (e.Text is "j" or "J" or "\n" or "+" or "=" or "-" or "0") return false;
            }
            return inner.HandleTextInput(e, sessionService);
        }
    }
}

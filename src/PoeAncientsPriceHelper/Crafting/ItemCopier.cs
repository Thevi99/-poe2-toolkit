using SharpHook;
using SharpHook.Data;
using Clipboard = System.Windows.Clipboard;

namespace PoeAncientsPriceHelper.Crafting;

// Copies the item under the cursor the way the player would: it sends Ctrl+C (Ctrl+Alt+C for the
// advanced text with prefix/suffix tiers) to the game ONCE per hotkey press, reads the clipboard, and
// puts the player's previous clipboard text back. It never clicks or uses items — one key press from
// the player is one copy, nothing more.
internal static class ItemCopier
{
    private static readonly EventSimulator Simulator = new();

    // Must run on the UI (STA) thread: the WPF clipboard requires it.
    public static async Task<string?> CopyHoveredItemAsync(bool advanced)
    {
        string? previous = null;
        try { if (Clipboard.ContainsText()) previous = Clipboard.GetText(); } catch { /* clipboard busy */ }
        try { Clipboard.Clear(); } catch { }

        await Task.Run(() => SendCopy(advanced));

        string? text = null;
        for (int i = 0; i < 20 && text is null; i++)
        {
            await Task.Delay(30);
            try
            {
                if (Clipboard.ContainsText())
                {
                    var t = Clipboard.GetText();
                    if (ItemText.LooksLikeItem(t)) text = t;
                }
            }
            catch { /* clipboard still owned by the game: retry */ }
        }

        // Restore what the player had copied before (only plain text is kept).
        if (previous is not null)
        {
            try { Clipboard.SetText(previous); } catch { }
        }
        return text;
    }

    private static void SendCopy(bool advanced)
    {
        // Let go of any modifiers the player is still holding from the hotkey chord first, so the game
        // sees exactly Ctrl(+Alt)+C.
        Simulator.SimulateKeyRelease(KeyCode.VcLeftShift);
        Simulator.SimulateKeyPress(KeyCode.VcLeftControl);
        if (advanced) Simulator.SimulateKeyPress(KeyCode.VcLeftAlt);
        Simulator.SimulateKeyPress(KeyCode.VcC);
        Thread.Sleep(15);
        Simulator.SimulateKeyRelease(KeyCode.VcC);
        if (advanced) Simulator.SimulateKeyRelease(KeyCode.VcLeftAlt);
        Simulator.SimulateKeyRelease(KeyCode.VcLeftControl);
    }
}

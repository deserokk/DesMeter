using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using DesMeter.UI;

namespace DesMeter;

internal static class KeyPicker
{
    private static bool capturing;

    private static readonly VirtualKey[] Ignored =
    [
        VirtualKey.NO_KEY, VirtualKey.CONTROL, VirtualKey.MENU, VirtualKey.SHIFT,
        VirtualKey.LCONTROL, VirtualKey.RCONTROL, VirtualKey.LMENU, VirtualKey.RMENU,
        VirtualKey.LSHIFT, VirtualKey.RSHIFT, VirtualKey.LBUTTON, VirtualKey.RBUTTON,
    ];

    internal static void Reset() => capturing = false;

    internal static bool Draw(Configuration config)
    {
        if (!capturing)
        {
            var bound = config.ToggleKey != VirtualKey.NO_KEY;
            if (Chrome.NeonButton($"{Label(config)}##desmeter-key", bound ? Neon.Accent : Neon.Dim, primary: false, width: 150f * Chrome.Scale))
                capturing = true;

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Click to bind a toggle hotkey. Press Escape while binding to clear.");

            return false;
        }

        Chrome.NeonButton("Press a key...##desmeter-key-listen", Neon.Green, primary: true, width: 150f * Chrome.Scale);
        ImGui.SameLine(0f, 8f * Chrome.Scale);

        if (Chrome.NeonButton("Cancel##desmeter-key-cancel", Neon.Dim))
        {
            capturing = false;
            return false;
        }

        foreach (var key in Plugin.Keys.GetValidVirtualKeys())
        {
            if (Ignored.Contains(key) || !Plugin.Keys[key]) continue;

            if (key == VirtualKey.ESCAPE)
            {
                config.ToggleKey = VirtualKey.NO_KEY;
                config.ToggleCtrl = config.ToggleAlt = config.ToggleShift = false;
            }
            else
            {
                config.ToggleKey = key;
                config.ToggleCtrl = Plugin.Keys[VirtualKey.CONTROL];
                config.ToggleAlt = Plugin.Keys[VirtualKey.MENU];
                config.ToggleShift = Plugin.Keys[VirtualKey.SHIFT];
            }

            capturing = false;
            return true;
        }

        return false;
    }

    internal static string Label(Configuration config)
    {
        if (config.ToggleKey == VirtualKey.NO_KEY) return "Unbound";

        return (config.ToggleCtrl ? "Ctrl+" : "")
             + (config.ToggleAlt ? "Alt+" : "")
             + (config.ToggleShift ? "Shift+" : "")
             + config.ToggleKey.GetFancyName();
    }
}

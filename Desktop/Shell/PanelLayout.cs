using Relay.Desktop.Services;

namespace Relay.Desktop.Shell;

internal static class PanelLayout
{
    public static readonly (string Key, string Label)[] Items =
    [
        ("MediaCard", "Now playing"), ("Devices", "Devices"), ("Storage", "Storage"),
        ("MixerTile", "Volume mixer"), ("MicTile", "Microphone"), ("OutputTile", "Headset / output"),
        ("MemoryTile", "Free memory"), ("TempTile", "Clean temp"), ("AwakeTile", "Keep awake"),
        ("PowerTile", "Power plan"), ("MusicTile", "Taskbar music"), ("LightingTile", "Lighting"),
        ("MouseTile", "Mouse"), ("MacroTile", "Macros"), ("ColorRow", "Quick colour")
    ];

    public static bool Show(string key) => !AppState.Current.Settings.HiddenPanelItems.Contains(key);
}

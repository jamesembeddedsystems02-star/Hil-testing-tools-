using System.IO;
using System.Text.Json;

namespace Hil.Desktop;

/// <summary>
/// Per-user visual layout preferences. These are intentionally outside .gshil ECU projects:
/// moving or hiding an instrument pane must not alter simulation configuration.
/// </summary>
internal sealed record ToolPaneLayout(
    bool Visible = true,
    double FloatWidth = 780,
    double FloatHeight = 530,
    double? FloatLeft = null,
    double? FloatTop = null);

internal static class ToolPaneLayoutStore
{
    static readonly object Gate = new();
    static string? loadedPath;
    static Dictionary<string, ToolPaneLayout> states = new(StringComparer.Ordinal);

    static string PathName => Environment.GetEnvironmentVariable("GLOBALSCALAR_UI_LAYOUT_PATH") is { Length: > 0 } path
        ? path
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GlobalScalarHIL", "tool-panes.json");

    static void Load(string path)
    {
        if (loadedPath == path) return;
        loadedPath = path;
        states = new Dictionary<string, ToolPaneLayout>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 1024 * 1024) return;
            var parsed = JsonSerializer.Deserialize<Dictionary<string, ToolPaneLayout?>>(File.ReadAllText(path));
            if (parsed == null) return;
            foreach (var (key, layout) in parsed)
                if (layout != null && key.Length > 0)
                    states[key] = layout with
                    {
                        FloatWidth = Math.Clamp(layout.FloatWidth, 380, 4000),
                        FloatHeight = Math.Clamp(layout.FloatHeight, 250, 3000),
                        FloatLeft = layout.FloatLeft is { } left && double.IsFinite(left) ? left : null,
                        FloatTop = layout.FloatTop is { } top && double.IsFinite(top) ? top : null
                    };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A corrupt or inaccessible user preference file must never prevent the UI opening.
            states.Clear();
        }
    }

    public static ToolPaneLayout Read(string key)
    {
        lock (Gate)
        {
            Load(PathName);
            return states.TryGetValue(key, out var state) ? state : new ToolPaneLayout();
        }
    }

    public static void SetVisibility(string key, bool visible) =>
        Update(key, current => current with { Visible = visible });

    public static void SetFloatingBounds(string key, double width, double height, double left, double top)
    {
        // A startup-centred WPF window can report an undefined Left/Top in some
        // environments; preserve size even when only coordinates are unavailable.
        if (!double.IsFinite(width) || !double.IsFinite(height) || width < 380 || height < 250) return;
        Update(key, current => current with
        {
            FloatWidth = Math.Clamp(width, 380, 4000),
            FloatHeight = Math.Clamp(height, 250, 3000),
            FloatLeft = double.IsFinite(left) ? left : current.FloatLeft,
            FloatTop = double.IsFinite(top) ? top : current.FloatTop
        });
    }

    static void Update(string key, Func<ToolPaneLayout, ToolPaneLayout> edit)
    {
        lock (Gate)
        {
            var path = PathName;
            Load(path);
            states[key] = edit(states.TryGetValue(key, out var value) ? value : new ToolPaneLayout());
            var directory = Path.GetDirectoryName(path);
            if (string.IsNullOrWhiteSpace(directory)) return;
            try
            {
                Directory.CreateDirectory(directory);
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temp, JsonSerializer.Serialize(states, new JsonSerializerOptions { WriteIndented = true }));
                    File.Move(temp, path, overwrite: true);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The layout is non-critical; leave the current workbench and ECU data intact.
                Ui.ErrorSink?.Invoke("Unable to save tool pane layout: " + ex.Message);
            }
        }
    }
}

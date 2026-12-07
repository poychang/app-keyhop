using System.Text.Json;
using System.Text.Json.Serialization;

namespace KeyHop.Core;

public enum EdgeMode
{
    Auto,
    Left,
    Right
}

public enum ThemePreference
{
    System,
    Light,
    Dark
}

// Preferences only: nothing here authorizes a receiver or starts Bluetooth.
public sealed record AppSettings
{
    public EdgeMode Edge { get; init; } = EdgeMode.Auto;
    public int ReceiverHeight { get; init; } = EdgeSwitchTracker.DefaultReceiverHeight;
    public EntryPlacement Entry { get; init; } = EntryPlacement.Direct;
    public int ToggleFunctionKey { get; init; } = ShortcutSettings.Default.ToggleFunctionKey;
    public int ReturnFunctionKey { get; init; } = ShortcutSettings.Default.ReturnFunctionKey;
    public ThemePreference Theme { get; init; } = ThemePreference.System;

    [JsonIgnore]
    public ShortcutSettings Shortcuts => new(ToggleFunctionKey, ReturnFunctionKey);

    public string? Validate()
    {
        if (!Enum.IsDefined(Edge) || !Enum.IsDefined(Entry) || !Enum.IsDefined(Theme))
            return "設定值無效。";
        if (ReceiverHeight is < EdgeSwitchTracker.MinimumReceiverHeight or > EdgeSwitchTracker.MaximumReceiverHeight)
            return $"iPad 高度須為 {EdgeSwitchTracker.MinimumReceiverHeight} 到 {EdgeSwitchTracker.MaximumReceiverHeight} 的整數。";
        return Shortcuts.Validate();
    }

    // Damaged or hand-edited files must never stop the app; invalid parts fall back to defaults one by one.
    public AppSettings Sanitize()
    {
        var defaults = new AppSettings();
        var result = this;
        if (!Enum.IsDefined(result.Edge))
            result = result with { Edge = defaults.Edge };
        if (!Enum.IsDefined(result.Entry))
            result = result with { Entry = defaults.Entry };
        if (!Enum.IsDefined(result.Theme))
            result = result with { Theme = defaults.Theme };
        if (result.ReceiverHeight is < EdgeSwitchTracker.MinimumReceiverHeight or > EdgeSwitchTracker.MaximumReceiverHeight)
            result = result with { ReceiverHeight = defaults.ReceiverHeight };
        if (result.Shortcuts.Validate() is not null)
            result = result with { ToggleFunctionKey = defaults.ToggleFunctionKey, ReturnFunctionKey = defaults.ReturnFunctionKey };
        return result;
    }

    public static AppSettings Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new();
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new();
            var defaults = new AppSettings();
            return new AppSettings
            {
                Edge = ReadEnum(root, nameof(Edge), defaults.Edge),
                ReceiverHeight = ReadInt(root, nameof(ReceiverHeight), defaults.ReceiverHeight),
                Entry = ReadEnum(root, nameof(Entry), defaults.Entry),
                ToggleFunctionKey = ReadInt(root, nameof(ToggleFunctionKey), defaults.ToggleFunctionKey),
                ReturnFunctionKey = ReadInt(root, nameof(ReturnFunctionKey), defaults.ReturnFunctionKey),
                Theme = ReadEnum(root, nameof(Theme), defaults.Theme)
            }.Sanitize();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    private static int ReadInt(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number)
            ? number : fallback;

    private static T ReadEnum<T>(JsonElement root, string name, T fallback) where T : struct, Enum =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
        Enum.TryParse(value.GetString(), ignoreCase: true, out T parsed) && Enum.IsDefined(parsed)
            ? parsed : fallback;

    public string ToJson() => JsonSerializer.Serialize(this, AppSettingsJsonContext.Default.AppSettings);
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;

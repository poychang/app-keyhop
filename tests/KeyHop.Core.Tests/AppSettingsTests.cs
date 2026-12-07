using Xunit;

namespace KeyHop.Core.Tests;

public sealed class AppSettingsTests
{
    [Fact]
    public void Defaults_match_the_documented_behavior()
    {
        var settings = new AppSettings();
        Assert.Null(settings.Validate());
        Assert.Equal(EdgeMode.Auto, settings.Edge);
        Assert.Equal(EntryPlacement.Direct, settings.Entry);
        Assert.Equal(ThemePreference.System, settings.Theme);
        Assert.Equal(new ShortcutSettings(9, 10), settings.Shortcuts);
    }

    [Fact]
    public void Settings_round_trip_through_json()
    {
        var original = new AppSettings
        {
            Edge = EdgeMode.Right,
            ReceiverHeight = 900,
            Entry = EntryPlacement.None,
            ToggleFunctionKey = 7,
            ReturnFunctionKey = 8,
            Theme = ThemePreference.Dark
        };
        Assert.Equal(original, AppSettings.Parse(original.ToJson()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{ not json")]
    [InlineData("[1,2]")]
    public void Unreadable_input_yields_defaults(string? json) => Assert.Equal(new AppSettings(), AppSettings.Parse(json));

    [Fact]
    public void Invalid_values_fall_back_individually_and_keep_valid_ones()
    {
        var parsed = AppSettings.Parse("""
            { "Edge": "Left", "ReceiverHeight": 3, "Entry": "Nope", "ToggleFunctionKey": 5, "ReturnFunctionKey": 5, "Theme": "Dark" }
            """);
        Assert.Equal(EdgeMode.Left, parsed.Edge);
        Assert.Equal(ThemePreference.Dark, parsed.Theme);
        Assert.Equal(EdgeSwitchTracker.DefaultReceiverHeight, parsed.ReceiverHeight);
        Assert.Equal(ShortcutSettings.Default, parsed.Shortcuts);
        Assert.Null(parsed.Validate());
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(9, 13)]
    [InlineData(6, 6)]
    public void Shortcuts_must_be_distinct_function_keys(int toggle, int back) =>
        Assert.NotNull(new ShortcutSettings(toggle, back).Validate());

    [Fact]
    public void Function_keys_map_to_virtual_keys()
    {
        var shortcuts = new ShortcutSettings(1, 12);
        Assert.Equal(0x70, shortcuts.ToggleVirtualKey);
        Assert.Equal(0x7B, shortcuts.ReturnVirtualKey);
        Assert.Equal("Ctrl+Alt+F12", shortcuts.ReturnText);
    }

    [Fact]
    public void Store_saves_atomically_and_rejects_invalid_settings()
    {
        string folder = Path.Combine(Path.GetTempPath(), "keyhop-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AppSettingsStore(Path.Combine(folder, "nested", "settings.json"));
            Assert.Equal(new AppSettings(), store.Load());
            var saved = new AppSettings { Edge = EdgeMode.Left, Theme = ThemePreference.Light };
            store.Save(saved);
            Assert.Equal(saved, store.Load());
            Assert.Empty(Directory.GetFiles(Path.Combine(folder, "nested"), "*.tmp"));
            Assert.Throws<ArgumentException>(() => store.Save(new AppSettings { ReceiverHeight = 1 }));
            Assert.Equal(saved, store.Load());
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }
}

public sealed class SetupProgressTests
{
    private static string Render(SetupInputs inputs) =>
        string.Concat(SetupProgress.Evaluate(inputs).Select(s => s.Status switch
        {
            SetupStatus.Done => 'D',
            SetupStatus.Current => 'C',
            _ => 'P'
        }));

    [Fact]
    public void Not_running_starts_at_enable() =>
        Assert.Equal("CPPP", Render(new(false, false, false, ReceiverState.Unavailable, false)));

    [Fact]
    public void Running_without_channels_needs_pairing() =>
        Assert.Equal("DCPP", Render(new(true, false, false, ReceiverState.AwaitingAuthorization, false)));

    [Fact]
    public void Receiver_with_channels_needs_authorization() =>
        Assert.Equal("DDCP", Render(new(true, true, false, ReceiverState.AwaitingAuthorization, false)));

    [Fact]
    public void Authorized_and_ready_is_ready_to_use() =>
        Assert.Equal("DDDC", Render(new(true, true, true, ReceiverState.Ready, false)));

    [Fact]
    public void Remote_completes_every_step() =>
        Assert.Equal("DDDD", Render(new(true, true, true, ReceiverState.Ready, true)));

    [Fact]
    public void Authorized_but_channels_lost_returns_to_pairing() =>
        Assert.Equal("DCPP", Render(new(true, false, true, ReceiverState.AwaitingChannels, false)));

    [Fact]
    public void Lost_advertising_returns_to_enable() =>
        Assert.Equal("CPPP", Render(new(true, true, true, ReceiverState.Unavailable, false)));
}

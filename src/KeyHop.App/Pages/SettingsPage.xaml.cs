using System.ComponentModel;
using KeyHop.App.Models;
using KeyHop.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KeyHop.App.Pages;

public sealed partial class SettingsPage : Page
{
    private bool _loading;

    public SettingsPage()
    {
        InitializeComponent();
        _loading = true;
        for (int key = 1; key <= 12; key++)
        {
            ToggleBox.Items.Add($"Ctrl+Alt+F{key}");
            ReturnBox.Items.Add($"Ctrl+Alt+F{key}");
        }
        _loading = false;
        Loaded += (_, _) =>
        {
            Model.PropertyChanged += OnModelChanged;
            Load();
        };
        Unloaded += (_, _) => Model.PropertyChanged -= OnModelChanged;
    }

    public AppModel Model => App.Model;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.Settings))
            Load();
    }

    private void Load()
    {
        var settings = Model.Settings;
        _loading = true;
        EdgeChoice.SelectedIndex = (int)settings.Edge;
        EntryChoice.SelectedIndex = (int)settings.Entry;
        HeightBox.Value = settings.ReceiverHeight;
        ToggleBox.SelectedIndex = settings.ToggleFunctionKey - 1;
        ReturnBox.SelectedIndex = settings.ReturnFunctionKey - 1;
        ThemeChoice.SelectedIndex = (int)settings.Theme;
        _loading = false;
    }

    private async void OnEdgeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && EdgeChoice.SelectedIndex >= 0)
            await Model.ChangeSettingsAsync(s => s with { Edge = (EdgeMode)EdgeChoice.SelectedIndex });
    }

    private async void OnEntryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && EntryChoice.SelectedIndex >= 0)
            await Model.ChangeSettingsAsync(s => s with { Entry = (EntryPlacement)EntryChoice.SelectedIndex });
    }

    private async void OnHeightChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || double.IsNaN(args.NewValue))
            return;
        await Model.ChangeSettingsAsync(s => s with { ReceiverHeight = (int)Math.Round(args.NewValue) });
    }

    private async void OnShortcutChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ToggleBox.SelectedIndex < 0 || ReturnBox.SelectedIndex < 0)
            return;
        int toggle = ToggleBox.SelectedIndex + 1, back = ReturnBox.SelectedIndex + 1;
        await Model.ChangeSettingsAsync(s => s with { ToggleFunctionKey = toggle, ReturnFunctionKey = back });
    }

    private async void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && ThemeChoice.SelectedIndex >= 0)
            await Model.ChangeSettingsAsync(s => s with { Theme = (ThemePreference)ThemeChoice.SelectedIndex });
    }
}

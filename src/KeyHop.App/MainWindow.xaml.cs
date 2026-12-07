using System.ComponentModel;
using System.Runtime.InteropServices;
using KeyHop.App.Models;
using KeyHop.App.Pages;
using KeyHop.Core;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;

namespace KeyHop.App;

public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string, Type> Pages = new()
    {
        ["status"] = typeof(StatusPage),
        ["pairing"] = typeof(PairingPage),
        ["activity"] = typeof(ActivityPage),
        ["settings"] = typeof(SettingsPage),
        ["about"] = typeof(AboutPage)
    };

    private bool _allowClose;
    private bool _hintShown;

    public MainWindow()
    {
        InitializeComponent();
        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        ConfigureAppWindow();
        ApplyTheme();

        var model = App.Model;
        model.ThemeChanged += ApplyTheme;
        model.PropertyChanged += OnModelChanged;
        Nav.SelectedItem = Nav.MenuItems[0];
        AppWindow.Closing += OnClosing;
    }

    // Brings the window back from the tray or from a minimized state.
    public void Reveal()
    {
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
    }

    public void AllowClose() => _allowClose = true;

    public void NavigateTo(string tag)
    {
        var item = Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag as string == tag);
        if (item is not null)
            Nav.SelectedItem = item;
    }

    private void ConfigureAppWindow()
    {
        nint hwnd = WindowNative.GetWindowHandle(this);
        string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "KeyHop.ico");
        if (File.Exists(icon))
            AppWindow.SetIcon(icon);
        double scale = GetDpiForWindow(hwnd) / 96.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = (int)Math.Min(1080 * scale, area.Width - 40);
        int height = (int)Math.Min(760 * scale, area.Height - 40);
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
            area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(820 * scale);
            presenter.PreferredMinimumHeight = (int)(560 * scale);
        }
    }

    private void ApplyTheme()
    {
        var theme = App.Model.Settings.Theme switch
        {
            ThemePreference.Light => ElementTheme.Light,
            ThemePreference.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        RootGrid.RequestedTheme = theme;
        AppWindow.TitleBar.PreferredTheme = theme switch
        {
            ElementTheme.Light => TitleBarTheme.Light,
            ElementTheme.Dark => TitleBarTheme.Dark,
            _ => TitleBarTheme.UseDefaultAppMode
        };
    }

    private void OnNavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is string tag && Pages.TryGetValue(tag, out var page) && ContentFrame.CurrentSourcePageType != page)
            ContentFrame.Navigate(page);
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.ErrorMessage) or nameof(AppModel.HasError))
        {
            ErrorBar.Message = App.Model.ErrorMessage ?? string.Empty;
            ErrorBar.IsOpen = App.Model.HasError;
        }
    }

    private void OnErrorClosed(InfoBar sender, object args) => App.Model.DismissError();

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose || !App.Model.IsRunning)
            return;
        // While running, the tray icon is the only way back to the window, so closing only hides it.
        args.Cancel = true;
        sender.Hide();
        if (!_hintShown)
        {
            _hintShown = true;
            App.Model.Log.Add("視窗已隱藏到系統匣；KeyHop 仍在執行。左鍵點系統匣圖示可再次開啟，右鍵選單可結束。");
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);
}

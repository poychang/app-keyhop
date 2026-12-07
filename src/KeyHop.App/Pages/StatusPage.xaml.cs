using System.ComponentModel;
using KeyHop.App.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace KeyHop.App.Pages;

public sealed partial class StatusPage : Page
{
    public StatusPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Model.PropertyChanged += OnModelChanged;
            UpdateBadge();
        };
        Unloaded += (_, _) => Model.PropertyChanged -= OnModelChanged;
    }

    public AppModel Model => App.Model;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.Kind))
            UpdateBadge();
    }

    private void UpdateBadge()
    {
        string key = Model.Kind switch
        {
            StatusKind.Fault => "KindFault",
            StatusKind.Waiting or StatusKind.NeedsAuthorization => "KindWaiting",
            StatusKind.Ready => "KindReady",
            StatusKind.Remote => "KindRemote",
            _ => "KindNeutral"
        };
        HeroBadge.Fill = (Brush)Resources[key];
    }

    private async void OnStartClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "啟用 KeyHop",
            PrimaryButtonText = "啟用",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    Line("啟用後，KeyHop 會開始藍牙廣播讓 iPad 配對這台電腦，並註冊快捷鍵與邊緣切換。"),
                    Line("• 只使用電腦內建藍牙；請確認沒有插入外接藍牙轉接器。"),
                    Line("• 啟用本身不會授權任何裝置，授權一定由你在「配對」頁手動確認。"),
                    Line("• 不記錄鍵盤與滑鼠內容；輸入預設留在 Windows。")
                }
            }
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await Model.StartAsync();
    }

    private static TextBlock Line(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private async void OnStopClick(object sender, RoutedEventArgs e) => await Model.StopAsync();

    private async void OnAuthorizeRememberedClick(object sender, RoutedEventArgs e) => await Model.AuthorizeRememberedAsync();

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => App.MainWindow.NavigateTo("settings");
}

using KeyHop.App.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KeyHop.App.Pages;

public sealed partial class PairingPage : Page
{
    public PairingPage()
    {
        InitializeComponent();
    }

    public AppModel Model => App.Model;

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await Model.RefreshReceiversAsync();

    private async void OnAuthorizeClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not ReceiverRow row)
            return;
        bool confirmed = await ConfirmAsync("授權這台 iPad？",
            $"「{row.Name}」將可接收你的鍵盤與滑鼠輸入。\n\n請確認這是你手上的 iPad，並已核對兩端的配對提示。名稱相同或無法確認時請取消。",
            "授權");
        if (confirmed)
            await Model.AuthorizeAsync(row);
    }

    private async void OnRememberClick(object sender, RoutedEventArgs e) => await Model.RememberAsync();

    private async void OnForgetClick(object sender, RoutedEventArgs e)
    {
        bool confirmed = await ConfirmAsync("忘記接收端？",
            "KeyHop 會清除本次授權與已記住的記錄，之後需要重新核對並授權。Windows 的藍牙配對不會被移除。",
            "忘記");
        if (confirmed)
            await Model.ForgetAsync();
    }

    private async Task<bool> ConfirmAsync(string title, string message, string primary)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primary,
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}

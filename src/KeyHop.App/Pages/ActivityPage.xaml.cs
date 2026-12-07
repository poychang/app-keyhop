using System.Collections.Specialized;
using KeyHop.App.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace KeyHop.App.Pages;

public sealed partial class ActivityPage : Page
{
    public ActivityPage()
    {
        InitializeComponent();
        Model.Log.Lines.CollectionChanged += OnLinesChanged;
    }

    public AppModel Model => App.Model;

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && Model.Log.Lines.Count > 0)
            LogList.ScrollIntoView(Model.Log.Lines[^1]);
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        var data = new DataPackage();
        data.SetText(Model.Log.Export());
        Clipboard.SetContent(data);
    }

    private void OnClearClick(object sender, RoutedEventArgs e) => Model.Log.Clear();

    private void OnDiagnosticsClick(object sender, RoutedEventArgs e) =>
        Model.Log.Add("邊緣診斷：" + Model.Service.EdgeDiagnostics());
}

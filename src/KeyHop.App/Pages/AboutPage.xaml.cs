using System.Reflection;
using Microsoft.UI.Xaml.Controls;

namespace KeyHop.App.Pages;

public sealed partial class AboutPage : Page
{
    public AboutPage()
    {
        InitializeComponent();
        string version = typeof(AboutPage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0";
        VersionText.Text = $"版本 {version.Split('+')[0]}";
    }
}

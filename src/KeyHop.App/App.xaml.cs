using KeyHop.App.Models;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace KeyHop.App;

public partial class App : Application
{
    private const string InstanceMutexName = @"Local\KeyHop.App";
    private const string ShowEventName = @"Local\KeyHop.App.Show";
    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private DispatcherQueue? _dispatcher;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, args) =>
        {
            args.Handled = true;
            Model?.ReportError(args.Exception);
        };
    }

    public static AppModel Model { get; private set; } = null!;
    public static MainWindow MainWindow { get; private set; } = null!;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _instanceMutex = new Mutex(true, InstanceMutexName, out bool first);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        if (!first)
        {
            // A running instance already owns the tray and the input bridge; just bring it forward.
            _showEvent.Set();
            Environment.Exit(0);
            return;
        }

        _dispatcher = DispatcherQueue.GetForCurrentThread();
        var log = new ActivityLog(Post);
        Console.SetOut(log.CreateWriter(false));
        Console.SetError(log.CreateWriter(true));
        Model = new AppModel(Post, log);
        Model.OpenRequested += ShowMainWindow;
        Model.QuitRequested += () => _ = ExitAsync();

        MainWindow = new MainWindow();
        MainWindow.Activate();
        StartShowListener();
    }

    public void ShowMainWindow() => MainWindow.Reveal();

    public async Task ExitAsync()
    {
        await Model.ShutdownAsync();
        MainWindow.AllowClose();
        MainWindow.Close();
        Exit();
    }

    private void Post(Action action) => _dispatcher?.TryEnqueue(() => action());

    private void StartShowListener()
    {
        var show = _showEvent!;
        var thread = new Thread(() =>
        {
            while (show.WaitOne())
                Post(ShowMainWindow);
        })
        {
            IsBackground = true,
            Name = "KeyHop show listener"
        };
        thread.Start();
    }
}

using PasswordVault.Core.Sync;
using PasswordVault.Mobile.Pages;

namespace PasswordVault.Mobile;

public partial class App : Application
{
    private static Window? _window;
    private static VaultSession? _session;
    private static MobileSettings? _settings;
    private static DateTime? _backgroundedAt;

    public App()
    {
        InitializeComponent();
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        _window = new Window(new ContentPage { Content = new ActivityIndicator { IsRunning = true, VerticalOptions = LayoutOptions.Center } });

        // Auto-lock: when the app comes back after being in the background longer than the limit.
        _window.Stopped += (_, _) => _backgroundedAt = DateTime.UtcNow;
        _window.Resumed += (_, _) =>
        {
            if (_session is not null && _backgroundedAt is { } t && _settings is not null &&
                DateTime.UtcNow - t > TimeSpan.FromSeconds(_settings.LockAfterSeconds))
                Lock();
            _backgroundedAt = null;
        };

        _window.Created += async (_, _) => await StartAsync();
        return _window;
    }

    private static async Task StartAsync()
    {
        _settings = await MobileSettings.LoadAsync();
        if (_settings.Provider is null)
        {
            var nav = new NavigationPage();
            await nav.PushAsync(new StoragePage(_settings, s => { _settings = s; ShowUnlock(); return Task.CompletedTask; }));
            Show(nav);
        }
        else ShowUnlock();
    }

    private static void ShowUnlock() => Show(new NavigationPage(new UnlockPage(_settings!)));

    public static void ShowVault(VaultSession session, SyncResult result, MobileSettings settings)
    {
        _session = session; _settings = settings;
        Show(new NavigationPage(new VaultPage(session, result, settings)));
    }

    /// <summary>Wipes the in-memory key and entries and returns to the unlock screen.</summary>
    public static void Lock()
    {
        if (_window?.Page is NavigationPage { RootPage: VaultPage { Busy: true } vault })
        {
            vault.LockPending = true;   // finish the sync first; the key is still in use
            return;
        }
        _session?.Dispose();
        _session = null;
        if (_settings is not null) ShowUnlock();
    }

    private static void Show(Page page)
    {
        if (page is NavigationPage nav) { nav.BarBackgroundColor = Ui.Accent; nav.BarTextColor = Colors.White; }
        MainThread.BeginInvokeOnMainThread(() => _window!.Page = page);
    }
}

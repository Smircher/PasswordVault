using PasswordVault.Core.Profiles;
using PasswordVault.Core.Sync;
using PasswordVault.Mobile.Pages;
using PasswordVault.Mobile.Services;

namespace PasswordVault.Mobile;

public partial class App : Application
{
    private static Window? _window;
    private static VaultSession? _session;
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
            if (_session is not null && _backgroundedAt is { } t &&
                DateTime.UtcNow - t > TimeSpan.FromSeconds(Profiles.LockAfterSeconds))
                Lock(manual: false);
            _backgroundedAt = null;
        };

        _window.Created += async (_, _) => await StartAsync();
        return _window;
    }

    private static async Task StartAsync()
    {
        await Profiles.LoadAsync();
        ShowUnlock(autoPrompt: true);
    }

    private static void ShowUnlock(bool autoPrompt) => Show(new NavigationPage(new UnlockPage(autoPrompt)));

    public static void ShowVault(VaultSession session, SyncResult result, VaultProfile vault)
    {
        _session = session;
        Show(new NavigationPage(new VaultPage(session, result, vault)));
    }

    /// <summary>
    /// Wipes the in-memory key and entries and returns to the unlock screen (where another vault can be picked).
    /// <paramref name="manual"/>: the user pressed Lock / Switch vault, so don't pop up the fingerprint prompt again.
    /// </summary>
    public static void Lock() => Lock(manual: true);

    public static void Lock(bool manual)
    {
        if (_window?.Page is NavigationPage { RootPage: VaultPage { Busy: true } vault })
        {
            vault.LockPending = true;   // finish the sync first; the key is still in use
            return;
        }
        _session?.Dispose();
        _session = null;
        ShowUnlock(autoPrompt: !manual);
    }

    private static void Show(Page page)
    {
        if (page is NavigationPage nav) { nav.BarBackgroundColor = Ui.Accent; nav.BarTextColor = Colors.White; }
        MainThread.BeginInvokeOnMainThread(() => _window!.Page = page);
    }
}

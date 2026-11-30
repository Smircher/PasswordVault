using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;

namespace PasswordVault.Mobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
#if !DEBUG
        // Block screenshots, screen recording and the app's thumbnail in Recents.
        // (Left off in Debug builds so the app can be screenshotted while developing.)
        Window?.SetFlags(WindowManagerFlags.Secure, WindowManagerFlags.Secure);
#endif
    }
}

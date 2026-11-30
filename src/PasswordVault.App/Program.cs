namespace PasswordVault.App;

internal static class Program
{
    public static AppSettings Settings = AppSettings.Load();

    [STAThread]
    private static void Main()
    {
        using var single = new Mutex(true, @"Local\PasswordVault.SingleInstance", out var first);
        if (!first)
        {
            MessageBox.Show("Password Vault is already running.", "Password Vault");
            return;
        }

        ApplicationConfiguration.Initialize();

        if (Settings.Provider is null)
        {
            using var setup = new StorageForm(Settings);
            if (setup.ShowDialog() != DialogResult.OK) return;
            Settings = setup.Result;
        }

        // Unlock → main window → (lock) → unlock again …
        while (true)
        {
            using var unlock = new UnlockForm(Settings);
            if (unlock.ShowDialog() != DialogResult.OK || unlock.Session is null) return;
            Settings = unlock.Settings;

            using var main = new MainForm(unlock.Session, unlock.OpenResult!, Settings);
            Application.Run(main);
            if (!main.LockRequested) return;
        }
    }
}

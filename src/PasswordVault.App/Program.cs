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


        // Unlock → main window → (lock) → unlock again …
        while (true)
        {
            using var unlock = new UnlockForm(Settings);
            if (unlock.ShowDialog() != DialogResult.OK || unlock.Session is null || unlock.Vault is null) return;

            using var main = new MainForm(unlock.Session, unlock.OpenResult!, Settings, unlock.Vault);
            Application.Run(main);
            if (!main.LockRequested) return;
        }
    }
}

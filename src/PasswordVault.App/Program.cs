namespace PasswordVault.App;

internal static class Program
{
    public static AppSettings Settings = AppSettings.Load();

    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();   // before any window, including the "already running" message

        using var single = new Mutex(true, @"Local\PasswordVault.SingleInstance", out var first);
        if (!first)
        {
            Dialogs.Info(null, "Password Vault is already running.");
            return;
        }


        // Unlock → main window → (lock) → unlock again …
        var autoPrompt = true;   // Windows Hello prompts at start-up and after an automatic lock, not after Lock / Switch vault
        while (true)
        {
            using var unlock = new UnlockForm(Settings, autoPrompt);
            if (unlock.ShowDialog() != DialogResult.OK || unlock.Session is null || unlock.Vault is null) return;

            using var main = new MainForm(unlock.Session, unlock.OpenResult!, Settings, unlock.Vault);
            Application.Run(main);
            if (!main.LockRequested) return;
            autoPrompt = main.LockedAutomatically;
        }
    }
}

namespace PasswordVault.Core.Storage;

/// <summary>One instruction; <see cref="Url"/> is shown as a link the user can open.</summary>
public sealed record SetupStep(string Text, string? Url = null, string? LinkText = null);

public sealed record SetupGuide(string Intro, IReadOnlyList<SetupStep> Steps, string? OtherDevices = null);

/// <summary>
/// Step-by-step instructions for connecting each storage provider, shared by the Windows and Android apps
/// so both always say the same thing. Wording avoids "click"/"tap" so it reads right on either.
/// </summary>
public static class SetupGuides
{
    /// <summary>Short notice shown where the user picks storage. The full text is the README's Disclaimer section.</summary>
    public const string Disclaimer =
        "Password Vault is provided as is, without warranty. GitHub, Dropbox and Google Drive are run by other companies " +
        "that the authors do not control. You are responsible for your master password, your storage accounts and your devices. " +
        "The authors are not liable for leaked, stolen or lost passwords or data.";

    public static readonly SetupGuide GitHub = new(
        "Takes about 3 minutes. You need a GitHub account.",
        [
            new("Create a new repository. Give it a name such as \"my-vault\", choose Private, and tick \"Add a README file\" (so the main branch exists).",
                "https://github.com/new", "Create repository"),
            new("Create a fine-grained access token: give it a name and an expiry date, under Repository access pick \"Only select repositories\" and choose the repository (or repositories) you will keep vaults in.",
                "https://github.com/settings/personal-access-tokens/new", "Create token"),
            new("Still on the token page, open Repository permissions → Contents and set it to \"Read and write\". Leave everything else as \"No access\". Generate the token and copy it (it starts with github_pat_ and is shown only once)."),
            new("Paste the token below and press \"Save account\". You choose the repository and file for each vault when you add the vault."),
        ],
        "Create a separate token for each device so you can revoke one without affecting the others.");

    public static readonly SetupGuide Dropbox = new(
        "Takes about 3 minutes. You need a Dropbox account. You create a small private Dropbox \"app\" that can only see its own folder.",
        [
            new("Open the Dropbox App Console and create an app: choose \"Scoped access\", then \"App folder\", and give it a unique name such as \"PasswordVault-yourname\".",
                "https://www.dropbox.com/developers/apps/create", "Open App Console"),
            new("In the app's Permissions tab, tick files.content.read and files.content.write, then press Submit at the bottom of the page. Do this BEFORE connecting: Dropbox only gives these permissions to connections made after they were submitted."),
            new("In the Settings tab, copy the App key and paste it below. (You do not need the App secret.)"),
            new("Press \"Connect Dropbox\", sign in, choose Allow, then copy the code Dropbox shows and paste it back here. The account is saved straight away."),
        ],
        "On your other devices use the same App key; each device signs in with its own Connect step.");

    public static readonly SetupGuide GoogleDrive = new(
        "Takes about 10 minutes. You need a Google account. You create your own private Google \"app\" that can only see files it created, not the rest of your Drive.",
        [
            new("In Google Cloud Console, create a new project (any name, e.g. \"Password Vault\").",
                "https://console.cloud.google.com/projectcreate", "Create project"),
            new("Enable the Google Drive API for that project.",
                "https://console.cloud.google.com/apis/library/drive.googleapis.com", "Open Drive API"),
            new("Set up the OAuth consent screen (Google Auth Platform): user type External, any app name, your email as the contact. Under Data access add the scope \".../auth/drive.file\".",
                "https://console.cloud.google.com/auth/overview", "Open consent screen"),
            new("Under Audience, press \"Publish app\" so it is \"In production\". Otherwise Google signs you out every 7 days. The drive.file scope does not need Google's review."),
            new("Under Clients, create a client with Application type \"Desktop app\". Copy its Client ID and Client secret into the fields below.",
                "https://console.cloud.google.com/auth/clients", "Open Clients"),
            new("Press \"Connect Google Drive\" and sign in. Google will warn \"Google hasn't verified this app\" – that is expected for your own app: choose Advanced → Go to (your app name), then Continue. The account is saved straight away."),
        ],
        "On your other devices use the same Client ID and Client secret; each device signs in with its own Connect step.");

    /// <summary>Shown when choosing where a vault lives on an account.</summary>
    public const string GitHubLocationHint =
        "Owner is the user or organisation that owns the repository. Keep several vaults in one repository by giving each its own file path (for example work.pwv and family.pwv). To open a vault made on another device, enter the same owner, repository, branch and path.";
    public const string DropboxLocationHint =
        "The path inside the app's Dropbox folder, for example /work.pwv. To open a vault made on another device, enter the same path.";
    public const string GoogleDriveLocationHint =
        "The file name in your Drive, for example work.pwv. To open a vault made on another device, enter the same name.";

    public static readonly SetupGuide LocalFile = new(
        "Nothing to set up. The vault is stored only on this device and is not synced.",
        [
            new("Back the vault file up yourself. If this device is lost and you have no copy, the vault is lost too."),
        ]);
}

# Security policy

Password Vault stores people's passwords, so security reports are taken seriously.

## Reporting a vulnerability

**Please do not open a public issue for security problems.** A public issue tells attackers about the problem before it is fixed.

Instead, report it privately through GitHub: open the repository's **Security** tab and choose **Report a vulnerability**. Only the maintainers can see the report.

Please include:

- what the problem is and what an attacker could do with it,
- the steps or code needed to reproduce it,
- the app (Windows / Android), version and storage provider involved, if relevant.

You should get a reply within 7 days. Once a fix is released, you are welcome to publish your findings and will be credited unless you prefer not to be.

## Scope

In scope: the vault format and cryptography, the sync and merge logic, quick unlock (Windows Hello / Android biometrics), how the apps store tokens and keys, and anything that could expose vault contents or credentials.

Out of scope: weaknesses in GitHub, Dropbox or Google Drive themselves, attacks that require malware already running as the user, and weak master passwords chosen by users.

## Supported versions

Only the latest version on the `main` branch receives security fixes.

## No warranty

Password Vault has not had an independent security audit and is provided without warranty – see the Disclaimer in the [README](README.md) and the [LICENSE](LICENSE).

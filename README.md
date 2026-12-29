# Decky Launcher

Installs, starts and updates [Decky Loader](https://github.com/SteamDeckHomebrew/decky-loader) on Windows 10 and 11.
Not made by the Decky team. Decky's Windows builds are experimental, and many plugins only work on Linux.

## Install

1. Download `DeckyLauncher.exe` from the [latest release](https://github.com/sireteanu/decky-launcher/releases/latest) and open it. It isn't signed, so SmartScreen may warn you: choose **More info**, then **Run anyway**.
2. Click **Install Decky**. Windows asks for admin approval to add the sign-in task. If you decline, a normal startup entry is used.
3. Click **Restart Steam** if asked. Decky is then in Big Picture's quick access menu.

## What it does

- Downloads the official `PluginLoader-win.exe` from Decky's GitHub releases and checks its size and SHA-256.
- Puts it in a `decky` folder inside your Steam folder and creates Steam's `.cef-enable-remote-debugging` file.
- Starts with Windows through a scheduled task, or a startup entry that needs no admin rights.
- Restarts Decky when it asks (exit code 42) or crashes, and applies updates started inside Decky.
- Asks before downloading a new version, then installs it when Steam is closed or Decky next starts.
- Lists installed plugins, adds plugins from a GitHub repo, and asks when one of those repos has a new version.
- Updates itself from this repo when you click **Update launcher**. It never checks for its own updates by itself.
- Goes back to the previous version if a new Decky or launcher doesn't start.

Decky runs with your normal rights, not as administrator. Steam's debugging switch lets programs on this PC control Steam's interface, which is how Decky works.

## Files

| What | Where |
|---|---|
| Decky | `decky` in your Steam folder |
| Plugins | `%USERPROFILE%\homebrew\plugins` |
| Launcher, settings, logs | `%LOCALAPPDATA%\DeckyLauncher` |

## Plugins from GitHub

A repo works if its latest release has a ready-built plugin zip, or if the built plugin (`plugin.json` and `dist/index.js`) is in the repo itself. Private repos aren't supported. Repos without releases count as updated when the version in `package.json` changes. Plugins installed from Decky's store are listed but not watched; add their repo to link them.

## Remove

Click **Uninstall Decky**, quit from the tray, then delete `%LOCALAPPDATA%\DeckyLauncher`. Plugins stay until you delete the `homebrew` folder.

## Build

Run `build.cmd`. It uses the compiler included with Windows. `tests/self-update.ps1` runs on Windows in GitHub Actions; the other tests run under Mono on Linux.

To release, raise both version numbers in `src/Program.cs`, add a section to `CHANGELOG.md`, and push to `main`.

## Credits

Decky Loader is made by [SteamDeckHomebrew](https://github.com/SteamDeckHomebrew/decky-loader). This launcher downloads their official builds and contains none of their code. Not affiliated with Valve.

# Lazy Codex Switcher

[简体中文](README.md)

A small Windows utility I built for my own use. Pick an account and get back to the same local Codex chats. **After the first sign-in, you can reuse the saved login. Codex briefly restarts when you switch accounts.**

This is a personal Windows preview for the Microsoft Store edition of Codex Desktop with ChatGPT sign-ins. The app interface is currently in Simplified Chinese.

[Download the Windows preview](https://github.com/lzy-coder/lazy-codex-switcher/releases) · [Report an issue](https://github.com/lzy-coder/lazy-codex-switcher/issues)

![Windows dashboard with sample accounts and quotas](docs/dashboard.png)

## Features

- Double-click a saved account to switch logins while retaining your local Codex chats, projects, and settings. The dashboard marks the active account.
- Refresh quotas, reset times, and subscription dates for all saved accounts. Reset times use your PC's local time. Subscription dates come from Codex's login cache. Check your billing page for current renewal or cancellation status.
- Move the selected account up or down. The order is saved automatically. You can remove any listed account. Removing an account clears its saved sign-in in the switcher while retaining the current Codex sign-in, local chats, and project files. You can sign in again to re-add it.
- Give each account a label, or run a local Codex CLI task in a chosen project folder. The selected account's Codex catalog supplies the models, reasoning levels, and speed modes. Choose Fast or Ultrafast when available, or inherit Codex settings. Tasks connect to the model over HTTPS.

## Get started

1. Open Codex Desktop from the Microsoft Store and sign in to your usual account. Quota and task features need the Codex CLI. The switcher looks for the CLI installed by the desktop app and for `codex.exe` on PATH.
2. Extract the Windows preview ZIP and run `LazyCodexSwitcher.exe`. Click **添加账号** (Add account), enter a label, and click **添加并打开** (Add and open). Complete the official sign-in in the Codex window that opens. If you close that window early, double-click the account you just added to resume sign-in.
3. Double-click an account or select it and click **切换并重开 Codex** (Switch and reopen Codex). Finish any active work first. If Codex stays in the background, use **File → Quit** or `Ctrl+Q`. The switcher only force-closes the instance after your confirmation.
4. Click **刷新全部配额** (Refresh all quotas) to view remaining usage, reset times, and any available subscription dates.
5. In the **下发任务** (Send task) prompt box, press Enter to send or Shift+Enter to insert a line break. After Codex replies, send a follow-up in the same window to continue with the same conversation context.
6. Minimize the main window to send it to the system tray. Click the double-arrow icon or open the desktop shortcut again to restore the window. Windows may put the icon under **Show hidden icons**. Right-click it to exit the switcher.

## Credentials and compatibility

The switcher uses Codex login caches stored locally for the Windows user. It encrypts the previous login's recovery copy with Windows DPAPI. The Codex login files in each account slot still use the client's file-based storage and contain sensitive credentials. If the switcher detects a launch failure after replacing the login file, it attempts to restore the previous login. Managed devices that require the system credential store, or future changes to Codex's local login format, can prevent switching in this preview.

## Build from source

On Windows, run from the repository root or double-click `build.cmd`.

```powershell
.\build.cmd
```

The output is `dist\LazyCodexSwitcher.exe`. The build uses the .NET Framework 4.x compiler on 64-bit Windows and has no NuGet dependencies. Preview builds are unsigned.

## Report a bug

I maintain this project for personal use. Bugs and suggestions are welcome in [GitHub Issues](https://github.com/lzy-coder/lazy-codex-switcher/issues). Include your Windows version, Codex version, steps to reproduce, and any visible error. Redact email addresses, account identifiers, and local paths from screenshots. Keep `auth.json`, credential backups, verification codes, and chat contents private.

An independent community project maintained by its author.

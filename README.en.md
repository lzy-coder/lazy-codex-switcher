# Lazy Codex Switcher

[简体中文](README.md)

A small Windows utility I built for my own use. Pick an account and get back to the same local Codex chats. **After the first sign-in, you can reuse the saved login. Codex briefly restarts when you switch accounts.**

This is a personal Windows preview for the Microsoft Store edition of Codex Desktop with ChatGPT sign-ins. The app interface is currently in Simplified Chinese.

[Download the Windows preview](https://github.com/lzy-coder/lazy-codex-switcher/releases) · [Report an issue](https://github.com/lzy-coder/lazy-codex-switcher/issues)

![Windows dashboard with sample accounts and quotas](docs/dashboard.png)

## Features

- Double-click a saved account to switch logins while retaining your local Codex chats, projects, and settings. The dashboard marks the active account.
- Refresh quotas, reset times, and subscription dates for all saved accounts. Reset times use your PC's local time. Subscription dates come from Codex's login cache. Check your billing page for current renewal or cancellation status.
- Minimize to the system tray and right-click the icon to check quotas, switch accounts, or adjust refresh and notification settings. A check mark identifies the current account. Hover over another account to see its reset time.
- If a login expires, select **重新登录** (Sign in again) and use the same account and workspace in the browser. The switcher checks the previous identity and keeps your label and position. Updating the active login briefly restarts Codex.
- Move the selected account up or down. The order is saved automatically. You can remove any listed account. Removing an account clears its saved sign-in in the switcher while retaining the current Codex sign-in, local chats, and project files. You can sign in again to re-add it.
- Give each account a label, or run a local Codex CLI task in a chosen project folder. The selected account's Codex catalog supplies the models, reasoning levels, and speed modes. Choose Fast or Ultrafast when available, or inherit Codex settings. Tasks connect to the model over HTTPS.

## Get started

1. Open Codex Desktop from the Microsoft Store and sign in to your usual account. Quota and task features need the Codex CLI. The switcher looks for the CLI installed by the desktop app and for `codex.exe` on PATH.
2. Extract the Windows preview ZIP and run `LazyCodexSwitcher.exe`. Click **添加账号** (Add account), enter a label, and click **添加并打开** (Add and open). Complete the official sign-in in the Codex window that opens. If you close that window early, double-click the account you just added to resume sign-in.
3. Double-click an account or select it and click **切换并重开 Codex** (Switch and reopen Codex). Finish any active work first. If Codex stays in the background, use **File → Quit** or `Ctrl+Q`. The switcher only force-closes the instance after your confirmation.
4. Quotas refresh at startup and every 10 minutes by default. When any main quota window drops to 10% or less, the dashboard highlights it in orange. When minimized, the switcher requests a Windows notification. Each account gets one alert per run until its quota recovers. Adjust both values in **配额设置** (Quota settings). Enter 0 to turn either feature off. **刷新全部配额** refreshes manually.
5. In **下发任务** (Send task), press Enter to send or Shift+Enter for a line break. Send follow-ups in the same window. Click **运行日志** (Run log) to view progress, warnings, and usage. Click **返回对话** (Back to chat) to see the replies.
6. Click the tray icon or reopen the desktop shortcut to restore the window. Windows may put the icon under **Show hidden icons**. Save your work before picking another account from the tray menu. Switching starts immediately. Choose **退出切换器** to quit and stop background refreshes.

## Credentials and compatibility

Quit the old switcher before replacing its executable. Accounts and preferences stay on your PC. The switcher uses Windows DPAPI for the current Windows user to protect recovery copies and new backups it creates. To protect existing plaintext copies and sign-ins added through a separate Codex window, close those windows, wait for queries and tasks to finish, and click **加密备用登录** (Encrypt saved logins). Earlier versions cannot read encrypted copies.

Codex manages the active desktop login. The CLI temporarily needs a readable `auth.json` for quota checks, model discovery, and tasks. The switcher re-encrypts protected copies when the last operation finishes. A forced shutdown or power loss can leave temporary files behind. Run **加密备用登录** again to protect saved copies. Keep `%LOCALAPPDATA%\CodexAccountSwitcher` private.

If the switcher detects a launch failure after replacing the login file, it attempts to restore the previous login. Managed devices that require the system credential store, or future changes to Codex's local login format, can prevent switching in this preview.

## Build from source

On Windows, run from the repository root or double-click `build.cmd`.

```powershell
.\build.cmd
```

The output is `dist\LazyCodexSwitcher.exe`. The build uses the .NET Framework 4.x compiler on 64-bit Windows and has no NuGet dependencies. Preview builds are unsigned.

Run `.\tests\run.ps1` from the repository root in an interactive Windows session for offline checks. The tests use temporary profiles and a mock CLI to exercise login protection, rollback, quota alerts, tray behavior, and follow-up messages. The script prints the temporary directory where test files are retained.

## Report a bug

I maintain this project for personal use. Bugs and suggestions are welcome in [GitHub Issues](https://github.com/lzy-coder/lazy-codex-switcher/issues). Include your Windows version, Codex version, steps to reproduce, and any visible error. Redact email addresses, account identifiers, and local paths from screenshots. Keep `auth.json`, credential backups, verification codes, and chat contents private.

An independent community project maintained by its author.

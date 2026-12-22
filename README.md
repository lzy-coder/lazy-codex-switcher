# 懒人版 Codex 切换器

[English](README.en.md)

给自己做的 Windows 小工具。点选账号，在原来的 Codex 本地会话里接着做。**首次登录后可以复用登录，换号时 Codex 会短暂重开。**

目前是 Windows 预览版，由个人维护。适用于 Microsoft Store 版 Codex 桌面端和 ChatGPT 登录方式。

[下载 Windows 预览版](https://github.com/lzy-coder/lazy-codex-switcher/releases) · [反馈问题](https://github.com/lzy-coder/lazy-codex-switcher/issues)

![Windows 面板，使用虚构账号和配额](docs/dashboard.png)

## 能做什么

- 双击已保存的账号切换登录，继续使用原有的 Codex 本地会话、项目和设置。面板标出当前账号。
- 一次刷新多个账号的剩余配额、重置时间和订阅有效期。重置时间以电脑本地时间显示。订阅有效期来自 Codex 登录缓存，最新续订或取消状态请在账单页核对。
- 选中账号后可上移或下移，顺序会自动保存。列表里的账号都可以移除。移除会清除切换器保存的登录，保留 Codex 当前登录、本地会话和项目文件。重新添加时需要登录。
- 给账号设置备注，或在指定项目目录用所选账号下发本地 Codex CLI 任务。模型、推理强度和速度模式按该账号的 Codex 模型目录显示。支持时可选 Fast 或 Ultrafast，也可以沿用 Codex 设置。任务通过 HTTPS 连接模型。

## 开始使用

1. 安装并打开 Microsoft Store 版 Codex 桌面端，登录你平时用的账号。配额查询和任务入口需要 Codex CLI。切换器会查找桌面端安装的 CLI，也支持 PATH 上的 `codex.exe`。
2. 解压 Windows 预览包，打开 `LazyCodexSwitcher.exe`。点「添加账号」，填入备用账号备注后点「添加并打开」，在打开的 Codex 窗口完成一次官方登录。如果中途关掉登录窗口，双击未登录的账号即可继续。
3. 双击目标账号，或选中后点「切换并重开 Codex」。如果正在跑任务，先等任务结束。若 Codex 仍在后台，优先使用「文件 → 退出」或 `Ctrl+Q`。只有确认后，切换器才会强制结束该实例。
4. 点「刷新全部配额」查看每个账号的额度、重置时间及可用的订阅日期。
5. 在「下发任务」的输入框中按 Enter 发送，按 Shift+Enter 换行。等 Codex 回复后，可在同一窗口继续追问，沿用这次任务的会话和上文。
6. 点击主窗口的最小化按钮可将切换器收进系统托盘。单击右下角的双箭头图标，或再次打开桌面快捷方式即可恢复窗口。图标可能在「显示隐藏的图标」中。右键图标可退出切换器。

## 凭据与兼容性

切换使用 Windows 用户本地的 Codex 登录缓存。切换器用 Windows DPAPI 加密上一登录的恢复副本。各账号槽位的 Codex 登录文件仍沿用客户端的文件存储方式，含有敏感凭据。检测到替换后启动失败时，切换器会尝试恢复切换前的登录。托管设备若要求系统凭据库，或 Codex 更新了本地登录格式，当前预览版可能无法切换。

## 从源码构建

在 Windows 上，从仓库根目录运行以下命令，或双击 `build.cmd`。

```powershell
.\build.cmd
```

输出为 `dist\LazyCodexSwitcher.exe`，使用 64 位 Windows 上的 .NET Framework 4.x 编译器，无需 NuGet 依赖。预览构建未签名。

## 反馈 Bug

这是个人自用项目，欢迎在 [GitHub Issues](https://github.com/lzy-coder/lazy-codex-switcher/issues) 提 Bug 或建议。写上 Windows 版本、Codex 版本、复现步骤和看到的报错就行。截图请先打码，尤其是邮箱、账号标识和本地路径。请勿上传 `auth.json`、凭据备份、验证码或会话内容。

这是独立的社区工具，由项目作者自行维护。

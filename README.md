# ProxyDock

**在 Windows 上为不同应用选择代理，保留其他应用的启动方式。**

**[下载 Windows 版 ProxyDock.exe](https://github.com/volit10nzzzz/ProxyDock/releases/latest/download/ProxyDock.exe)** · [完整 ZIP 包](https://github.com/volit10nzzzz/ProxyDock/releases/latest/download/ProxyDock-windows.zip) · [SHA-256 校验值](https://github.com/volit10nzzzz/ProxyDock/releases/latest/download/SHA256SUMS.txt) · [版本说明](https://github.com/volit10nzzzz/ProxyDock/releases/latest)

简体中文 · [English](README.en.md) · [从源码运行](#从源码运行) · [安装桌面入口](#安装升级与移除) · [停止与恢复](#停止与恢复) · [实测与排障](docs/verification.md) · [MIT](LICENSE)

ProxyDock 会列出本机发现的代理。你可以让浏览器跟随 Clash，让开发工具使用固定代理，游戏照常从加速器启动。保存分配后，双击专属快捷方式就能沿用设置。普通分配只在启动时传递设置，系统代理、路由和 DNS 保持原样。

**使用 ChatGPT 时，先点「代理启动」。** 这个入口会等待 Clash 就绪，日常使用无需管理员确认。想继续用 ChatGPT 原图标时，可以单独配置[长期域名代理](docs/chatgpt.md)。如果连接 Mac 卡在「初始化安全连接」，点「查记录」查看最近的握手结果，再参考[排障指南](docs/verification.md)。

## 下载后直接使用

需要 Windows 10 或 11 桌面环境和 .NET Framework 4.8 或更高版本。

- **只想直接运行**　下载 `ProxyDock.exe`，存到准备长期保留的文件夹，双击打开管理器。无需安装或编译。以后若要使用应用专属快捷方式，请保留 EXE 的位置。
- **需要桌面入口或离线说明**　下载 `ProxyDock-windows.zip`，完整解压后打开 `dist\ProxyDock.exe`。包内附使用说明、MIT 许可证和可选的 `install.ps1`。创建入口见[安装步骤](#安装升级与移除)。

<details>
<summary>如何核对下载文件</summary>

发布的 EXE 未签名。请确认下载来自本项目的 GitHub Release。在下载目录打开 PowerShell，把下面命令的输出与同一版本 `SHA256SUMS.txt` 中对应文件的值逐位对比。校验值不一致时请勿运行。下载 ZIP 的用户可把文件名替换成 `ProxyDock-windows.zip`。

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath .\ProxyDock.exe
```

</details>

## 从源码运行

如果希望自己构建，下载并解压源码，或克隆仓库。在仓库根目录打开普通 PowerShell 窗口，依次执行下面两行。

```powershell
.\build.ps1
.\dist\ProxyDock.exe
```

也可以双击 [build.cmd](build.cmd)，成功后打开 `dist\ProxyDock.exe`。构建使用 Windows 自带的 C# 编译器和 WPF，无需联网、安装额外 SDK 或授予管理员权限。生成的单文件 EXE 可直接打开管理器。

## 给第一个应用分配代理

![ProxyDock 主窗口。左侧选择代理入口，右侧为应用保存分配。截图使用演示数据。](docs/preview.png)

1. **选入口。** 打开已有的代理软件，按 **F5** 刷新。使用 Clash 时可在应用旁选择「自动跟随 Clash」，每次启动都会重新检查推荐入口。想固定地址时，在左侧选中入口并点「分配应用」。列表里没有时可点「添加代理」，例如填入 `http://127.0.0.1:7890`，端口以本机设置为准。
2. **保存并重新启动应用。** 选择常用应用、正在运行的窗口或本地 EXE，点「保存分配」。保存工作并完全退出目标应用，包括托盘中的旧实例，再从 ProxyDock 点「启动」。之后可用 **••• → 创建桌面快捷方式**。
3. **验证实际操作。** 在目标应用里打开需要的网站或执行一次新任务。「监听中」只说明有进程占用端口，「已连代理」只表示观察到连接。若操作失败，按[入口、转发、应用三个环节排查](docs/verification.md)。

| 想要的效果 | 建议设置 | 需要留意 |
| --- | --- | --- |
| 浏览器或部分 Electron 应用使用代理 | 浏览器参数 + 环境变量 | 已打开的单实例程序可能忽略新参数 |
| 终端和开发工具使用代理 | 仅环境变量 | 子进程通常继承，具体取决于工具是否读取这些变量 |
| 游戏、加速器维持原来的启动方式 | 继续使用原图标 | 「沿用原设置」也会保留系统和应用原有的代理设置 |

ProxyDock 不提供节点或订阅。目标应用可以忽略启动参数，独立服务、扩展或 UDP 流量也可能走其他路径。查看[代理发现范围、协议与应用设置](docs/apps.md)。

## 可选功能 · 从 Windows 连接 Mac

**日常连接。** 在对局外点「代理启动」。如果 Clash Verge 尚未运行，ProxyDock 会尝试从标准安装目录启动它。新开的商店版 ChatGPT 会收到代理参数，已有进程和任务会保留。随后在 ChatGPT 的「控制其他设备」里选择已配对的 Mac。

**长期域名代理。** [单独配置 Windows 和 Clash](docs/chatgpt.md)后，使用系统解析的受支持域名也能从原图标走 Clash。首次配置需要管理员确认，会影响同机浏览器等程序。Clash 关闭时这些域名可能无法访问。已启用这套配置时，无需使用下面的临时增强。

**临时增强的兼容性。** 需要 64 位 Windows、已运行的 Clash Verge 服务、mihomo **v1.19.33**、规则模式和符合条件的本机混合端口。原有虚拟网卡（TUN）须关闭，局域网访问和流量嗅探也须关闭。更多限制见[完整检查条件](docs/remote.md#支持条件与恢复)。检查不通过时仍可使用普通分配。

**安排在对局外操作。** 自动换址会为核验过的 `chatgpt.com` 地址临时添加单地址路由。其他应用若访问相同 IP，也可能受影响。开启和恢复时可能刷新 DNS 缓存，程序不会替换 DNS 服务器、改写 hosts 或切换节点。检测到部分游戏或前台全屏时，快速入口会跳过增强，运行中的增强会暂停新增地址。检测范围有限。

1. 让已授权的 Mac 保持唤醒并运行 ChatGPT。Windows 上先选好 Clash 节点，需要同时使用加速器时先开启加速。
2. 需要临时路由时，先点 **代理启动**，再选 **远程增强 → 按需持续 → 只读检查**。检查会解析域名并经代理验证目标证书，暂时不改动路由。每次新开自动换址时，请核对 Windows 管理员提示中的程序和路径，再决定是否允许。
3. 本机显示「运行中」后，在 ChatGPT 的「控制其他设备」里选择 Mac，打开 **Mac 上的项目对话**，发出新请求，例如「只读执行 `uname -s`，只返回系统名」。收到 `Darwin` 后再核对项目与版本。以前的对话内容和首页的握手记录只能提供线索。

<details>
<summary>查看远程增强面板和首页状态说明</summary>

![远程增强面板。图中为模拟数据，增强尚未开启。](docs/remote.png)

| 首页状态 | 能确认什么 |
| --- | --- |
| 本机代理连接 | ChatGPT 桌面与随附 Codex 后台进程连到推荐入口的 TCP 连接数，空闲时可能为零 |
| 域名代理 | 已发现专用网卡和 Clash 入口。分别显示到专用网段 443 端口的已建立与尝试中连接，不能单独证明 Windows 策略、上游出口或 Mac 状态 |
| 远程增强 | Windows 上本次临时路由的检查结果 |
| 最近远端握手 | 「查记录」按日志中的事件时间查看近 15 分钟的远端连接标记。临时增强的自动观测从本次启动算起。两者都不会向远端发送任务 |

</details>

**旧版临时增强实测。** 在 1.4.1 约 20 分钟的观察中，UU 正在加速，游戏未进入对局。Windows 连上 Mac 后，两次只读请求都收到新回复，期间未观察到该设备重连。另行采样发现，DNS 换址后最长约 103 秒未覆盖全部解析地址。已有连接仍在，新连接可能需要等待。[查看采样方法、结果和未测项](docs/verification.md#一次远程连接实测)。

### 停止与恢复

- **继续在后台运行**　持续增强就绪后，点面板右上角的 × 收起面板，主窗口的 × 会将程序最小化到任务栏。启动尚未完成或正在使用限时模式时，关窗会请求取消或停止。
- **结束增强**　在对局外点 **查看连接 → 立即停止**，等到「已恢复」再退出。退出 ChatGPT 也可能提前结束增强。
- **恢复待核对**　请保持 Clash 和 ProxyDock 运行，点「核对并尝试恢复」，按[恢复步骤](docs/remote.md#看到无法确认已恢复)检查。重新启动程序会丢失本次恢复依据。

## 安装、升级与移除

要在桌面创建 ProxyDock 入口，在完整 ZIP 解压后的目录或构建完成的源码目录中找到 `install.ps1`，在同一目录打开 PowerShell，**任选一条** 执行。再次执行另一条可以切换桌面入口的行为。

| 双击桌面图标时 | PowerShell 命令 |
| --- | --- |
| 只打开管理器 | `.\install.ps1 -SideBySide` |
| 等待 Clash，启动或复用 ChatGPT，不申请临时路由 | `.\install.ps1 -SideBySide -ChatGPT` |
| 启动或复用 ChatGPT，并自动检查和申请持续增强 | `.\install.ps1 -SideBySide -Codex` |

安装目录为 `%LOCALAPPDATA%\Programs\ProxyDock`，仅为当前用户创建快捷方式，不设置开机自启。升级前先停止增强并确认恢复。并排安装会保留旧程序，移除旧版前请先用新版重新创建各应用的专属快捷方式。[查看升级与回退步骤](docs/apps.md#升级与回退)。

移除单条分配可用 **••• → 移除已保存的分配**。若另装了域名代理，要先按[撤销说明](docs/chatgpt.md#撤销)移除配套策略。卸载前确认增强已恢复并退出程序，再删除相关快捷方式和安装目录。若不保留配置，也可删除 `%LOCALAPPDATA%\ProxyDock`。

## 隐私、反馈与贡献

保存分配后，应用名称、路径、代理地址等会以明文存入 `%LOCALAPPDATA%\ProxyDock\settings.json`。程序没有遥测，不保存账号密码或请求正文。远端握手提示可在手动开启前关闭。连接测试会访问选定的代理或站点，系统和代理软件可能自行记录连接。[了解各项检查会访问什么](docs/verification.md#代码验证的范围)。

报告问题时，请写明版本、所选模式、复现步骤、预期和实际现象。请先遮住用户名、地址、设备名和项目路径，勿上传订阅、凭据、完整日志或配置文件。想参与开发，可以先看[工作原理与源码索引](docs/design.md)。提交改动前可运行 `.\build.ps1 -Test`，并按[测试说明](docs/verification.md)标记尚未实测的场景。

## 许可证

[MIT License](LICENSE) · Copyright (c) 2026 volit10nzzzz

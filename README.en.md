# ProxyDock

**Choose a proxy for each Windows app and keep your usual shortcuts for everything else.**

**[Download ProxyDock.exe for Windows](https://github.com/volit10nzzzz/ProxyDock/releases/latest/download/ProxyDock.exe)** · [ZIP package](https://github.com/volit10nzzzz/ProxyDock/releases/latest/download/ProxyDock-windows.zip) · [SHA-256 checksums](https://github.com/volit10nzzzz/ProxyDock/releases/latest/download/SHA256SUMS.txt) · [Release notes](https://github.com/volit10nzzzz/ProxyDock/releases/latest)

[简体中文](README.md) · English · [Build and run](#build-and-run) · [Desktop shortcut](#optional-desktop-shortcut) · [Stop and recover](#stop-and-recover) · [MIT](LICENSE)

ProxyDock finds existing proxies on your PC. You can launch a browser through Clash, use a fixed proxy for a development tool, and still open a game through its usual launcher. Ordinary app assignments pass settings to the new process. They leave the Windows proxy, routes and DNS settings alone.

For ChatGPT, try **代理启动** first. It waits for Clash and needs no administrator approval. If a Mac connection stalls, use **查记录** to check the last 15 minutes of local handshake events. See [ChatGPT and Codex options](#optional-remote-mode-for-chatgpt-and-codex) for separate domain routing and temporary routes.

## Run the download

Use a Windows 10 or 11 desktop with .NET Framework 4.8 or newer.

- **Single EXE** — Save `ProxyDock.exe` in a folder you plan to keep and double-click it to open the manager. No installation or compilation is required. App shortcuts depend on the location of this executable.
- **ZIP package** — Extract the whole archive and open `dist\ProxyDock.exe`. It includes a quick start guide, the MIT license and the optional `install.ps1` script for the [desktop shortcut](#optional-desktop-shortcut).

<details>
<summary>Verify your download</summary>

The EXE is unsigned. Use this project's GitHub Releases page. Run the following command in the download folder and compare the result with the matching entry in `SHA256SUMS.txt` from the same release. For the ZIP, substitute `ProxyDock-windows.zip`. If the hashes differ, do not run the file.

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath .\ProxyDock.exe
```

</details>

## Build and run

To build from source, download and extract the source archive or clone the repository. Open a regular PowerShell window in the repository root.

```powershell
.\build.ps1
.\dist\ProxyDock.exe
```

You can also double-click [build.cmd](build.cmd), then open `dist\ProxyDock.exe`. The offline build uses the C# compiler and WPF included with Windows. It needs no extra SDK or administrator privileges.

## Assign a proxy

![ProxyDock showing proxy endpoints on the left and application assignments on the right. All screenshot data is synthetic.](docs/preview.png)

The interface is in Chinese. The labels below match the controls in the app.

1. Open your proxy client and press **F5** in ProxyDock. Choose **自动跟随 Clash** to check the recommended local endpoint at each launch. For a fixed endpoint, select it on the left and click **分配应用**. Use **添加代理** to enter a missing address, such as `http://127.0.0.1:7890`. Use the port shown in your client.
2. Choose an app and click **保存分配**. Save your work and quit the app completely, including any tray instance. Click **启动** to reopen it. For future launches, choose **••• → 创建桌面快捷方式**.
3. Try the action you actually need in the app. A listening port or an established TCP connection alone cannot confirm that a specific request used the proxy.

Use browser arguments plus environment variables for compatible Chromium apps, or environment variables alone for command-line tools. Apps can ignore these settings. Extensions, separate services and UDP traffic can take other paths. To return to the previous behavior, quit the app and open it from its original icon. ProxyDock does not supply proxy servers or subscriptions.

## Optional remote mode for ChatGPT and Codex

**Daily use.** Outside a match, choose **代理启动**. ProxyDock can start Clash Verge from its standard installation folder. It waits for the local proxy before starting the Microsoft Store version of ChatGPT. A running instance retains its startup arguments and tasks. Select your paired Mac in ChatGPT under **Control other devices**.

**Optional domain routing.** The [Windows and Clash setup guide](docs/chatgpt.md) covers the original ChatGPT shortcut and other apps that use Windows DNS for the selected domains. Setup requires administrator approval and also affects browsers. These domains may be unreachable while Clash is off. Skip temporary routes when this setup is active. Remove the Windows policy before uninstalling its Clash extension.

**Temporary remote mode** requires 64-bit Windows, the running Clash Verge service, mihomo **v1.19.33** in rule mode, a matching loopback mixed port and a compatible, initially disabled virtual adapter (TUN). LAN access and traffic sniffing must be off. See the [full requirements in Chinese](docs/remote.md#支持条件与恢复).

**Start and stop outside a game.** Automatic mode adds temporary routes for verified `chatgpt.com` IPs. Other apps using the same IPs can be affected. Setup and recovery may flush the DNS cache. ProxyDock leaves DNS servers, the hosts file and node selection unchanged. It can detect some games and full-screen apps, skip startup or pause new routes. Detection has limits.

1. Keep the authorized Mac awake with ChatGPT running. On Windows, select the Clash node and start your game accelerator if needed.
2. Click **代理启动**, then choose **远程增强 → 按需持续 → 只读检查** for a temporary route. This resolves the domain and checks certificates through the proxy. Each new automatic route session asks for Windows administrator approval. Verify the program and path.
3. Once the local route is ready, select the Mac in ChatGPT and open a conversation in its project. Ask it to run `uname -s`. Look for a fresh `Darwin` response and verify the project before working. Existing messages can be cached.

**Temporary mode in 1.4.1.** With UU acceleration active outside a match, two new read-only requests returned from a Mac. No reconnect was observed over roughly 20 minutes after initialization. Separate sampling found gaps of up to about 103 seconds before routes covered all resolved addresses. The existing connection survived. New connections may have to wait. This run did not test active gameplay, forced reconnects or overnight use. [Details in Chinese](docs/verification.md#一次远程连接实测).

### Stop and recover

- **Keep it running.** Once continuous mode is ready, × hides its panel or minimizes the main window. Closing during startup or a timed session requests cancellation or shutdown.
- **End a session.** Outside a game, choose **查看连接 → 立即停止**. Wait for **已恢复** before exiting. Quitting ChatGPT can also end the session early.
- **Recovery unconfirmed.** Keep Clash and ProxyDock open and use **核对并尝试恢复**. Restarting the app loses the in-memory recovery data. See the [recovery guide in Chinese](docs/remote.md#看到无法确认已恢复).

## Optional desktop shortcut

Open PowerShell in the extracted ZIP folder or the built source tree, next to `install.ps1`. Run **one** command. To change the shortcut later, rerun the installer with your preferred option.

| Double-click behavior | PowerShell |
| --- | --- |
| Open the manager only | `.\install.ps1 -SideBySide` |
| Wait for Clash and launch or reuse ChatGPT without requesting temporary routes | `.\install.ps1 -SideBySide -ChatGPT` |
| Start or reuse ChatGPT and request continuous mode after checks | `.\install.ps1 -SideBySide -Codex` |

Installation is per user under `%LOCALAPPDATA%\Programs\ProxyDock`, with no automatic startup. Stop remote mode and verify recovery before upgrading or uninstalling. Side-by-side installation preserves older builds. Recreate per-app shortcuts with the new executable before deleting the old one. To uninstall, exit ProxyDock, remove its shortcuts and installation directory, and optionally remove the settings directory.

## Privacy and contributions

Saved assignments include names, paths and proxy addresses in plain text at `%LOCALAPPDATA%\ProxyDock\settings.json`. ProxyDock has no telemetry and does not store passwords or request bodies. The optional remote status indicator reads recent local ChatGPT connection markers. Network checks can be visible in system, proxy or destination logs.

When reporting an issue, include versions, mode, steps, expected behavior and the actual result. Redact names, paths and addresses. Keep credentials, subscriptions, configuration files and raw logs private.

Run `.\build.ps1 -Test` before submitting a change. Note which real-world scenarios remain untested. Further documentation is in Chinese, including [app assignments](docs/apps.md), [implementation](docs/design.md) and [testing and troubleshooting](docs/verification.md).

## License

[MIT License](LICENSE) · Copyright (c) 2026 volit10nzzzz

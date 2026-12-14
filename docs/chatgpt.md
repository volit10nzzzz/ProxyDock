# ChatGPT 长期域名代理

先保持 Clash Verge 在规则模式运行。原图标启动的 ChatGPT 使用 Windows 解析下表域名时，也能走本机 Clash。日常双击安装了 `-ChatGPT` 的 ProxyDock，或点击首页 **代理启动**，会先检查 Clash。未运行时尝试从 Program Files 的标准安装位置启动。已有 ChatGPT 不会被强制重启。

**这是一套单独配置的本机扩展。** 只安装 ProxyDock 不会自动写入 Clash 或 Windows 策略。下列设置适用于已核验的 Windows 商店版 ChatGPT、Clash Verge Rev 2.5.10 和 mihomo v1.19.33。Windows 策略影响这台机器上所有使用系统 DNS 的程序，包括浏览器和其他用户。Clash 停止时这些域名可能无法访问。请在退出游戏后维护配置。

| 范围 | 处理方式 |
| --- | --- |
| `chatgpt.com`、`openai.com`、`oaistatic.com`、`oaiusercontent.com`、`oaistatsig.com` | 根域名及所有子域名，包括聊天、实时更新、登录、文件和 Codex 连接 |
| `cdn.openaimerge.com` | 仅该主机 |
| 商店包的 ChatGPT、随附 codex 和代码模式进程 | 已进入 Clash 且识别出进程路径和公网主机名的流量优先交给 ChatGPT 组 |
| 游戏和加速器 | 不添加游戏进程规则，不改默认路由、物理网卡 DNS、系统代理开关或 hosts。Steam 若已通过系统代理连入 Clash，退出 Clash 仍可能导致掉线 |

域名依据 [OpenAI 网络说明](https://help.openai.com/en/articles/9247338-network-recommendations-for-chatgpt-errors-on-web-and-apps) 选择。共享的第三方登录、统计或验证服务不做全机域名接管。应用自行使用的加密 DNS、直连 IP、语音 UDP、子进程自行建立的连接和另一台设备的流量可能超出范围。代理节点仍由用户选择。

## 工作方式

1. Windows [名称解析策略](https://learn.microsoft.com/en-us/powershell/module/dnsclient/add-dnsclientnrptrule) 只把表内的 11 个精确或后缀命名空间交给专用网卡自带的 `198.19.235.2:53`。原有 Tailscale 和其他无关规则保留。
2. Clash 原有的本机 `127.0.0.1:1053` 解析器保留。只有表内名称会得到专用 IPv4 地址，不返回可直拨的公网 IPv6 地址。参考 [mihomo DNS](https://wiki.metacubex.one/config/dns/) 和[内核专用 DNS 地址](https://github.com/MetaCubeX/mihomo/blob/v1.19.33/listener/sing_tun/server.go#L287-L298)。
3. [扩展脚本](../config/ChatGPT.js) 配置一张仅覆盖 `198.19.235.0/24` 的专用虚拟网卡 `PD-ChatGPT`。全局 TUN 开关保持关闭，不自动安装其他路由，也不设为系统 DNS。内核把专用地址还原成域名，再按[分流规则](https://wiki.metacubex.one/config/rules/)交给 ChatGPT 组。指定组缺失或直接列出 DIRECT 时，扩展改为拒绝上述目标。切换订阅、代理组或关闭规则模式后应重新核验实际出口。
4. 首页分别统计连到本机混合端口和专用地址的连接。**查记录** 只读近 15 分钟的远端状态标记。启动时不主动唤醒 Mac，也不自动提交任务。
5. 安装脚本还为同一段专用地址添加一条[低优先级备用路由](https://learn.microsoft.com/en-us/powershell/module/nettcpip/new-netroute)，仅指向本机回环口。Clash 专用网卡在线时由它优先接收。退出 Clash 后，这段地址留在本机，防止专用 DNS 请求误走普通网关。不会接管其他网段。

## 检查

在源码目录运行 `node tests/ChatGPT.test.js` 可离线验证扩展。Windows 策略脚本默认只检查状态，未安装时会明确提示。已安装时还会核对本地端口的进程、专用路由、解析结果和有效策略。

```powershell
.\tools\ChatGPT-Dns.ps1 -Action Check
Get-NetRoute -InterfaceAlias PD-ChatGPT -AddressFamily IPv4
[System.Net.Dns]::GetHostAddresses('chatgpt.com')
```

确认只出现专用网段后，再用不带显式 HTTP 代理的 HTTPS 请求验证证书，并在 Clash 的连接记录核对入口和实际节点。空闲时连接数为零是可能的。最终用 **控制其他设备** 选择 Mac，核对新产生的远端初始化记录。

## 首次配置

在对局外，确认本机未占用该网段和专用网卡名称，原订阅已有可用的 ChatGPT 组及回环 1053 解析器。先备份[全局扩展脚本](https://www.clashverge.dev/guide/extend.html)。仅在原脚本为空模板时使用本项目版本，已有其他逻辑时先合并并重新测试。扩展生效后，核对网卡只有预期路由、原有出口未变，向 `198.19.235.2` 查询并通过合成地址验证 TLS。若还返回旧网段，应在不影响现有连接时清理 Clash 自身的旧合成地址映射。

最后以管理员身份运行 `.\tools\ChatGPT-Dns.ps1 -Action Install`。该脚本添加上述备用路由和一条带唯一标记的名称解析规则，检查失败时尝试撤回本次新增内容。不会清空系统 DNS 缓存。日常不需要重复运行。若使用了专用网卡，不再叠加临时自动换址。

## 撤销

1. 退出游戏，保持 Clash 运行。在源码目录以管理员身份运行 `.\tools\ChatGPT-Dns.ps1 -Action Remove`。它只移除名称、说明、全部命名空间和服务器都匹配的那条规则，以及专用网段、回环口、网关、协议和跃点数都匹配的备用路由。
2. 确认 `-Action Check` 报告本地规则已移除。若 Clash 全局脚本仍是安装时版本，可在扩展编辑器里恢复安装前备份 `Script.before.js`。若有后续修改，请保留其他改动，只撤销该扩展的部分。
3. 在对局外重载配置并确认 `PD-ChatGPT` 已消失。若要回退桌面入口，旧快捷方式保存在并排安装目录的 `ProxyDock-previous.lnk`。

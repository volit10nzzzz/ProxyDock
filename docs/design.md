# 设计与边界

用户先确认本机有哪些代理，再给每个应用选择一个出口，保存并从管理器或它创建的快捷方式启动。关闭窗口后，已启动的应用保留启动时的设置。重新选择出口时不改写运行中进程。

|环节|输入与输出|边界|
|---|---|---|
|发现|Windows 当前用户的手动代理、WinHTTP 静态代理、进程及用户和系统环境、Clash 本地端口、手动地址 → 去重后的候选地址|不执行 PAC，不取订阅、节点、令牌，不扫描端口段|
|推荐|本机监听表、已知代理进程与当前端口 → 推荐项或等待|只选能关联到 Clash 系列进程的本机 HTTP 或混合代理。未找到时暂停推荐启动，不自动选远端地址|
|分配|应用路径、传递方式、推荐或固定地址 → 当前用户的本地文件|配置不进入仓库。首次打开不写配置，保存后才供快捷方式使用|
|启动|重新发现、校验、生成本次进程的启动参数与环境 → 启动回执|只运行用户选择的本地可执行文件。无注入、驱动或系统代理修改。对单实例应用检查已运行状态|
|验证|监听状态、协议验证、进程连接观察 → 分层结果|监听、代理应答、目标应用曾连接到代理、实际业务成功分别判断。没有抓包和内容日志|
|快捷入口|`--chatgpt` 等待 Clash 并启动或复用 ChatGPT。`--codex` 还会在条件允许时申请临时增强|两种入口都检查前台保护状态，不从命令行接收任意目标或代理地址。已开启的会话复用原控制面板|
|远程增强|只读检查、确认、按需持续或限时使用临时网卡、停止与核验|只选固定域名的核验地址，可能影响共享地址的应用。无法确认恢复时提示人工检查|

普通启动、推荐和刷新都不会开启[远程增强](remote.md)。日常入口 `--chatgpt` 和「代理启动」等待 Clash 后启动应用。单独配置的[域名代理](chatgpt.md)由 Windows 和 Clash 保持。临时增强可通过 `--codex` 或「远程增强」进入。Windows 换址授权、内核配置校验和实际网卡核对分别在后续完成。应用可能忽略代理、复用旧实例、另启服务或使用其他网络通道。

验证以隔离配置和回环替身覆盖地址解析、推荐顺序、保存恢复、启动参数、子进程环境和异常处理。实际机器检查单独记录，不把模拟代理或界面截图当作真实业务成功。

## 实现索引

|文件|核心职责|
|---|---|
|[Model.cs](../src/Model.cs)|端点、应用与分配的数据结构，地址校验，带旧内容比较的本地文件替换。|
|[Network.cs](../src/Network.cs)|Windows 静态代理与本地端口发现，协议检查，推荐项和监听进程匹配。|
|[Launcher.cs](../src/Launcher.cs)|安装位置和窗口选择，按进程传递代理参数、检查已运行的程序、创建快捷方式。|
|[ForwardCheck.cs](../src/ForwardCheck.cs)|用系统 curl 在限时内访问内置 HTTPS 目标。禁用用户 curl 配置，保留证书验证。|
|[Program.cs](../src/Program.cs)|区分普通管理、按编号启动、快速连接和受约束的内部入口。管理窗口在同版本、同用户会话内复用。|
|[CodexLink.cs](../src/CodexLink.cs)|识别已知安装路径、查询商店注册与应用别名、核对回环入口、复用已运行的进程，分别统计桌面与后台的 TCP 连接。|
|[Dashboard.cs](../src/Dashboard.cs)、[Main.xaml](../src/Main.xaml)|异步发现、可见窗口定时刷新、应用筛选和事件处理。|
|[Widgets.cs](../src/Widgets.cs)、[Dialogs.cs](../src/Dialogs.cs)|入口卡片、程序行、选择器和分配对话框。|
|[RemoteDialog.cs](../src/RemoteDialog.cs)|处理预览、用户确认、快速连接、持续运行时的收起、显式停止、恢复待核对与再次开启。|
|[RemotePlan.cs](../src/RemotePlan.cs)|固定域名、逐地址限制、变更范围、当前配置归属与实际路由检查。|
|[VergeClient.cs](../src/VergeClient.cs)、[WindowsNetwork.cs](../src/WindowsNetwork.cs)|验证本机服务管道的进程，收发指定请求，读取系统路由、网卡、DNS 和已有 TCP 连接。|
|[RemoteRun.cs](../src/RemoteRun.cs)、[RemoteGuard.cs](../src/RemoteGuard.cs)|复核并启用临时网卡。限时运行到期停止，持续运行由独立进程监督并逐次续约。两者复用恢复逻辑。|
|[RemoteSession.cs](../src/RemoteSession.cs)、[RemoteDns.cs](../src/RemoteDns.cs)|通过代理核对 TLS 证书，分别识别客户端已建立的连接、新目标及冲突。自动模式补路由，兼容模式只在旧连接消失且条件合适时重建。|
|[RouteBridge.cs](../src/RouteBridge.cs)、[RouteLeases.cs](../src/RouteLeases.cs)|使用本次专用的本机管道，独立核对进程、网卡和系统解析。在该网卡内创建、续期及释放有限期的单地址路由。|
|[RemoteHealth.cs](../src/RemoteHealth.cs)|按日志事件时间筛选近 15 分钟或本次增强期间的远端状态，报告超时、初始化与会话刷新。信息只供显示，不影响路由选择和授权。|
|[ChatGPT.js](../config/ChatGPT.js)、[ChatGPT-Dns.ps1](../tools/ChatGPT-Dns.ps1)|可选的 Clash 域名分流扩展及 Windows 策略检查、安装和撤销工具。管理器和快捷方式安装脚本不会自动运行它们。|
|[RemoteTests.cs](../tests/RemoteTests.cs)、[LeaseTests.cs](../tests/LeaseTests.cs)、[DesktopTests.cs](../tests/DesktopTests.cs)|模拟地址轮换、目标冲突、内核和恢复进程失效，并覆盖按钮与关窗操作。|

## 一次双击怎样进入持续运行

```text
桌面 ProxyDock --codex（旧版临时增强入口，未启用域名代理时）
  ├─ 已在对局或受保护状态 → 跳过，不排队重试
  ├─ 原会话还在运行、正在检查、已有手工预览或等待恢复 → 沿用原操作
  └─ 空闲 → 核对 ChatGPT
       ├─ 正在运行 → 保留原进程与在途任务
       └─ 尚未运行 → 核对已注册程序与本机 Clash，传入代理参数
                         ↓
                  预检环境、解析、路由与证书
                         ↓
              本人确认 Windows 提示，启动换址助手
                         ↓
             复核、准备恢复进程、发送前检查游戏
                         ↓
              开启并核对临时网卡 → 持续运行
                 ├─ 收起窗口 → 继续检查和续期
                 └─ 停止或异常 → 核实恢复或保留重试依据
```

**为什么不重启已有的 ChatGPT**　启动参数在进程创建时生效。强制退出会中断进行中的任务，重新启动也不能证明远端网络已经恢复。程序先在当前 Windows 会话内查找符合已知路径的桌面进程。能确认就复用。只发现来源未知的同名进程时停止自动启动。应用已运行时无法追补进程环境，因此另用实际连接和任务回执验收。

**为什么把启动和观测分开**　新启动只使用唯一可确认的商店包，参照 [Windows 包族查询](https://learn.microsoft.com/en-us/windows/win32/api/appmodel/nf-appmodel-getpackagesbypackagefamily)。程序复核包路径和对应后台文件，再核对系统注册的专用别名。不能确认别名时仅尝试已核实的安装路径。快速入口要求推荐地址为本机回环，并再次核实内核进程、端口和监听记录。路径和进程名不是签名证明。观测还会识别已知的用户安装路径，但不会用观测到的路径随意启动程序。

**为什么在确认后再判断一次**　两次动作之间可能经过证书探测、Windows 提示和本机管道等待。用户在这段时间切回游戏，第一次判断已失效。快捷启动在显示窗口前和申请权限前检查活动状态。主进程还在恢复进程就绪后复核环境，并在管道实际写入前再次检查游戏和取消状态。检查和系统写入之间仍有极短的时间差，不能提供原子保证。

**为什么不能只看加速器或一个系统标志**　加速器与客户端大厅可以整天运行。实际对局以已知游戏进程、[Windows 通知状态](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/ne-shellapi-query_user_notification_state)和前台覆盖范围共同判断。读取[客户区](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getclientrect)，将角点转换为[屏幕坐标](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-clienttoscreen)，与[所在显示器](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-monitorfromwindow)完整边界比较，排除自身和常见桌面外壳。全屏视频也可能触发保护，未知后台游戏可能漏判。普通忙碌仍会阻止兼容模式重建网卡。

**为什么把窗口和网络寿命分开**　误关面板曾经会结束正在使用的会话。现在，只有已经核实的持续运行才允许关闭按钮收起窗口。界面线程仍需发出响应信号，后台检查无权替一个卡死的窗口持续续期。停止后仅在恢复已核实、无待处理确认且无并发检查时释放旧面板。若无法核实，关闭面板继续保留主窗口的退出保护，下次打开先处理同一标记。

## 关键选择

**原有代理保持独立。** 由代理软件负责节点、策略组、规则与转发。普通分配只选择代理服务监听的地址。混合代理端口以 HTTP 方式展示，必要时可另外登记同一端口的 SOCKS5 方式。地址去重使用规范化后的协议、主机、端口。不同协议保留为两个入口。不推断两个不同域名是否指向同一主机。

**启动前重新发现。** 自动跟随要求本机数字回环地址、HTTP、Windows 手动代理或受支持配置来源、系统监听记录和已知内核进程名。优先混合入口，再优先与 Windows 手动代理相同的地址。进程名无法替代软件身份校验。系统快照到新进程实际连接之间也可能发生端口变化。固定分配只按原地址启动，手动地址的可信性应自行确认。用户手填的代理不会因为看起来像 Clash 就自动晋升为推荐。

**隔离变更。** 通过 `ProcessStartInfo` 使用本地可执行文件的完整路径，关闭 Shell 执行，不拼接命令。选中代理后仅为子进程设置 `HTTP_PROXY`、`HTTPS_PROXY`、`ALL_PROXY`、本机例外 `NO_PROXY`，对 HTTP(S) 补充 `NODE_USE_ENV_PROXY`。浏览器模式还传递 `--proxy-server` 和 `--proxy-bypass-list`。通用模式不追加命令行参数。使用“沿用原设置”时保留继承的原始环境。目标软件如何使用这些信息完全由软件自己决定。

**不常驻系统服务。** WPF 管理窗口使用当前用户会话内的互斥量和三个唤醒事件，分别处理普通显示、日常代理启动和临时增强。窗口可见时每 8 秒刷新本机快照。普通应用专属快捷方式只携带记录编号，运行时重新读取配置。更新记录沿用编号，移除后不再启动。管理器的快速入口只携带固定参数。已保存路径不绑定文件签名，请勿使用不可信程序或将 EXE 放在他人可写的目录。

**本地保存和诊断。** 使用临时文件加同目录替换。发现磁盘上的旧内容已变化就停止本次保存。这个检查防止常见的意外覆盖，不提供跨机器或多会话的数据库事务保证。连接测试的结果只显示在窗口，进程快照只用于本地状态展示。操作系统与被启动程序自身可能仍保留历史。

**地址变化与连接的关系。** 同一个桌面进程可能存在多条独立连接。旧的 WebSocket 继续双向传输时，远程控制可能正在用新地址拨号。因此一条 TCP 连接存活不能证明其他连接已准备好。新增地址逐个通过代理核验证书，旧的动态地址在离开解析结果且空闲一段时间后回收。桌面和后台的目标连接都能用于观察，保留桌面退出后停止的约定。

**如何判断其他软件是否改了网络。** 默认路由和实际配置的 DNS 服务器分别进入基线。加速器新增一张没有 DNS 的接口时，单独增加接口标识不应中断工作。原有 DNS 消失、新 DNS 出现或接口与地址组合改变仍会触发保护。针对目标的更具体路由另行核实。即使默认出口未变，也不能覆盖其他程序已经接管的目标。

[当前内核更新 TUN 的逻辑](https://github.com/MetaCubeX/mihomo/blob/v1.19.33/listener/listener.go#L475-L505)在配置改变时关闭原监听再创建。自动模式保留内核的首次配置和原始目标，在 Windows 临时接口上增加单地址，旧地址空闲后再释放。这样无需反复关闭网卡，代价是需要一次管理员确认、额外的证书探测与独立清理。未启用该选项时不能直接写 Windows 路由，走原有保守策略。详见[增强模式的校验与恢复](remote.md)。

## 相关资料

- [Microsoft · GetExtendedTcpTable](https://learn.microsoft.com/en-us/windows/win32/api/iphlpapi/nf-iphlpapi-getextendedtcptable) 以及 [IPv4](https://learn.microsoft.com/en-us/windows/win32/api/tcpmib/ns-tcpmib-mib_tcprow_owner_pid) 和 [IPv6](https://learn.microsoft.com/en-us/windows/win32/api/tcpmib/ns-tcpmib-mib_tcp6row_owner_pid) 表结构
- [Microsoft · WinHTTP 静态代理配置](https://learn.microsoft.com/en-us/windows/win32/api/winhttp/nf-winhttp-winhttpgetdefaultproxyconfiguration)
- [Microsoft · 子进程环境变量](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.processstartinfo.environmentvariables?view=netframework-4.8.1)
- [Chromium · 代理配置](https://chromium.googlesource.com/chromium/src/+/main/net/docs/proxy.md)
- [Mihomo · 代理端口](https://wiki.metacubex.one/config/inbound/port/)
- [curl · 参数与代理配置](https://curl.se/docs/manpage.html)

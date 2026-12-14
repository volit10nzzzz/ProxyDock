using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ProxyDock
{
    internal partial class Dashboard
    {
        readonly Window window;
        internal Window Window { get { return window; } }
        readonly SettingsFile store;
        Settings settings;
        List<AppItem> installed = new List<AppItem>();
        Snapshot snapshot;
        string selectedUrl;
        bool onlySaved, busy, scanning, repeat, probing, closed,showedDomain;
        int revision;
        readonly bool sample;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        readonly Dictionary<string, string> probes = new Dictionary<string, string>();
        string previousCards, previousApps;
        DateTime noticeUntil;

        internal Dashboard(SettingsFile config, Settings value, bool preview)
        {
            store = config;
            settings = value;
            sample = preview;
            var assembly = Assembly.GetExecutingAssembly();
            using (var input = assembly.GetManifestResourceStream("ProxyDock.UI")) window = (Window)XamlReader.Load(input);
            using (var icon = assembly.GetManifestResourceStream("ProxyDock.Icon"))
                if (icon != null) window.Icon = new IconBitmapDecoder(icon, BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.OnLoad).Frames.Last();
            window.MaxHeight = Math.Max(window.MinHeight, SystemParameters.WorkArea.Height);
            window.Height = Math.Min(window.Height, Math.Max(window.MinHeight, SystemParameters.WorkArea.Height - 30));
            window.Width = Math.Min(window.Width, Math.Max(window.MinWidth, SystemParameters.WorkArea.Width - 36));
            Bind("Refresh",()=>Scan(true));
            Bind("AddProxy",()=> EditProxy(null));
            Bind("AddApp",()=>PickApplication(null));
            Bind("AssignEntry",()=> { var current = CurrentEntry(); if (current!=null) PickApplication(current); });
            Bind("Help",ShowHelp);
            Bind("Enhance",OpenRemote);
            Bind("CodexStart",()=>OpenQuick(true));
            Bind("RecentRemote",ReadRecentRemote);
            // 矮屏留出完整的第一行入口和应用。只收起辅助提示，不收起状态和停止入口。
            Get<Grid>("Surface").SizeChanged+=(s,e)=>{
                bool small=e.NewSize.Height<705;
                Get<Border>("TopArea").Height=small?54:66;
                Get<Border>("SummaryArea").Height=small?80:104;
                Get<Border>("SummaryArea").Margin=small?Space(28,9,28,8):Space(28,16,28,11);
                Get<Border>("QuickArea").Height=small?58:69;
                Get<Border>("AssignHint").Visibility=small?Visibility.Collapsed:Visibility.Visible;
                Get<TextBlock>("BestHint").Visibility=small?Visibility.Collapsed:Visibility.Visible;
            };
            Bind("Test",TestMenu);
            Bind("MoreEntry",EntryMenu);
            Bind("Copy",() => {
                var entry = CurrentEntry();
                if (entry == null) return;
                Clipboard.SetText(entry.Endpoint.Url);
                Status("已复制  ·  " + entry.Endpoint.Url, false);
            });
            Bind("All",()=>ChooseTab(false));
            Bind("Saved",()=>ChooseTab(true));
            Get<TextBox>("Search").TextChanged += (s,e) => { if (snapshot != null) DrawApplications(true); };
            window.PreviewKeyDown += (s,e) =>
            {
                if (e.Key == Key.F5) { e.Handled = true; Scan(true); }
                if (e.Key == Key.F1) { e.Handled = true; ShowHelp(); }
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    Get<TextBox>("Search").Focus();
                    Get<TextBox>("Search").SelectAll();
                }
            };
            if (preview) return;
            window.Loaded += (s,e) =>
            {
                installed = Catalog.Installed();
                Scan(false);
                timer.Start();
            };
            timer.Tick += (s,e) => { if (window.IsVisible && window.WindowState != WindowState.Minimized && window.IsEnabled) Scan(false); };
            window.Closed += (s,e) => {
                timer.Stop(); closed = true;
                if(connecting!=null)connecting.Cancel();
            };
        }

        T Get<T>(string name) where T : class { return (T)window.FindName(name); }
        void Bind(string name, Action action) { Get<Button>(name).Click += (s,e) => Guard(action); }
        static bool IdMatch(AppItem a, AppItem b)
        {
            return a.Id == b.Id || String.Equals(a.Path,b.Path,StringComparison.OrdinalIgnoreCase);
        }

        internal static string Explain(Exception ex)
        {
            if (ex is InvalidOperationException || ex is InvalidDataException || ex is IOException) return ex.Message;
            if (ex is UnauthorizedAccessException) return "当前账号没有访问权限。请检查文件与目录权限。";
            if (ex is Win32Exception) return "Windows 未能启动应用。请核对执行文件和系统权限（" + ((Win32Exception)ex).NativeErrorCode + "）。";
            return "本次操作未完成（" + ex.GetType().Name + "）。请核对选择后重试。";
        }

        void Guard(Action action)
        {
            try { action(); }
            catch (Exception ex) { Failure(ex); }
        }

        void Failure(Exception ex)
        {
            Status(Explain(ex),true);
            if (!closed) MessageBox.Show(window, Explain(ex), "ProxyDock", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        void Status(string message, bool alert)
        {
            if(pendingPlan!=null)
            {
                message="远程增强恢复结果待核对，请重新打开「远程增强」。";
                alert=true;
            }
            var block = Get<TextBlock>("Notice");
            block.Text = message;
            block.ToolTip = message;
            block.Foreground = Ink(alert ? "9A4F1D" : "326579");
            Get<Ellipse>("NoticeDot").Fill = Ink(alert ? "D47B2F" : "1C9582");
            noticeUntil = DateTime.Now.AddSeconds(14);
        }

        void Save(Settings changed)
        {
            if (busy) throw new InvalidOperationException("正在处理启动请求，请稍后再保存。");
            store.Write(changed);
            settings = changed;
            revision++;
            previousApps = previousCards = null;
            Scan(false);
        }

        async void Scan(bool manual)
        {
            if (sample || closed) return;
            if (scanning) { repeat = true; return; }
            scanning = true;
            Get<Button>("Refresh").IsEnabled = false;
            try
            {
                do
                {
                    repeat = false;
                    int starting = revision;
                    var input = settings;
                    var result = await Task.Run(()=> Discovery.ForDashboard(input));
                    if (closed) return;
                    if (manual)
                    {
                        installed = Catalog.Installed();
                        iconCache.Clear();
                    }
                    if (revision == starting) Show(result);
                }
                while (repeat);
                if (manual) Status("已刷新本机代理和应用状态。未修改网络设置。",false);
            }
            catch (Exception ex) { if (!closed) Status("读取本机信息未完成。" + Explain(ex),true); }
            finally
            {
                scanning = false;
                Get<Button>("Refresh").IsEnabled = true;
            }
        }

        internal void Preview(Snapshot result, List<AppItem> list)
        {
            if (!sample) throw new InvalidOperationException();
            installed = list;
            Show(result);
        }

        void Show(Snapshot value)
        {
            snapshot = value;
            var best = snapshot.Recommended;
            ShowWorkLink(value);
            bool ready = best != null;
            var routeLabel=Get<TextBlock>("RouteLabel");
            routeLabel.Text=value.GameRunning?"远程增强 · 游戏保护":
                !ready && !value.PortsUnavailable && !inSession && pendingPlan==null?"远程增强 · 等待 Clash":"远程增强";
            routeLabel.ToolTip=value.GameRunning?"游戏运行中，不会新开启增强。完全退出游戏后再点「代理启动」。":
                !ready?"点「代理启动」会先检查标准安装位置的 Clash Verge。":null;
            if(!inSession && pendingPlan==null && connecting==null && remote==null)
            {
                if(value.DomainAdapter)
                {
                    routeLabel.Text=value.GameRunning?"域名代理 · 游戏保护":"域名代理";
                    var counts=value.Codex;
                    RouteStatus(counts==null?"已发现网卡":String.Format("连接 {0} · 等待 {1}",counts.Scoped,counts.PendingScoped));
                    routeLabel.ToolTip=Get<TextBlock>("RouteState").ToolTip=
                        "已发现 Clash 入口和专用网卡。只统计桌面和后台到专用地址的 443 连接，未据此推断远端在线。";
                }
                else if(showedDomain)RouteStatus("未开启");
                showedDomain=value.DomainAdapter;
            }
            Get<TextBlock>("BestName").Text = ready ? String.IsNullOrEmpty(best.Label) ? "Clash" : best.Name : "等待 Clash 启动";
            Get<TextBlock>("BestAddress").Text = ready ? best.Endpoint.Url : "";
            Get<TextBlock>("BestState").Text = ready ? "正在监听" : "暂无自动推荐";
            Get<TextBlock>("BestState").Foreground = Get<Ellipse>("BestDot").Fill = Ink(ready ? "85EACA" : "F0C99A");
            Get<TextBlock>("BestHint").Text = ready ? "自动跟随端口变化  ·  下一次从这里启动应用时生效" : "打开 Clash 后自动发现，或在下方添加代理并手动分配";
            Get<TextBlock>("SystemState").Text = snapshot.SystemProxy ? "已开" : snapshot.Pac ? "脚本" : "已关";
            Get<TextBlock>("CountEndpoints").Text = snapshot.Entries.Count.ToString();
            Get<TextBlock>("CountApps").Text = settings.Apps.Count.ToString();
            Get<TextBlock>("LastScan").Text = (sample ? "演示数据" : "自动刷新") + "  " + snapshot.Time.ToString("HH:mm:ss");
            Get<Ellipse>("ScanDot").Fill = Ink(snapshot.Partial || snapshot.PortsUnavailable ? "DEA250" : "1C9E7B");
            Get<TextBlock>("LastScan").ToolTip = "每 8 秒刷新一次。按 F5 可立即刷新。";
            if (DateTime.Now >= noticeUntil)
            {
                string line = "普通分配仅作用于应用启动。远程增强需要单独检查和确认。";
                if (snapshot.Pac) line = "检测到 Windows 自动配置脚本。ProxyDock 不执行脚本，也不展开其代理列表。";
                if (snapshot.Skipped) line = "已略过无法识别或可能包含凭据的地址。只接受不带账号和密码的代理入口。";
                if (snapshot.Partial) line = "部分来源无法读取，当前显示已发现的代理。也可以手动添加。";
                if (snapshot.GameRunning) line = "游戏运行中，暂不开启新的远程增强。完全退出游戏后再点「代理启动」，UU 可以保持运行。";
                if (snapshot.SteamViaClash) line = "Steam 已连到 Clash。即使 UU 已加速，退出或重启 Clash 也可能让 Steam 掉线。";
                if (snapshot.PortsUnavailable) line = "无法读取系统监听表，已暂停本机代理启动。";
                Status(line, snapshot.Partial || snapshot.PortsUnavailable || snapshot.Skipped || snapshot.SteamViaClash);
                noticeUntil = DateTime.MinValue;
            }
            if (CurrentEntry() == null)
            {
                var first = best ?? snapshot.Entries.FirstOrDefault();
                selectedUrl = first == null ? null : first.Endpoint.Url;
            }
            var cards = snapshot.PortsUnavailable.ToString() + String.Join("\n", snapshot.Entries.Select(e =>
                e.Name + "|" + e.Endpoint.Url + "|" + String.Join("/", e.Sources) + "|" + e.Pid + "|" + e.Owner + "|" + e.Listening + "|" + (e == best)));
            if (previousCards != cards)
            {
                previousCards = cards;
                probes.Clear();
                DrawEntries();
                previousApps = null;
            }
            DrawApplications(false);
        }

        Entry CurrentEntry() { return snapshot == null ? null : snapshot.Entries.FirstOrDefault(e=>e.Endpoint.Url == selectedUrl); }

        void DrawEntries()
        {
            var list = Get<StackPanel>("Entries");
            list.Children.Clear();
            foreach (var item in snapshot.Entries) list.Children.Add(EntryRow(item));
            if (snapshot.Entries.Count == 0)
                list.Children.Add(Empty("尚未发现代理","请先启动 Clash 或点击右上角添加代理。",null,null));
            UpdateInfo();
        }

        void UpdateInfo()
        {
            var entry = CurrentEntry();
            var title = Get<TextBlock>("InfoTitle");
            var body = Get<TextBlock>("InfoBody");
            var test = Get<Button>("Test");
            test.IsEnabled = !probing && entry != null;
            test.Content = probing ? "检查中…" : "连接测试";
            test.ToolTip = "检查入口协议，或手动选择站点验证 HTTPS 转发。";
            Get<Button>("Copy").IsEnabled = entry != null;
            Get<Button>("AssignEntry").IsEnabled = entry != null;
            Get<Button>("AssignEntry").ToolTip = "把选中地址固定给应用，也可在下一步切换为自动跟随。";
            Get<Button>("MoreEntry").Visibility = entry != null && entry.Manual ? Visibility.Visible : Visibility.Collapsed;
            if (entry == null)
            {
                title.Text = "支持 HTTP、HTTPS 和 SOCKS5";
                body.Text = "不读取节点，也不接收订阅链接或登录信息。";
                return;
            }
            string probe;
            title.Text = entry.Endpoint.Scheme.ToUpperInvariant() + "  ·  " +
                (entry.Listening ? (String.IsNullOrEmpty(entry.Owner) ? "本机进程" : entry.Owner) + "  ·  PID " + entry.Pid :
                 entry.Endpoint.Local ? "本机入口" : "外部代理");
            body.Text = probes.TryGetValue(entry.Endpoint.Url, out probe) ? probe :
                (!entry.Endpoint.Local ? "仅在手动检查或启动绑定应用时才会连接该地址。" :
                entry.Listening ? "端口正在监听。检查响应只验证入口，无法证明外网可达。" : "请检查代理软件是否运行，以及端口是否有变化。");
            if (entry.Sources.Contains("Clash 配置") && entry.Listening && !Discovery.Clash(entry.Owner))
                body.Text = "占用此端口的进程未识别为 Clash。请核实归属后再操作。";
        }

        void ChooseTab(bool saved)
        {
            onlySaved = saved;
            if (snapshot != null) DrawApplications(true);
        }

        void DrawApplications(bool top)
        {
            var items = settings.Apps.Concat(onlySaved ? new AppItem[0] : installed.Where(a =>
                !settings.Apps.Any(b=>IdMatch(a,b)))).ToList();
            string search = Get<TextBox>("Search").Text.Trim();
            Get<TextBlock>("SearchHint").Visibility = search.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            foreach (string key in new[]{"All","Saved"})
            {
                var btn = Get<Button>(key);
                bool active = (key == "Saved") == onlySaved;
                btn.Background = Ink(active ? "E2F4F0" : "FFFFFF");
                btn.Foreground = Ink(active ? "067769" : "667B8F");
            }
            Get<Button>("Saved").Content = "已保存  " + settings.Apps.Count;
            items = items.Where(a => a.Name.IndexOf(search,StringComparison.CurrentCultureIgnoreCase)>=0 ||
                System.IO.Path.GetFileNameWithoutExtension(a.Path).IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0).ToList();
            string signature = String.Join("/",items.Select(a=>a.Id + a.Route + (sample ? "" : Catalog.Observation(a,snapshot)))) + busy;
            if (signature == previousApps && !top) return;
            previousApps = signature;
            var panel = Get<StackPanel>("Apps");
            panel.Children.Clear();
            foreach (var app in items) panel.Children.Add(AppRow(app, settings.Apps.Any(s=>IdMatch(s,app))));
            if (items.Count == 0)
            {
                if (search.Length > 0)
                    panel.Children.Add(Empty("未找到匹配的应用","可以从本机选择新的 .exe 文件。","清空搜索",()=>Get<TextBox>("Search").Clear()));
                else if (onlySaved)
                    panel.Children.Add(Empty("尚未保存分配","在全部应用中点击代理选项，保存后即可在这里找到。","查看全部应用",()=>ChooseTab(false)));
                else panel.Children.Add(Empty("添加第一个应用","选择需要单独使用代理的应用。","选择 .exe 文件",()=>AddApplication(null)));
            }
            if (top) Get<ScrollViewer>("AppScroll").ScrollToHome();
        }

        void EntryMenu()
        {
            var manual = settings.Manual.FirstOrDefault(m=>m.Url==selectedUrl);
            if (manual == null) return;
            RaiseMenu(Get<Button>("MoreEntry"), Option("编辑手动入口",()=>EditProxy(manual)),
                Option("移除手动记录",()=>RemoveProxy(manual)));
        }

        void MakeShortcut(AppItem app)
        {
            Status("已创建桌面快捷方式  ·  " + Launcher.Shortcut(app), false);
        }

        void TestMenu()
        {
            var menu = new List<Tuple<string,Action>>();
            menu.Add(Option("检查入口响应（不访问网站）",()=>RunProbe(null)));
            foreach (string host in ForwardCheck.Sites)
            {
                string destination = host;
                menu.Add(Option("测试转发到  " + destination,()=>RunProbe(destination)));
            }
            RaiseMenu(Get<Button>("Test"),menu.ToArray());
        }

        async void RunProbe(string website)
        {
            var entry = CurrentEntry();
            if (entry == null || probing) return;
            if (entry.Endpoint.Local && !entry.Listening) throw new InvalidOperationException("请先确认选定入口正在监听。");
            if (!Launcher.MatchesOwner(entry)) throw new InvalidOperationException("所选端口未识别为 Clash，已停止检查。");
            if (website != null && !Ask("测试 HTTPS 转发",
                "通过 " + entry.Endpoint.Url + " 向 " + website + " 首页发送一次 HTTPS 请求。站点可以看到出口地址，不发送登录信息。检查只针对网站，不能证明桌面远程控制已连接。","开始测试")) return;
            if (website == null && !entry.Endpoint.Local && !Ask("检查外部代理", "这会向 " + entry.Endpoint.Url + " 发起一次协议检查，不会请求目标网站或发送凭据。","检查响应")) return;
            probing = true;
            UpdateInfo();
            try
            {
                var result = await Task.Run(()=>website == null ? Probe.Check(entry.Endpoint) : ForwardCheck.Check(entry.Endpoint, website));
                if (website != null) result.Message = website + "  ·  " + result.Message;
                if (closed) return;
                var current = snapshot.Entries.FirstOrDefault(item => item.Endpoint.Url == entry.Endpoint.Url);
                if (current == null || current.Pid != entry.Pid)
                {
                    Status("入口发生变化，请重新检查。",true);
                    return;
                }
                string time = DateTime.Now.ToString("HH:mm:ss");
                probes[entry.Endpoint.Url] = time + "  ·  " + result.Message;
                Status(entry.Name + "  ·  " + result.Message, !result.Ok);
            }
            catch (Exception ex) { if (!closed) Failure(ex); }
            finally { probing = false; if (!closed) UpdateInfo(); }
        }

        async void StartApp(AppItem app)
        {
            if (busy) return;
            busy = true;
            try
            {
                var input = settings;
                DrawApplications(false);
                var current = await Task.Run(()=>Discovery.Find(input));
                if (closed) return;
                var message = Launcher.Run(app,current);
                Status(message + "。请到应用内验证实际功能。", false);
            }
            catch (Exception ex) { if (!closed) Failure(ex); }
            finally { busy = false; if (!closed) { DrawApplications(false); Scan(false); } }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace ProxyDock
{
    internal static class CoreTests
    {
        static int count;
        static void Check(bool value, string message)
        {
            if (!value) throw new Exception(message);
            Console.WriteLine("OK " + (++count) + "  " + message);
        }

        static void Refuse(Action action, string message)
        {
            try { action(); }
            catch (Exception ex)
            {
                if (!(ex is InvalidOperationException || ex is InvalidDataException ||
                      ex is ArgumentException || ex is IOException)) throw;
                Check(true, message);
                return;
            }
            throw new Exception("Unexpected success: " + message);
        }

        static void Addresses()
        {
            Check(Endpoint.Parse("127.0.0.1:7890").Url == "http://127.0.0.1:7890", "默认协议与端口");
            Check(Endpoint.Parse("SOCKS5://[::1]:1080/").Url == "socks5://[::1]:1080", "IPv6 回环规范化");
            Check(Endpoint.Parse("https://EXAMPLE.ORG:443").Url == "https://example.org:443", "HTTPS 代理保留显式端口");
            Check(Endpoint.Parse("http://localhost:80").Local, "localhost 被识别");
            foreach (string bad in new[] { "127.0.0.1:0", "http://127.0.0.1:65536", "file:///C:/demo",
                "http://name:pass@localhost:80", "example.net/path", "http://localhost:80/?x",
                "127.0.0.1:80 --user-data-dir=A", "http://localhost:80#x", "http://localhost:80\nTEST",
                "0.0.0.0:80", "ftp://localhost:80", "http://localhost", "localhost:+80", "localhost:80\\a",
                "http://1.2.3:21", "http://localhost:80;http=bad", "http://localhost:88%22" })
                Check(Endpoint.Parse(bad) == null, "拒绝不安全或有歧义的地址");
            var windows = Discovery.WindowsAddresses("http=localhost:7890;https=localhost:7890;socks5=127.0.0.1:1080").ToList();
            Check(windows.Select(e => e.Url).Distinct().Count() == 2, "按代理协议区分 Windows 手动代理");
            Check(windows.First().Scheme == "http" && windows.Last().Scheme == "socks5", "目标协议不误当成代理协议");
            Check(!Discovery.WindowsAddresses("socks4=bad:90;https=user:pass@example.org:8080").Any(), "不收录凭据或不支持的代理");
            Check(!Discovery.WindowsAddresses("socks=127.0.0.1:1080").Any(), "无版本标记的 SOCKS 不能擅自推定为 SOCKS5");
            Check(Discovery.WindowsAddresses("http=localhost:8080 https=127.0.0.1:9000").Count()==2,
                  "兼容 WinHTTP 以空格分隔的多个协议");
            Check(!Discovery.WindowsAddresses("http://user:password@localhost:3128 another:23").Any(), "不能从包含凭据的混合值中提取残段");
            Check(Discovery.ProxyProcess("xray") && Discovery.ProxyProcess("verge-mihomo") &&
                  !Discovery.ProxyProcess("xray-helper") && !Discovery.ProxyProcess("game"),
                  "仅在手动候选中识别已知代理软件");
            var candidates = Discovery.Suggestions(new List<PortRow> {
                new PortRow {Listen=true, Local=IPAddress.Any, LocalPort=6123, Pid=1},
                new PortRow {Listen=true, Local=IPAddress.Parse("192.0.2.1"), LocalPort=7000, Pid=1},
                new PortRow {Listen=true, Local=IPAddress.IPv6Loopback, LocalPort=5343, Pid=2},
                new PortRow {Listen=true, Local=IPAddress.Loopback, LocalPort=5535, Pid=3},
                new PortRow {Listen=false, Local=IPAddress.Loopback, LocalPort=9535, Pid=3}
            },pid=>pid==1?"xray":pid==2?"unrelated":"sing-box");
            Check(candidates.Count==2 && candidates.Any(c=>c.Authority=="127.0.0.1:6123"),
                  "只列出已知代理进程持有的本地监听，忽略普通程序和网卡地址");
            var items = new List<Entry>();
            var local = Endpoint.Parse("http://127.0.0.1:7890");
            Discovery.Merge(items, local, "Windows", null, false);
            Discovery.Merge(items, local, "Clash", "Clash", false);
            Check(items.Count == 1 && items.Single().Sources.Count == 2, "多来源同一地址合并");
            Check(Discovery.Recommend(items) == null, "端口未监听时不推荐");
            var first = items.Single();
            first.Listening = true; first.Owner = "other";
            Check(Discovery.Recommend(items) == null, "其他进程占用端口时不推荐");
            first.Owner = "verge-mihomo";
            Check(Discovery.Recommend(items) == first, "已知内核持有 Windows 手动代理入口时推荐");
            var unverified = new Entry(Endpoint.Parse("http://127.0.0.1:9876"));
            unverified.Owner = "verge-mihomo"; unverified.Listening = true;
            unverified.Sources.Add("手动");
            Check(Discovery.Recommend(new [] {unverified}) == null, "不推荐仅由环境或手填提供的控制端口");
            var parsed = new Snapshot();
            Discovery.ExtractPorts(new StringReader("mixed-port: 7890\nsocks-port: 9890\n  port: 9010\nproxies:\nport: 9001"),parsed,"Clash");
            Check(parsed.Entries.Count==2 && parsed.Entries.First().ConfiguredPort, "只读已知顶层入口并忽略节点区段");
            var candidate = parsed.Entries.First();
            candidate.Owner = "verge-mihomo"; candidate.Listening = true;
            Check(Discovery.Recommend(new [] {first,candidate}) == candidate, "已声明的混合入口优先");
            Check(ForwardCheck.Arguments(Endpoint.Parse("socks5://127.0.0.1:1080"),"chatgpt.com").StartsWith("--disable ") &&
                  ForwardCheck.Arguments(Endpoint.Parse("socks5://127.0.0.1:1080"),"chatgpt.com").Contains("socks5h://127.0.0.1:1080"),
                  "显式测试忽略个人配置，SOCKS5 在代理侧解析目标");
            Refuse(()=>ForwardCheck.Arguments(local,"localhost \\bad"),"拒绝传入任意目标或启动选项");
            Check(ForwardCheck.Parse(0, "403|0.115").Ok && ForwardCheck.Parse(0, "403|0.115").Message.Contains("拒绝"),"拒绝访问不当作业务通过");
            Check(!ForwardCheck.Parse(0,"000|0.001").Ok && !ForwardCheck.Parse(28,"200|1").Ok, "没有收到合法 HTTP 状态或超时算失败");
            Check(!ForwardCheck.Parse(60,"").Ok && ForwardCheck.Parse(60,"").Message.Contains("证书"),"证书错误必须失败");
            var socksOnly = new Entry(Endpoint.Parse("socks5://127.0.0.1:1080"));
            socksOnly.Listening = true; socksOnly.Owner = "mihomo";
            Check(Discovery.Recommend(new[]{socksOnly}) == null, "不把 SOCKS 单独入口误当成通用 HTTP");
            var remote = new Entry(Endpoint.Parse("http://example.org:7890"));
            remote.Listening = true; remote.Owner = "mihomo";
            Check(Discovery.Recommend(new[]{remote}) == null, "远端地址只能显式指派");
        }

        static void Persistence(string temp)
        {
            var path = Path.Combine(temp, "settings.json");
            var store = new SettingsFile(path);
            var saved = store.Read();
            Check(saved.Apps.Count == 0 && !File.Exists(path), "仅浏览不写文件");
            var app = AppItem.Create("测试", typeof(CoreTests).Assembly.Location, true);
            saved.Apps.Add(app);
            saved.Manual.Add(new ManualItem { Label = "本地", Url = "socks5://127.0.0.1:1080" });
            store.Write(saved);
            app.Route = saved.Manual.Single().Url;
            store.Write(saved);
            var load = store.Read();
            Check(load.Apps.Single().Route == app.Route && load.Manual.Count == 1, "保存与更新绑定");
            Check(load.Apps.Single().Id == app.Id, "快捷方式标识稳定");
            app.Route = "http://account:secret@example.org:3128";
            Refuse(() => store.Write(saved), "拒绝保存带登录信息的配置");
            Check(store.Read().Apps.Single().Route == load.Apps.Single().Route, "失败保留旧配置");
            var second = new SettingsFile(path);
            var other = second.Read();
            other.Apps.First().Name = "新配置";
            second.Write(other);
            Refuse(() => store.Write(load), "拒绝覆盖其他进程的新版本");
            app.Route = Routes.Auto; app.Path = @"\\remote\share\test.exe";
            Refuse(() => store.Write(saved), "拒绝网络共享的可执行路径");
            app.Path = @"C:\test\run.cmd";
            Refuse(() => store.Write(saved), "拒绝命令脚本");
            File.WriteAllText(path, "{");
            Refuse(() => store.Read(), "损坏配置禁止静默重置");
            Check(File.ReadAllText(path) == "{", "原始损坏文件保留");
        }

        static void WorkSignals()
        {
            Check(CodexLink.Quick(new[]{"--codex"}) && !CodexLink.Quick(new[]{"--codex","extra"}) &&
                !CodexLink.Quick(new[]{"--launch"}) && !CodexLink.Quick(new string[0]),"快捷启动参数固定，不接受目标或外部配置");
            Check(CodexLink.ProxyOnly(new[]{"--chatgpt"}) && !CodexLink.ProxyOnly(null) &&
                !CodexLink.ProxyOnly(new[]{"--chatgpt","--codex"}) && !CodexLink.ProxyOnly(new[]{"--codex"}) &&
                !CodexLink.Quick(new[]{"--chatgpt"}),"普通代理快捷入口与需要授权的远程增强严格分离");
            var addr=Endpoint.Parse("http://127.0.0.1:7890");
            var other=Endpoint.Parse("http://127.0.0.1:7800");
            var rows=new[]{new PortRow {Remote=IPAddress.Loopback,RemotePort=7890,Pid=11},
                new PortRow {Remote=IPAddress.Loopback,RemotePort=7890,Pid=11,Connecting=true},
                new PortRow {Remote=IPAddress.Loopback,RemotePort=7890,Pid=12},
                new PortRow {Remote=IPAddress.Loopback,RemotePort=7890,Pid=12,Listen=true},
                new PortRow {Remote=IPAddress.Loopback,RemotePort=7890,Pid=5},
                new PortRow {Remote=IPAddress.Loopback,RemotePort=7800,Pid=12}};
            var state=CodexLink.Measure(rows,new[]{11},new[]{12},addr);
            Check(state.App==1 && state.Work==1 && state.Running && state.HasWorker,"区分客户端、后台、其他应用和等待建立的连接");
            var outside=rows.Concat(new[]{
                new PortRow {Remote=IPAddress.Parse("203.0.113.8"),RemotePort=443,Pid=11,Connecting=true},
                new PortRow {Remote=IPAddress.Parse("2001:db8::1"),RemotePort=443,Pid=12},
                new PortRow {Remote=IPAddress.Parse("::ffff:127.0.0.1"),RemotePort=443,Pid=12},
                new PortRow {Remote=IPAddress.Parse("192.168.1.80"),RemotePort=443,Pid=20},
                new PortRow {Remote=IPAddress.Parse("203.0.113.8"),RemotePort=443,Pid=11,Listen=true}});
            var mixed=CodexLink.Measure(outside,new[]{11},new[]{12},addr);
            Check(mixed.App==1 && mixed.Work==1 && mixed.OtherTls==1 && mixed.PendingTls==1,
                "同时区分代理、其他 443 连接和握手等待，回环与无关进程不计入");
            Check(CodexLink.Measure(outside,new[]{11},new[]{12},null).PendingTls==1,"Clash 未就绪也能发现其他连接尝试");
            var scoped=rows.Concat(new[]{
                new PortRow {Remote=IPAddress.Parse("198.19.235.4"),RemotePort=443,Pid=11},
                new PortRow {Remote=IPAddress.Parse("198.19.235.8"),RemotePort=443,Pid=12,Connecting=true},
                new PortRow {Remote=IPAddress.Parse("198.19.234.4"),RemotePort=443,Pid=11}});
            var routed=CodexLink.Measure(scoped,new[]{11},new[]{12},addr,true);
            Check(routed.Scoped==1 && routed.PendingScoped==1 && routed.OtherTls==1 && routed.PendingTls==0 &&
                routed.App==1 && routed.Work==1,"域名网卡的连接与端口代理、其他地址分开计数");
            Check(CodexLink.Measure(scoped,new[]{11},new[]{12},addr).Scoped==0,
                "无专用网卡时不能把地址匹配算作域名代理");
            var proxy=new Entry(addr){Owner="verge-mihomo",Listening=true,Pid=77};
            var listener=new PortRow {Local=IPAddress.Loopback,LocalPort=7890,Pid=77,Listen=true};
            Check(CodexLink.Ready(proxy,new[]{listener}) && !CodexLink.Ready(null,new[]{listener}) &&
                !CodexLink.Ready(proxy,new PortRow[0]),"启动前必须核对实际回环监听");
            listener.Pid++;
            Check(!CodexLink.Ready(proxy,new[]{listener}),"同端口进程已变更不得启动");
            listener.Pid--;
            proxy.Owner="other";
            Check(!CodexLink.Ready(proxy,new[]{listener}),"不信任同端口第三方应用");
            Check(CodexLink.Measure(rows,new int[0],new[]{12},other).Work==1 &&
                CodexLink.Measure(rows,new[]{11},new int[0],null).Work==0,"找不到代理时不会显示已连接");
            Check(!CodexLink.CanStart(true,false,false) && !CodexLink.CanStart(false,true,false) &&
                !CodexLink.CanStart(false,false,true) && CodexLink.CanStart(false,false,false),
                "对局、另一操作或待恢复均禁止快速启动");
            Check(!CodexLink.CanLaunch(0,2) && !CodexLink.CanLaunch(1,1) && CodexLink.CanLaunch(0,0),
                "已有桌面进程、进程身份不明均不重复启动");
            var store=@"C:\Program Files\WindowsApps\OpenAI.Codex_1.2.3.4_x64__2p2nqsd0c76g0\app\ChatGPT.exe";
            Check(CodexLink.PackagePath(store,@"C:\Program Files","ChatGPT.exe") &&
                CodexLink.PackagePath(store.Replace("ChatGPT.exe",@"resources\codex.exe"),@"C:\Program Files",@"resources\codex.exe") &&
                !CodexLink.PackagePath(store.Replace("OpenAI.Codex_","OpenAI.Codex_Fake_"),@"C:\Program Files","ChatGPT.exe") &&
                !CodexLink.PackagePath(store.Replace("WindowsApps",@"Tmp\WindowsApps"),@"C:\Program Files","ChatGPT.exe"),
                "精确识别商店版本和后台路径，不把同名程序计入连接");
            var family="OpenAI.Codex_2p2nqsd0c76g0";
            var fields=Encoding.Unicode.GetBytes(family+"\0"+family+"!App\0"+store+"\0"+"0\0");
            var data=new byte[12+fields.Length];
            BitConverter.GetBytes(0x8000001bU).CopyTo(data,0);
            BitConverter.GetBytes((ushort)(data.Length-8)).CopyTo(data,4);
            fields.CopyTo(data,12);
            Check(CodexLink.MatchAlias(data,data.Length,store) && !CodexLink.MatchAlias(data,data.Length-1,store) &&
                !CodexLink.MatchAlias(data,data.Length,store+".fake"),"商店别名校验路径和记录长度");
            data[0]=0;
            Check(!CodexLink.MatchAlias(data,data.Length,store),"普通文件或其他重解析记录不能作为正式别名");
        }

        static void LaunchAndObserve(string temp)
        {
            var file = typeof(CoreTests).Assembly.Location;
            var app = AppItem.Create("test", file, true);
            var chosen = Endpoint.Parse("http://127.0.0.1:7890");
            var old = Environment.GetEnvironmentVariable("HTTPS_PROXY");
            var result = Launcher.Prepare(app, chosen);
            Check(!result.UseShellExecute && result.FileName == file && result.Arguments.Contains("--proxy-server=" + chosen.Url), "Chromium 启动参数和本地路径分开");
            Check(result.EnvironmentVariables["HTTP_PROXY"] == chosen.Url &&
                  result.EnvironmentVariables["HTTPS_PROXY"] == chosen.Url &&
                  result.EnvironmentVariables["ALL_PROXY"] == chosen.Url &&
                  result.EnvironmentVariables["NO_PROXY"].Contains("127.0.0.1"), "只为子进程注入代理并保留回环例外");
            Check(Environment.GetEnvironmentVariable("HTTPS_PROXY") == old, "父进程环境不变");
            var secure=CodexLink.Prepare(file,chosen);
            Check(secure.Arguments.Contains("--proxy-server="+chosen.Url) && secure.Arguments.Contains("--disable-quic") &&
                secure.Arguments.Contains("--force-webrtc-ip-handling-policy=disable_non_proxied_udp") &&
                secure.EnvironmentVariables["NODE_USE_ENV_PROXY"]=="1" &&
                secure.EnvironmentVariables["HTTPS_PROXY"]==chosen.Url && secure.EnvironmentVariables["ALL_PROXY"]==chosen.Url &&
                secure.EnvironmentVariables["NO_PROXY"]=="localhost,127.0.0.1,::1,[::1],.localhost",
                "ChatGPT 专用入口限制非代理 UDP，并为后台提供本机 HTTP 代理");
            Check(!result.Arguments.Contains("disable-quic") && !result.Arguments.Contains("webrtc"),"不调整其他应用的网络参数");
            Refuse(()=>CodexLink.Prepare(file,Endpoint.Parse("http://192.168.1.1:7890")),"不允许将专用启动入口指向远程代理");
            Refuse(()=>CodexLink.Prepare(file,null),"缺少本机 Clash 时不降级为直连");
            var marker = Path.Combine(temp, "verified.txt");
            Check(Catalog.KnownChromium(@"C:\Apps\msedge.exe") && !Catalog.KnownChromium(@"C:\Apps\user.exe"), "常见应用的推荐传递方式");
            Check(Catalog.ProcessName(AppItem.Create("chat",@"C:\Apps\chatgpt-desktop.exe",true)) == "ChatGPT","商店别名映射到实际进程");
            result.EnvironmentVariables["PROXYDOCK_TEST_MARKER"] = marker;
            using (var child = Process.Start(result))
                Check(child.WaitForExit(6000) && child.ExitCode == 0 && File.ReadAllText(marker) == "ok", "真实子进程读取指定参数与环境");
            app.Chromium = false;
            Check(Launcher.Prepare(app, chosen).Arguments == "", "通用模式不传浏览器参数");
            var wrong = new Entry(chosen) { Owner="other",Listening=true };
            wrong.Sources.Add("Clash 配置");
            Check(!Launcher.MatchesOwner(wrong), "阻止被其他进程占用的 Clash 配置端口");
            wrong.Manual = true;
            Check(Launcher.MatchesOwner(wrong), "用户另行登记的固定入口可明确选择");
            app.Route = Routes.Inherit;
            var inherit = Launcher.Prepare(app, null);
            Check(inherit.Arguments == "" && inherit.EnvironmentVariables["HTTPS_PROXY"] == old, "遵循原设置不覆盖环境");
            app.Route = Routes.Auto;
            Refuse(() => Launcher.Prepare(app, null), "推荐入口丢失时不回退到无代理启动");
            app.Route = "http://127.0.0.1:7891";
            Refuse(() => Launcher.Prepare(app, chosen), "拒绝用另一地址替代固定绑定");
        }

        static void DesktopActions(string temp)
        {
            string file = typeof(CoreTests).Assembly.Location;
            var one = AppItem.Create("ProxyDock test",file,false);
            var another = AppItem.Create("Another name",file.ToUpperInvariant(),true);
            var merged = Catalog.Combine(new [] {one},new [] {another});
            Check(merged.Count==1 && merged[0]==one,"按程序路径合并窗口，保留已有分配");
            string a = Launcher.WriteShortcut(one,temp);
            string b = Launcher.WriteShortcut(one,temp);
            Check(File.Exists(Path.Combine(temp,a)) && File.Exists(Path.Combine(temp,b)) && a!=b,"专属快捷方式不覆盖同名文件");
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
            dynamic link = shell.CreateShortcut(Path.Combine(temp,a));
            try
            {
                Check(String.Equals((string)link.TargetPath,file,StringComparison.OrdinalIgnoreCase) &&
                      (string)link.Arguments=="--launch " + one.Id, "快捷方式只传保存的分配标识");
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link);
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
            var state = new Snapshot();
            var assigned = AppItem.Create("new",file,true);
            assigned.Route="http://127.0.0.1:10001";
            Refuse(()=>Launcher.Run(assigned,state),"找不到固定代理时阻止启动");
            state.Entries.Add(new Entry(Endpoint.Parse(assigned.Route)));
            Refuse(()=>Launcher.Run(assigned,state),"本地端口没有监听时阻止启动");
        }

        static void ChildForwards()
        {
            // 使用本机自带的 curl 作为通用程序。域名保留给测试使用，只有回环替身会返回指定应答。
            string binary = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"curl.exe");
            if (!File.Exists(binary)) { Console.WriteLine("SKIP  missing Windows curl.exe"); return; }
            var server = new TcpListener(IPAddress.Loopback,0);
            server.Start();
            try
            {
                int port = ((IPEndPoint)server.LocalEndpoint).Port;
                var route = Endpoint.Parse("http://127.0.0.1:"+port);
                var app = AppItem.Create("curl",binary,false);
                app.Route = route.Url;
                var info = Launcher.Prepare(app,route);
                info.Arguments = "--disable --silent --max-time 4 http://proxydock.invalid/health";
                info.RedirectStandardOutput = true;
                info.CreateNoWindow = true;
                var receipt = Task.Run(delegate {
                    using (var conn = server.AcceptTcpClient())
                    using (var stream = conn.GetStream())
                    {
                        stream.ReadTimeout = 4000;
                        byte[] bytes = new byte[2048];
                        int n=stream.Read(bytes,0,bytes.Length);
                        bool forwarded=Encoding.ASCII.GetString(bytes,0,n).StartsWith("GET http://proxydock.invalid/health HTTP/");
                        byte[] response = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 4\r\nConnection: close\r\n\r\npass");
                        stream.Write(response,0,response.Length);
                        return forwarded;
                    }
                });
                using (var child = Process.Start(info))
                {
                    Check(child.WaitForExit(6500) && child.ExitCode==0 && child.StandardOutput.ReadToEnd()=="pass" &&
                         receipt.Wait(1500) && receipt.Result, "真实 Windows curl 子进程根据环境分配向回环代理发出请求");
                }
            }
            finally { server.Stop(); }
        }

        static void Loopback()
        {
            foreach (var scheme in new [] { "http", "socks5", "broken" })
            {
                var server = new TcpListener(IPAddress.Loopback, 0);
                server.Start();
                try
                {
                    int port = ((IPEndPoint)server.LocalEndpoint).Port;
                    var ep = Endpoint.Parse((scheme == "socks5" ? "socks5" : "http") + "://127.0.0.1:" + port);
                    Check(Ports.Read().Any(r => r.Listen && r.LocalPort == port && r.Pid == Process.GetCurrentProcess().Id), "系统监听表识别回环端口及归属");
                    var reply = Task.Run(delegate {
                        using (var client = server.AcceptTcpClient())
                        using (var stream = client.GetStream())
                        {
                            stream.ReadTimeout = 3500;
                            var bytes = new byte[1024];
                            int read = stream.Read(bytes, 0, bytes.Length);
                            byte[] answer;
                            if (scheme == "socks5" && read > 0 && bytes[0] == 5) answer = new byte[] { 5, 0 };
                            else if (scheme == "http" && Encoding.ASCII.GetString(bytes, 0, read).StartsWith("OPTIONS * "))
                                answer = Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\n\r\n");
                            else answer = Encoding.ASCII.GetBytes("hello\r\n");
                            stream.Write(answer, 0, answer.Length);
                        }
                    });
                    var probe = Probe.Check(ep);
                    reply.GetAwaiter().GetResult();
                    Check(probe.Ok == (scheme != "broken"), "协议探测 " + scheme);
                }
                finally { server.Stop(); }
            }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            string marker = Environment.GetEnvironmentVariable("PROXYDOCK_TEST_MARKER");
            if (marker != null)
            {
                if (Environment.GetEnvironmentVariable("HTTP_PROXY") != "http://127.0.0.1:7890" ||
                    !args.Contains("--proxy-server=http://127.0.0.1:7890")) return 21;
                using (var f = new FileStream(marker, FileMode.CreateNew, FileAccess.Write)) f.Write(new byte[] {111,107},0,2);
                return 0;
            }
            string temp = Path.Combine(Path.GetTempPath(), "ProxyDock-Test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                Addresses();
                Persistence(temp);
                LaunchAndObserve(temp);
                WorkSignals();
                DesktopActions(temp);
                ChildForwards();
                Loopback();
                Console.WriteLine("PASS " + count);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { Directory.Delete(temp, true); }
        }
    }
}

using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ProxyDock
{
    internal sealed class PortRow
    {
        public bool Listen, Connecting;
        public int Pid, LocalPort, RemotePort;
        public IPAddress Local, Remote;

        public bool ListeningOnV4(int port)
        {
            return Listen && LocalPort == port && (Local.Equals(IPAddress.Loopback) || Local.Equals(IPAddress.Any));
        }

        public bool Accepts(Endpoint ep)
        {
            if (!Listen || !ep.Local || ep.Port != LocalPort) return false;
            if (ep.Host == "localhost") return Local.Equals(IPAddress.Loopback) || Local.Equals(IPAddress.IPv6Loopback) ||
                Local.Equals(IPAddress.Any) || Local.Equals(IPAddress.IPv6Any);
            var host = IPAddress.Parse(ep.Host);
            return Local.AddressFamily == host.AddressFamily &&
                (Local.Equals(host) || Local.Equals(IPAddress.Any) || Local.Equals(IPAddress.IPv6Any));
        }

        public bool Targets(Endpoint ep)
        {
            if (Listen || RemotePort != ep.Port) return false;
            if (ep.Host == "localhost") return Remote.Equals(IPAddress.Loopback) || Remote.Equals(IPAddress.IPv6Loopback);
            IPAddress address;
            return IPAddress.TryParse(ep.Host, out address) && address.Equals(Remote);
        }
    }

    internal static class Ports
    {
        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        static extern uint GetExtendedTcpTable([Out] byte[] data, ref int size, bool sort, int family, int table, uint reserved);

        static int Port(byte[] data, int index) { return (data[index] << 8) | data[index + 1]; }
        static IPAddress Address(byte[] data, int index, int length)
        {
            var bytes = new byte[length];
            Buffer.BlockCopy(data, index, bytes, 0, length);
            return new IPAddress(bytes);
        }

        // Windows 提供的 TCP_TABLE_OWNER_PID_ALL。默认只取监听和已建立的连接。远程增强另查等待握手的连接，不读取数据包。
        static List<PortRow> ReadFamily(int family,bool pending)
        {
            bool v6 = family == 23;
            int length = v6 ? 56 : 24;
            int size = 0;
            byte[] bytes = null;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                uint status = GetExtendedTcpTable(bytes, ref size, false, family, 5, 0);
                if (status == 0 && bytes != null) break;
                if (status != 122 || size < 4 || size > 32 * 1024 * 1024 || attempt == 4)
                    throw new IOException("无法读取系统 TCP 表。");
                size += 8192;
                bytes = new byte[size];
            }
            var result = new List<PortRow>();
            int count = BitConverter.ToInt32(bytes, 0);
            if (count < 0 || count > (bytes.Length - 4) / length) throw new IOException("系统 TCP 表长度有误。");
            for (int i = 0, offset = 4; i < count; i++, offset += length)
            {
                int state = BitConverter.ToInt32(bytes, offset + (v6 ? 48 : 0));
                if (state != 2 && state != 5 && !(pending && state==3)) continue;
                result.Add(new PortRow {
                    Listen = state == 2, Connecting = state == 3,
                    Pid = BitConverter.ToInt32(bytes, offset + (v6 ? 52 : 20)),
                    LocalPort = Port(bytes, offset + (v6 ? 20 : 8)),
                    RemotePort = Port(bytes, offset + (v6 ? 44 : 16)),
                    Local = Address(bytes, offset + (v6 ? 0 : 4), v6 ? 16 : 4),
                    Remote = Address(bytes, offset + (v6 ? 24 : 12), v6 ? 16 : 4)
                });
            }
            return result;
        }

        public static List<PortRow> Read() { return Read(false); }
        internal static List<PortRow> Read(bool pending)
        {
            var rows = ReadFamily(2,pending);
            if (Socket.OSSupportsIPv6) rows.AddRange(ReadFamily(23,pending));
            return rows;
        }

        public static string Owner(int pid)
        {
            try { using (var p = Process.GetProcessById(pid)) return p.ProcessName; }
            catch { return ""; }
        }
    }

    internal sealed class Snapshot
    {
        internal CodexLink Codex;
        public List<Entry> Entries = new List<Entry>();
        public List<PortRow> Rows = new List<PortRow>();
        public bool SystemProxy, Pac, Skipped, Partial, PortsUnavailable;
        internal bool GameRunning,SteamViaClash,DomainAdapter;
        // 仅给首页提供提示。只统计到本机推荐入口的已建立连接，不据此判断 UDP 加速或授予启动权限。
        internal void ObserveGame(Func<string,bool> running,Func<int,string> owner)
        {
            GameRunning=WindowsNetwork.KnownGame(running);
            var entry=Recommended;
            SteamViaClash=!PortsUnavailable && entry!=null && entry.Endpoint.Local &&
                Rows.Where(r=>!r.Connecting && r.Targets(entry.Endpoint)).Select(r=>r.Pid).Distinct()
                    .Any(pid=>String.Equals(owner(pid),"steam",StringComparison.OrdinalIgnoreCase));
        }
        public DateTime Time;
        public Entry Recommended { get { return Discovery.Recommend(Entries); } }
        public Entry Resolve(string route)
        {
            if (route == Routes.Auto) return Recommended;
            if (route == Routes.Inherit) return null;
            return Entries.FirstOrDefault(e => e.Endpoint.Url == route);
        }
    }

    internal sealed class ListenerHint
    {
        public string Owner;
        public string Authority;
        public override string ToString() { return Owner + "     " + Authority; }
    }

    internal static class Discovery
    {
        [StructLayout(LayoutKind.Sequential)]
        struct ProxyInfo
        {
            public uint AccessType;
            public IntPtr Server, Bypass;
        }

        [DllImport("winhttp.dll", ExactSpelling = true)]
        static extern bool WinHttpGetDefaultProxyConfiguration(out ProxyInfo info);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern IntPtr GlobalFree(IntPtr block);

        static void WinHttp(Snapshot snapshot)
        {
            ProxyInfo info;
            if (!WinHttpGetDefaultProxyConfiguration(out info)) return;
            try
            {
                if (info.AccessType != 3 || info.Server == IntPtr.Zero) return;
                string server = Marshal.PtrToStringUni(info.Server);
                var entries = WindowsAddresses(server).ToArray();
                if (entries.Length == 0) snapshot.Skipped = true;
                foreach (var ep in entries) Merge(snapshot.Entries, ep, "WinHTTP", null, false);
            }
            finally
            {
                if (info.Server != IntPtr.Zero) GlobalFree(info.Server);
                if (info.Bypass != IntPtr.Zero) GlobalFree(info.Bypass);
            }
        }

        static readonly string[] OtherClients = { "sing-box", "xray", "v2ray", "v2rayN", "xray-core",
            "sing-box-client", "shadowsocks", "ss-local", "sslocal", "shadowsocks-libev", "privoxy",
            "gost", "trojan", "hysteria", "hysteria2", "hiddify-core", "nekoray_core", "anytls", "naive" };
        internal static bool ProxyProcess(string owner)
        {
            return Clash(owner) || OtherClients.Contains(owner,StringComparer.OrdinalIgnoreCase);
        }

        // 只显示进程提供的线索，不猜测协议，也不连接端口。管理端口经常和代理入口属于同一进程。
        internal static List<ListenerHint> Suggestions(IEnumerable<PortRow> rows, Func<int,string> processName)
        {
            var items = new List<ListenerHint>();
            var names = new Dictionary<int,string>();
            foreach (var row in rows.Where(r=>r.Listen && r.Pid>0 && r.LocalPort>0))
            {
                var address = row.Local;
                if (address.Equals(IPAddress.Any)) address = IPAddress.Loopback;
                if (address.Equals(IPAddress.IPv6Any)) address = IPAddress.IPv6Loopback;
                if (!IPAddress.IsLoopback(address)) continue;
                string name;
                if (!names.TryGetValue(row.Pid, out name))
                {
                    name = processName(row.Pid);
                    names[row.Pid] = name;
                }
                if (!ProxyProcess(name)) continue;
                var authority = new IPEndPoint(address, row.LocalPort).ToString();
                if (items.Any(i => i.Authority == authority)) continue;
                items.Add(new ListenerHint { Owner=name, Authority=authority });
            }
            return items.OrderBy(i=>i.Owner).ThenBy(i=>i.Authority).Take(80).ToList();
        }

        const string UserSettings = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        static readonly string[] Kernels = { "clash", "clash-win64", "clash-meta", "clash-core", "clash-premium",
            "mihomo", "verge-mihomo", "verge-mihomo-alpha", "clash-windows-amd64", "clash-meta-windows-amd64",
            "mihomo-windows-amd64", "clash-meta-alpha" };
        public static bool Clash(string name)
        {
            return !String.IsNullOrEmpty(name) && Kernels.Contains(name, StringComparer.OrdinalIgnoreCase);
        }

        public static Entry Recommend(IEnumerable<Entry> entries)
        {
            return entries.Where(e => e.Listening && e.Endpoint.Local && e.Endpoint.Scheme == "http"
                    && Clash(e.Owner) && e.Endpoint.Host != "localhost"
                    && (e.Sources.Contains("Clash 配置") || e.Sources.Contains("Windows")))
                .OrderByDescending(e => e.ConfiguredPort)
                .ThenByDescending(e => e.Sources.Contains("Windows"))
                .ThenByDescending(e => e.Endpoint.Host == "127.0.0.1")
                .ThenBy(e => e.Endpoint.Port).FirstOrDefault();
        }

        public static Entry Merge(List<Entry> list, Endpoint endpoint, string source, string label, bool manual)
        {
            if (endpoint == null) return null;
            var entry = list.FirstOrDefault(e => e.Endpoint.Url == endpoint.Url);
            if (entry == null) { entry = new Entry(endpoint); list.Add(entry); }
            if (!entry.Sources.Contains(source)) entry.Sources.Add(source);
            if (!String.IsNullOrEmpty(label) && (!entry.Manual || manual)) entry.Label = label;
            entry.Manual |= manual;
            return entry;
        }

        public static IEnumerable<Endpoint> WindowsAddresses(string raw)
        {
            if (String.IsNullOrWhiteSpace(raw) || raw.Length > 4096) yield break;
            var formatted = Regex.Replace(raw, @"[ \t]+(?=(?:http|https|socks5?)=)", ";", RegexOptions.IgnoreCase);
            foreach (var part in formatted.Split(';'))
            {
                string address = part.Trim();
                int split = address.IndexOf('=');
                if (split >= 0)
                {
                    string type = address.Substring(0, split).Trim().ToLowerInvariant();
                    if (type != "http" && type != "https" && type != "socks" && type != "socks5") continue;
                    address = address.Substring(split + 1).Trim();
                    if (type == "socks" && !address.StartsWith("socks5://",StringComparison.OrdinalIgnoreCase)) continue;
                    if (type == "socks5" && !address.Contains("://")) address = "socks5://" + address;
                    if (type == "socks5" && !address.StartsWith("socks5://",StringComparison.OrdinalIgnoreCase)) continue;
                }
                var ep = Endpoint.Parse(address);
                if (ep != null) yield return ep;
            }
        }

        static void Windows(Snapshot snapshot)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(UserSettings))
            {
                if (key == null) return;
                snapshot.SystemProxy = Object.Equals(key.GetValue("ProxyEnable"), 1);
                snapshot.Pac = !String.IsNullOrEmpty(key.GetValue("AutoConfigURL") as string);
                if (!snapshot.SystemProxy) return;
                string value = key.GetValue("ProxyServer") as string;
                if (value == null) { snapshot.Skipped = true; return; }
                foreach (string part in value.Split(';'))
                {
                    if (String.IsNullOrWhiteSpace(part)) continue;
                    var endpoints = WindowsAddresses(part).ToArray();
                    if (endpoints.Length == 0) snapshot.Skipped = true;
                    foreach (var ep in endpoints) Merge(snapshot.Entries, ep, "Windows", null, false);
                }
            }
        }

        static void Variables(Snapshot snapshot)
        {
            foreach (var level in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User,
                EnvironmentVariableTarget.Machine })
            {
                foreach (string name in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" })
                {
                    string value = Environment.GetEnvironmentVariable(name, level);
                    if (String.IsNullOrWhiteSpace(value)) continue;
                    var ep = Endpoint.Parse(value);
                    if (ep == null) snapshot.Skipped = true;
                    else Merge(snapshot.Entries, ep, "环境变量", null, false);
                }
            }
        }

        static readonly Regex ConfigKey = new Regex(
            @"\A(mixed-port|port|socks-port):[ \t]*['""]?([0-9]{1,5})['""]?[ \t]*(?:#.*)?\z",
            RegexOptions.CultureInvariant);

        internal static void ExtractPorts(TextReader reader, Snapshot snapshot, string label)
        {
            // 限定顶层入口字段。遇到节点、策略组等区段即停止，不反序列化整份配置。
            for (int i = 0; i < 96; i++)
            {
                string line = reader.ReadLine();
                if (line == null || line.Length > 4096 || Regex.IsMatch(line,
                    @"^(proxies|proxy-providers|proxy-groups|rules|rule-providers):")) break;
                var match = ConfigKey.Match(line);
                if (!match.Success) continue;
                string scheme = match.Groups[1].Value == "socks-port" ? "socks5" : "http";
                var endpoint = Endpoint.Parse(scheme + "://127.0.0.1:" + match.Groups[2].Value);
                if (endpoint == null) continue;
                var entry = Merge(snapshot.Entries, endpoint, "Clash 配置", label, false);
                if (match.Groups[1].Value == "mixed-port") entry.ConfiguredPort = true;
            }
        }

        static void Config(Snapshot snapshot, string folder, string file, string label)
        {
            var full = Path.Combine(folder, file);
            if (!File.Exists(full)) return;
            var info = new FileInfo(full);
            if (info.Length > 32 * 1024 * 1024 || (info.Attributes & FileAttributes.ReparsePoint) != 0) return;
            using (var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(fs, Encoding.UTF8)) ExtractPorts(reader, snapshot, label);
        }

        static void Attempt(Snapshot s, Action action)
        {
            try { action(); }
            catch (Exception) { s.Partial = true; }
        }

        internal static Snapshot ForDashboard(Settings settings)
        {
            var result=Find(settings);
            Attempt(result,()=>result.ObserveGame(WindowsNetwork.HasProcess,Ports.Owner));
            return result;
        }

        public static Snapshot Find(Settings settings)
        {
            var s = new Snapshot();
            Attempt(s, () => Windows(s));
            Attempt(s, () => WinHttp(s));
            Attempt(s, () => Variables(s));
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!String.IsNullOrEmpty(roaming))
            {
                Attempt(s, () => Config(s, roaming, @"io.github.clash-verge-rev.clash-verge-rev\clash-verge.yaml", "Clash Verge"));
                Attempt(s, () => Config(s, roaming, @"io.github.zzzgydi.clash-verge\clash-verge.yaml", "Clash Verge"));
            }
            if (!String.IsNullOrEmpty(home))
            {
                Attempt(s, () => Config(s, home, @".config\clash\config.yaml", "Clash"));
                Attempt(s, () => Config(s, home, @".config\mihomo\config.yaml", "Mihomo"));
            }
            foreach (var item in settings.Manual) Merge(s.Entries, Endpoint.Parse(item.Url), "手动", item.Label, true);
            foreach (var item in settings.Apps)
            {
                var ep = Endpoint.Parse(item.Route);
                if (ep != null && !s.Entries.Any(e => e.Endpoint.Url == ep.Url))
                    Merge(s.Entries, ep, "已分配", null, false);
            }
            List<PortRow> observed=null;
            try
            {
                observed=Ports.Read(true);
                s.Rows=observed.Where(r=>!r.Connecting).ToList();
            }
            catch { s.PortsUnavailable = true; }
            foreach (var entry in s.Entries)
            {
                var row = s.Rows.FirstOrDefault(r => r.Accepts(entry.Endpoint));
                if (row == null) continue;
                entry.Listening = true;
                entry.Pid = row.Pid;
                entry.Owner = Ports.Owner(row.Pid);
            }
            var best = s.Recommended;
            s.Entries = s.Entries.OrderByDescending(e => e == best).ThenByDescending(e => e.Listening)
                .ThenBy(e => e.Name).ThenBy(e => e.Endpoint.Port).ToList();
            s.Time = DateTime.Now;
            // 观测失败不改变代理选择或程序启动权限。
            if(best!=null && best.Owner=="verge-mihomo")Attempt(s,()=>s.DomainAdapter=WindowsNetwork.DomainAdapter());
            if(!s.PortsUnavailable)Attempt(s,()=>s.Codex=CodexLink.Read(s,observed));
            return s;
        }
    }

    internal sealed class Probe
    {
        public bool Ok;
        public string Message;
        static Probe Result(bool ok, string message) { return new Probe { Ok = ok, Message = message }; }

        // 仅在用户手动验证时询问入口本身，不发送网页请求、不发送账号或代理凭据。
        public static Probe Check(Endpoint endpoint)
        {
            try
            {
                string host = endpoint.Host;
                if (host == "localhost")
                {
                    bool v4 = Ports.Read().Any(row=>row.ListeningOnV4(endpoint.Port));
                    host = v4 ? "127.0.0.1" : "::1";
                }
                using (var client = new TcpClient(host.Contains(":") ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork))
                {
                    client.NoDelay = true;
                    client.ReceiveTimeout = client.SendTimeout = 2500;
                    var connect = client.ConnectAsync(host, endpoint.Port);
                    if (!connect.Wait(3000)) return Result(false, "连接超时");
                    Stream stream = client.GetStream();
                    if (endpoint.Scheme == "https")
                    {
                        var tls = new SslStream(stream, false);
                        stream = tls;
                        var handshake = tls.AuthenticateAsClientAsync(endpoint.Host);
                        if (!handshake.Wait(3500)) return Result(false, "TLS 握手超时");
                    }
                    using (stream)
                    {
                        if (endpoint.Scheme == "socks5")
                        {
                            stream.Write(new byte[] { 5, 1, 0 }, 0, 3);
                            if (stream.ReadByte() != 5) return Result(false, "入口未返回 SOCKS5 应答");
                            return stream.ReadByte() == 0 ? Result(true, "SOCKS5 握手成功") : Result(false, "未接受免认证连接");
                        }
                        byte[] request = Encoding.ASCII.GetBytes(
                            "OPTIONS * HTTP/1.1\r\nHost: localhost\r\nMax-Forwards: 0\r\nConnection: close\r\n\r\n");
                        stream.Write(request, 0, request.Length);
                        var buffer = new byte[128];
                        int total = 0;
                        var elapsed = Stopwatch.StartNew();
                        while (total < buffer.Length && total < 16 && elapsed.ElapsedMilliseconds < 2700)
                        {
                            int n = stream.Read(buffer, total, buffer.Length - total);
                            if (n < 1) break;
                            total += n;
                        }
                        var response = Regex.Match(Encoding.ASCII.GetString(buffer, 0, total),
                            @"^HTTP/1\.[01] ([1-5][0-9][0-9])(?:[ \r\n]|$)");
                        if (!response.Success) return Result(false, "未收到可识别的 HTTP 应答");
                        string status = response.Groups[1].Value;
                        if (status == "407") return Result(false, "代理要求身份验证 (407)");
                        return Result(true, "入口回应 HTTP " + status + "，尚未验证转发");
                    }
                }
            }
            catch (Exception e)
            {
                if (e.GetBaseException() is AuthenticationException) return Result(false, "TLS 证书或握手校验失败");
                return Result(false, "无法连接，请检查地址、协议与软件状态");
            }
        }
    }
}

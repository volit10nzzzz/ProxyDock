using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ProxyDock
{
    // 只读系统快照。临时网卡归 Clash 管理，额外的单地址租约只能由单独授权的进程操作。
    internal static class WindowsNetwork
    {
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        static extern uint GetIpForwardTable2(ushort family,out IntPtr table);
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        static extern void FreeMibTable(IntPtr table);

        static IPAddress Addr(byte[] data,int offset)
        {
            int family=BitConverter.ToUInt16(data,offset);
            if(family==2) return new IPAddress(data.Skip(offset+4).Take(4).ToArray());
            if(family==23) return new IPAddress(data.Skip(offset+8).Take(16).ToArray());
            throw new RemoteFault("系统返回未知的路由地址类型。");
        }

        // Windows x64 MIB_IPFORWARD_ROW2。NET_LUID 后紧跟接口索引和 IP_ADDRESS_PREFIX。
        internal static NetworkPath Row(byte[] data)
        {
            RemoteFault.Require(data.Length==104,"路由表布局不受支持。");
            int number=BitConverter.ToInt32(data,8);
            var destination=Addr(data,12);
            var next=Addr(data,44);
            RemoteFault.Require(number>0 && destination.AddressFamily==next.AddressFamily,"路由表记录异常。");
            return new NetworkPath(destination+"/"+data[40],number,next.ToString(),BitConverter.ToInt32(data,84),
                BitConverter.ToUInt64(data,0),BitConverter.ToInt32(data,88),BitConverter.ToUInt32(data,76),
                // 自动配置地址是接口属性，系统可自行回填。只拒绝回环、发布或永久路由。
                data[92]!=0 || data[94]!=0 || data[95]!=0);
        }

        static List<NetworkPath> Routes()
        {
            RemoteFault.Require(Environment.Is64BitProcess,"远程增强需要 64 位 Windows 进程。");
            IntPtr ptr;
            if(GetIpForwardTable2(0,out ptr)!=0 || ptr==IntPtr.Zero) throw new RemoteFault("Windows 路由读取失败。");
            try
            {
                var paths=new List<NetworkPath>();
                int size=Marshal.ReadInt32(ptr);
                RemoteFault.Require(size>0 && size<65536,"Windows 路由条目数量异常。");
                var raw=new byte[104];
                for(int i=0;i<size;i++)
                {
                    Marshal.Copy(IntPtr.Add(ptr,8+i*104),raw,0,raw.Length);
                    paths.Add(Row(raw));
                }
                return paths;
            }
            finally { FreeMibTable(ptr); }
        }

        internal static bool HasProcess(string name)
        {
            var ps=Process.GetProcessesByName(name);
            foreach(var p in ps) p.Dispose();
            return ps.Length>0;
        }

        [DllImport("shell32.dll",ExactSpelling=true)]
        static extern int SHQueryUserNotificationState(out int state);

        [StructLayout(LayoutKind.Sequential)]
        struct Point { public int X,Y; }
        [StructLayout(LayoutKind.Sequential)]
        struct Rect { public Point TopLeft,BottomRight; }
        [StructLayout(LayoutKind.Sequential)]
        struct MonitorInfo { public int Size; public Rect Bounds,Work; public int Flags; }
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int GetClassNameW(IntPtr window,System.Text.StringBuilder name,int count);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window,out Rect rect);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window,ref Point point);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
        [DllImport("user32.dll",ExactSpelling=true)]
        static extern bool GetMonitorInfoW(IntPtr monitor,ref MonitorInfo info);

        internal static bool ExcludeShell(string name)
        {
            return name=="Progman" || name=="WorkerW" || name=="Shell_TrayWnd" || name=="Shell_SecondaryTrayWnd";
        }

        internal static bool CoversScreen(int x,int y,int right,int bottom,int mx,int my,int mr,int mb)
        {
            return mr>mx && mb>my && x<=mx && y<=my && right>=mr && bottom>=mb;
        }

        static bool FullScreen()
        {
            // 只核对前台客户区和该显示器边界，不读取窗口标题与内容。任务栏、桌面及自身不算游戏。
            var window=GetForegroundWindow();
            if(window==IntPtr.Zero || window==GetDesktopWindow() || window==GetShellWindow())return false;
            uint pid;
            if(GetWindowThreadProcessId(window,out pid)==0)return true;
            using(var self=Process.GetCurrentProcess())if(pid==self.Id)return false;
            var name=new System.Text.StringBuilder(256);
            if(GetClassNameW(window,name,name.Capacity)>0 && ExcludeShell(name.ToString()))return false;
            var monitor=MonitorFromWindow(window,0);
            var info=new MonitorInfo { Size=Marshal.SizeOf(typeof(MonitorInfo)) };
            Rect r;
            if(monitor==IntPtr.Zero || !GetMonitorInfoW(monitor,ref info) || !GetClientRect(window,out r) ||
                !ClientToScreen(window,ref r.TopLeft) || !ClientToScreen(window,ref r.BottomRight))return true;
            var b=info.Bounds;
            return CoversScreen(r.TopLeft.X,r.TopLeft.Y,r.BottomRight.X,r.BottomRight.Y,
                b.TopLeft.X,b.TopLeft.Y,b.BottomRight.X,b.BottomRight.Y);
        }

        internal static bool BlockStart(int state,bool knownGame)
        {
            // 普通全屏应用也会返回“忙碌”。它只能禁止自动重建，不能据此断定用户在游戏。
            return knownGame || (state!=2 && state!=5);
        }

        internal static bool KnownGame(Func<string,bool> running)
        {
            // 大厅和加速器可以常驻。只匹配实际的对局进程，切到桌面时也保留保护。
            return running("League of Legends") || running("r5apex") || running("r5apex_dx12");
        }

        static void Activity(NetworkView view)
        {
            int state;
            try
            {
                if(SHQueryUserNotificationState(out state)!=0)state=0;
                view.Busy=BlockStart(state,KnownGame(HasProcess)) || FullScreen();
                view.Hold=view.Busy || state!=5;
            }
            catch { view.Busy=view.Hold=true; }
        }

        internal static bool ProtectedActivity()
        {
            var view=new NetworkView();
            Activity(view);
            return view.Busy;
        }

        internal static bool DomainAdapter()
        {
            return NetworkInterface.GetAllNetworkInterfaces().Any(a=>
                a.Name.Equals("PD-ChatGPT",StringComparison.OrdinalIgnoreCase) &&
                a.OperationalStatus==OperationalStatus.Up &&
                a.GetIPProperties().UnicastAddresses.Any(ip=>ip.Address.ToString()=="198.19.235.1"));
        }

        static HashSet<int> Clients()
        {
            int all;
            var ids=CodexLink.Processes(false,out all);
            // 保持“桌面退出即停止”的约定，同时识别随应用安装的后台对同一目标的重试。
            if(ids.Count>0)ids.UnionWith(CodexLink.Processes(true,out all));
            return ids;
        }

        internal static void Connections(NetworkView view,IEnumerable<PortRow> rows,HashSet<int> clients)
        {
            view.ClientRunning=clients.Count>0;
            foreach(var row in rows.Where(r=>!r.Listen))
            {
                var ip=row.Remote.IsIPv4MappedToIPv6?row.Remote.MapToIPv4():row.Remote;
                bool chat=row.RemotePort==443 && clients.Contains(row.Pid);
                if(!row.Connecting || !chat)view.Connected.Add(ip);
                if(chat && !IPAddress.IsLoopback(ip))
                    (row.Connecting?view.ClientAttempts:view.ClientConnections).Add(ip);
            }
        }

        internal static void RecordDns(NetworkView view,string adapterId,IEnumerable<IPAddress> addresses)
        {
            // 只比较真正提供 DNS 的接口。默认出口和目标冲突另按路由表核验。
            var value=String.Join(",",addresses.Select(a=>a.ToString()));
            if(value.Length!=0)view.Dns.Add(adapterId+"|"+value);
        }

        internal static NetworkView Read(string expectedDevice,bool includeTcp)
        {
            var view=new NetworkView();
            var retained=new HashSet<int>();
            view.Routes.AddRange(Routes());
            foreach(var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                bool same=String.Equals(adapter.Name,expectedDevice,StringComparison.OrdinalIgnoreCase);
                if(!same && (Regex.IsMatch(adapter.Name,RemotePlan.DevicePattern,RegexOptions.IgnoreCase) ||
                    adapter.Name.Equals("PD-ChatGPT",StringComparison.OrdinalIgnoreCase)))
                    view.OtherEnhancement=true;
                var p=adapter.GetIPProperties();
                var dns=p.DnsAddresses.Select(a=>a.ToString().Split('%')[0].ToLowerInvariant()).ToArray();
                if(same)
                {
                    int number=p.GetIPv4Properties().Index;
                    RemoteFault.Require(view.DeviceIndex==0 && number>0 &&
                        (!adapter.Supports(NetworkInterfaceComponent.IPv6) || p.GetIPv6Properties().Index==number),
                        "临时网卡标记冲突，或 IPv4 与 IPv6 接口不一致。");
                    view.DeviceIndex=number;
                    var standard=new[]{"fec0:0:0:ffff::1","fec0:0:0:ffff::2","fec0:0:0:ffff::3"};
                    view.UnexpectedDns=dns.Length>0 && !new HashSet<string>(standard).SetEquals(dns);
                    continue;
                }
                RecordDns(view,adapter.Id,p.DnsAddresses);
                if(adapter.OperationalStatus==OperationalStatus.Up)
                {
                    if(adapter.Supports(NetworkInterfaceComponent.IPv4)) retained.Add(p.GetIPv4Properties().Index);
                    if(adapter.Supports(NetworkInterfaceComponent.IPv6)) retained.Add(p.GetIPv6Properties().Index);
                }
            }
            RemoteFault.Require(view.Routes.Any(p=>p.Length==0 && retained.Contains(p.Index)),"默认出口未就绪。");
            if(includeTcp)
            {
                Connections(view,Ports.Read(true),Clients());
                Activity(view);
            }
            view.Accelerator=HasProcess("uu") || HasProcess("uu_neths_helper");
            return view;
        }

        // 只解析固定主机；不请求网页，不加载账号，不允许从启动参数指定地址。
        internal static string[] Resolve()
        {
            try
            {
                var lookup=Dns.GetHostAddressesAsync(RemotePlan.Domain);
                if(lookup.Wait(4300))return lookup.Result.Select(ip=>ip.ToString()).ToArray();
            }
            catch(AggregateException) { }
            throw new RemoteFault("暂时无法解析 chatgpt.com，请检查网络后重试。");
        }
    }
}

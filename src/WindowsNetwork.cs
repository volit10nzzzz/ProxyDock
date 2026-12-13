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

        internal static bool BlockStart(int state,bool knownGame)
        {
            // 普通全屏应用也会返回“忙碌”。它只能禁止自动重建，不能据此断定用户在游戏。
            return knownGame || (state!=2 && state!=5);
        }

        static void Activity(NetworkView view)
        {
            int state;
            try
            {
                if(SHQueryUserNotificationState(out state)!=0)state=0;
                view.Busy=BlockStart(state,HasProcess("r5apex") || HasProcess("r5apex_dx12"));
                view.Hold=state!=5;
            }
            catch { view.Busy=view.Hold=true; }
        }

        static HashSet<int> Clients()
        {
            var ids=new HashSet<int>();
            string pf=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                @"WindowsApps\OpenAI.Codex_");
            string desktop=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Programs\ChatGPT\ChatGPT.exe");
            var ps=Process.GetProcessesByName("ChatGPT");
            try
            {
                foreach(var p in ps)
                    try
                    {
                        string path=p.MainModule.FileName;
                        if(path.Equals(desktop,StringComparison.OrdinalIgnoreCase) ||
                            (path.StartsWith(pf,StringComparison.OrdinalIgnoreCase) &&
                             path.EndsWith(@"__2p2nqsd0c76g0\app\ChatGPT.exe",StringComparison.OrdinalIgnoreCase) &&
                             path.Substring(pf.Length).Split('\\').Length==3)) ids.Add(p.Id);
                    }
                    catch(InvalidOperationException) { }
                    catch(Win32Exception) { }
            }
            finally { foreach(var p in ps)p.Dispose(); }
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

        internal static NetworkView Read(string expectedDevice,bool includeTcp)
        {
            var view=new NetworkView();
            var retained=new HashSet<int>();
            view.Routes.AddRange(Routes());
            foreach(var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                bool same=String.Equals(adapter.Name,expectedDevice,StringComparison.OrdinalIgnoreCase);
                if(!same && Regex.IsMatch(adapter.Name,RemotePlan.DevicePattern,RegexOptions.IgnoreCase))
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
                view.Dns.Add(adapter.Id+"|"+String.Join(",",p.DnsAddresses.Select(a=>a.ToString())));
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

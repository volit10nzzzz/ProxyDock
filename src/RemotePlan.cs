using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ProxyDock
{
    using Map = Dictionary<string,object>;

    // 对界面只输出可预期的错误类别。内核报文、网卡详情和域名解析结果不进入错误消息。
    internal sealed class RemoteFault : Exception
    {
        internal RemoteFault(string text) : base(text) { }
        internal static void Require(bool ok,string message) { if(!ok) throw new RemoteFault(message); }
        internal static string Safe(Exception e)
        {
            var known=e.GetBaseException() as RemoteFault;
            return known==null ? "检查没有完成，请确认 Clash Verge 服务正在运行，再重新检查。" : known.Message;
        }
    }

    internal static class JsonData
    {
        internal static string Write(object value)
        {
            return new JavaScriptSerializer { MaxJsonLength=1048576, RecursionLimit=28 }.Serialize(value);
        }
        internal static Map Read(string input)
        {
            try
            {
                // 不启用类型解析，只处理基础 JSON 值。
                var value=new JavaScriptSerializer { MaxJsonLength=1048576,RecursionLimit=28 }.DeserializeObject(input) as Map;
                if(value!=null) return value;
            }
            catch(ArgumentException) { }
            catch(InvalidOperationException) { }
            throw new RemoteFault("无法识别内核响应。");
        }
        internal static object Get(Map map,string key)
        {
            object v;
            return map!=null && map.TryGetValue(key,out v) ? v : null;
        }
        internal static bool Is(Map map,string key,object expected) { return Object.Equals(Get(map,key),expected); }
        internal static string[] Strings(Map map,string key)
        {
            object list=Get(map,key);
            if(list==null) return new string[0];
            var values=list as IEnumerable;
            if(values==null || list is string || list is IDictionary)
                throw new RemoteFault("配置中的地址列表不符合要求。");
            var result=new List<string>();
            foreach(object val in values)
            {
                if(!(val is string)) throw new RemoteFault("配置中的地址格式异常。");
                result.Add((string)val);
            }
            return result.ToArray();
        }
        internal static bool Empty(object v)
        {
            return v==null || Object.Equals(v,false) || Object.Equals(v,0) || Object.Equals(v,"") ||
                (v is ICollection && ((ICollection)v).Count==0);
        }
        internal static string Fingerprint(IEnumerable<string> values)
        {
            var bytes=Encoding.UTF8.GetBytes(Write(values.ToArray()));
            using(var hash=SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(bytes));
        }
        internal static string Signature(Map data)
        {
            return Fingerprint(data.OrderBy(a=>a.Key,StringComparer.Ordinal).Select(a=>a.Key+"="+Write(a.Value)));
        }
    }

    internal sealed class NetworkPath
    {
        internal readonly IPAddress Address;
        internal readonly int Length, Index, Metric, Protocol;
        internal readonly string Prefix, Key, Gateway;
        internal readonly ulong Luid;
        internal readonly uint Remaining;
        internal readonly bool UnsafeFlags;
        internal NetworkPath(string prefix,int index,string gateway,int metric,ulong luid=0,int protocol=0,
            uint remaining=UInt32.MaxValue,bool unsafeFlags=false)
        {
            Gateway=gateway;
            Metric=metric;
            Luid=luid;
            Protocol=protocol;
            Remaining=remaining;
            UnsafeFlags=unsafeFlags;
            string[] parts=prefix.Split('/');
            int length;
            IPAddress ip;
            if(parts.Length!=2 || !IPAddress.TryParse(parts[0],out ip) || !Int32.TryParse(parts[1],out length) ||
                length<0 || length>ip.GetAddressBytes().Length*8) throw new RemoteFault("无法解析系统路由前缀。");
            Length=length;
            Index=index;
            Address=ip;
            Prefix=ip+"/"+length;
            Key=Prefix+"|"+index+"|"+gateway+"|"+metric;
        }
        internal bool Covers(IPAddress dest)
        {
            if(Address.AddressFamily!=dest.AddressFamily) return false;
            byte[] a=Address.GetAddressBytes(), b=dest.GetAddressBytes();
            for(int i=0;i<Length;i+=8)
            {
                int bits=Math.Min(8,Length-i);
                if(((a[i/8]^b[i/8])>>(8-bits))!=0) return false;
            }
            return true;
        }
        internal bool Overlaps(NetworkPath other)
        {
            return Length<=other.Length ? Covers(other.Address) : other.Covers(Address);
        }
        internal bool Contains(NetworkPath other)
        {
            return Length<=other.Length && Covers(other.Address);
        }
    }

    internal sealed class NetworkView
    {
        internal readonly List<NetworkPath> Routes=new List<NetworkPath>();
        internal readonly List<string> Dns=new List<string>();
        internal readonly List<IPAddress> Connected=new List<IPAddress>();
        internal int DeviceIndex;
        internal bool OtherEnhancement, UnexpectedDns;
        internal bool Accelerator, Busy, Hold, ClientRunning;
        internal readonly List<IPAddress> ClientConnections=new List<IPAddress>();
        internal readonly List<IPAddress> ClientAttempts=new List<IPAddress>();
        internal string Key
        {
            get
            {
                return JsonData.Fingerprint(Routes.Where(r=>r.Length==0).Select(r=>r.Key)
                    .Concat(Dns.Select(d=>"DNS|"+d)).OrderBy(s=>s,StringComparer.Ordinal));
            }
        }
    }

    internal sealed class RemotePlan
    {
        internal const string Domain="chatgpt.com";
        internal const string CoreVersion="v1.19.33";
        internal const string DevicePattern=@"\APD-[0-9a-f]{12}\z";
        internal const int Continuous=-1;
        internal static readonly int[] Durations={Continuous,90,600,1800};
        internal bool Persistent { get { return Duration==Continuous; } }
        internal bool V4Only { get { return Persistent && !prefixes.Any(p=>p.Contains(":")); } }
        internal readonly string Device;
        readonly string[] prefixes;
        internal string[] Targets { get { return (string[])prefixes.Clone(); } }
        internal readonly int Duration;
        internal readonly string NetworkKey, BaseKey;
        internal readonly bool Accelerator;
        readonly Map baseline;
        readonly IPAddress[] targets;
        readonly NetworkPath[] subnets;
        readonly string activeKey;
        static readonly NetworkPath[] excluded={
            Net("0.0.0.0/8"),Net("10.0.0.0/8"),Net("100.64.0.0/10"),Net("127.0.0.0/8"),Net("169.254.0.0/16"),
            Net("172.16.0.0/12"),Net("192.0.0.0/24"),Net("192.0.2.0/24"),Net("192.88.99.0/24"),
            Net("192.168.0.0/16"),Net("198.18.0.0/15"),Net("198.51.100.0/24"),Net("203.0.113.0/24"),
            Net("224.0.0.0/3"),Net("2001::/23"),Net("2001:db8::/32"),Net("2002::/16"),Net("3fff::/20")
        };
        static NetworkPath Net(string name) { return new NetworkPath(name,0,"",0); }
        internal static IPAddress PublicAddress(string raw)
        {
            IPAddress ip;
            if(String.IsNullOrEmpty(raw) || raw.Length>48 || raw.Contains("%") || !IPAddress.TryParse(raw,out ip) ||
                (ip.AddressFamily==AddressFamily.InterNetwork && ip.ToString()!=raw) ||
                (ip.AddressFamily==AddressFamily.InterNetworkV6 && (ip.GetAddressBytes()[0]&0xe0)!=0x20) ||
                excluded.Any(n=>n.Covers(ip))) throw new RemoteFault("解析结果含有保留地址、内网地址或不支持的地址。请勿使用虚假 IP 模式。");
            return ip;
        }
        internal static string[] Addresses(IEnumerable<string> values)
        {
            string[] set=values.Select(s=>PublicAddress(s).ToString()).Distinct().OrderBy(s=>s,StringComparer.Ordinal).ToArray();
            RemoteFault.Require(set.Length<=12 && set.Any(a=>a.Contains(".")) && set.Any(a=>a.Contains(":")),
                "需要同时获得公网 IPv4 和 IPv6 地址，合计最多 12 个。缺少任一类时不启用。");
            return set;
        }
        internal static RemotePlan Create(Map before,IEnumerable<string> addresses,NetworkView view,int seconds)
        {
            return Create(before,addresses,view,seconds,"PD-"+Guid.NewGuid().ToString("N").Substring(0,12));
        }
        internal static RemotePlan Create(Map before,IEnumerable<string> addresses,NetworkView view,int seconds,string device)
        {
            return new RemotePlan(before,addresses,view,seconds,device);
        }
        RemotePlan(Map before,IEnumerable<string> addresses,NetworkView view,int seconds,string device)
        {
            RemoteFault.Require(Durations.Contains(seconds) && Regex.IsMatch(device??"",DevicePattern),"增强时长或设备标记无效。");
            Device=device;
            Duration=seconds;
            baseline=JsonData.Read(JsonData.Write(before));
            CheckBaseline(baseline);
            BaseKey=JsonData.Signature(baseline);
            var selected=addresses.Select(s=>PublicAddress(s).ToString()).ToArray();
            targets=(Persistent?RemoteDns.Candidates(selected):Addresses(selected)).Select(IPAddress.Parse).ToArray();
            RemoteFault.Require(!view.Busy,"检测到全屏、游戏或演示活动，请结束后再开启。");
            prefixes=targets.Select(a=>a.ToString()+(a.AddressFamily==AddressFamily.InterNetwork?"/32":"/128")).ToArray();
            subnets=new [] { Net(JsonData.Strings(baseline,"inet4-address").Single()),Net(JsonData.Strings(baseline,"inet6-address").Single()) };
            if(V4Only)subnets=subnets.Take(1).ToArray();
            RemoteFault.Require(!targets.Any(ip=>subnets.Any(n=>n.Covers(ip))),"目标地址与临时网卡网段重叠。");
            RemoteFault.Require(view.DeviceIndex==0 && !view.OtherEnhancement && view.Routes.Any(r=>r.Length==0),
                "检测到已有增强网卡，或系统没有默认出口。");
            RemoteFault.Require(!view.Connected.Any(a=>targets.Contains(a) || subnets.Any(n=>n.Covers(a))),
                "其他连接正在使用目标地址或临时网段，请稍后重试。");
            CheckOverlap(view);
            NetworkKey=view.Key;
            Accelerator=view.Accelerator;
            activeKey=JsonData.Signature(Active);
        }

        static bool ValidDefaults(Map tun)
        {
            object routes=JsonData.Get(tun,"route-address"),dns=JsonData.Get(tun,"dns-hijack");
            return (!tun.ContainsKey("strict-route") || JsonData.Is(tun,"strict-route",false)) &&
                (routes==null || routes is IList) && (dns==null || dns is IList);
        }

        static void CheckBaseline(Map tun)
        {
            RemoteFault.Require(ValidDefaults(tun) && JsonData.Is(tun,"enable",false) && JsonData.Is(tun,"device","") && JsonData.Is(tun,"dns-mode",""),
                "已有虚拟网卡或自定义网卡设置，已保留原设置。");
            RemoteFault.Require(JsonData.Is(tun,"auto-route",true) && JsonData.Is(tun,"auto-detect-interface",true) &&
                String.Equals(JsonData.Get(tun,"stack") as string,"gvisor",StringComparison.OrdinalIgnoreCase),
                "当前只支持自动路由、自动识别接口和 gVisor 协议栈。");
            foreach(var p in tun)
                if(p.Key!="auto-route" && (p.Key.Contains("route") || p.Key.StartsWith("include-") || p.Key.StartsWith("exclude-") ||
                    p.Key=="auto-redirect" || p.Key=="file-descriptor" || p.Key=="loopback-address") && !JsonData.Empty(p.Value))
                    throw new RemoteFault("存在其他路由或过滤策略，已停止以免覆盖。");
            var v4=JsonData.Strings(tun,"inet4-address");
            var v6=JsonData.Strings(tun,"inet6-address");
            var dns=JsonData.Strings(tun,"dns-hijack");
            RemoteFault.Require(v4.Length==1 && v6.Length==1 && Net(v4[0]).Length==30 &&
                Net("28.0.0.0/30").Covers(Net(v4[0]).Address) && Net(v6[0]).Length==126 &&
                Net("fc00::/7").Covers(Net(v6[0]).Address) && dns.Length==1 && dns[0].Length>0 && dns[0].Length<200,
                "虚拟网卡的初始地址或 DNS 规则与支持的配置不符。");
        }

        void CheckOverlap(NetworkView view)
        {
            foreach(var r in view.Routes.Where(r=>r.Length>0 && (view.DeviceIndex==0 || r.Index!=view.DeviceIndex)))
                if(targets.Any(r.Covers) || subnets.Any(r.Overlaps))
                    throw new RemoteFault("已有网络路由覆盖目标地址或临时网段，不能安全启用。");
        }

        internal Map Patch(bool enable)
        {
            var patch=new Map { {"device",enable?Device:""},{"enable",enable},{"auto-route",true},
                {"auto-detect-interface",true},{"strict-route",false},{"dns-mode",enable?"disabled":""},
                {"dns-hijack",enable ? new string[0] : JsonData.Strings(baseline,"dns-hijack")},
                {"route-address",enable ? Targets : new string[0]} };
            // 双栈网卡缺少 IPv6 目标时，sing-tun 会生成宽范围 IPv6 路由。
            // IPv4 单栈必须连同临时接口的 IPv6 网段一起清空，退出时按原值恢复。
            if(V4Only)patch["inet6-address"]=enable?new string[0]:JsonData.Strings(baseline,"inet6-address");
            return patch;
        }
        internal Map Active
        {
            get { var value=new Map(baseline); foreach(var p in Patch(true)) value[p.Key]=p.Value; return value; }
        }
        internal bool Matches(Map current,bool enabled)
        {
            if(current==null || !ValidDefaults(current) || !JsonData.Is(current,"enable",enabled)) return false;
            var copy=new Map(current);
            if(enabled && JsonData.Is(copy,"gso-max-size",65536) && JsonData.Empty(JsonData.Get(baseline,"gso-max-size")))
            {
                copy.Remove("gso-max-size");
                if(baseline.ContainsKey("gso-max-size")) copy["gso-max-size"]=baseline["gso-max-size"];
            }
            // API 省略为 false 的 strict-route 和空 route-address；部分版本把空数组序列化为 null。
            foreach(var name in new[]{"strict-route","route-address"})
            {
                if(JsonData.Empty(JsonData.Get(copy,name)))
                {
                    copy.Remove(name);
                    if(baseline.ContainsKey(name))copy[name]=baseline[name];
                }
            }
            if(enabled)
            {
                if(!JsonData.Is(copy,"device",Device) || !JsonData.Is(copy,"dns-mode","disabled") ||
                    !JsonData.Empty(JsonData.Get(copy,"strict-route")) || !JsonData.Empty(JsonData.Get(copy,"dns-hijack"))) return false;
                if(V4Only)
                {
                    if(JsonData.Strings(copy,"inet6-address").Length!=0)return false;
                    copy["inet6-address"]=new string[0];
                }
                var addrs=JsonData.Strings(copy,"route-address");
                if(!addrs.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(Targets.OrderBy(x=>x,StringComparer.Ordinal)))return false;
                copy["route-address"]=Targets;
                copy["dns-hijack"]=new string[0];
                copy["strict-route"]=false;
            }
            return JsonData.Signature(copy)==(enabled?activeKey:BaseKey);
        }

        // 内核可能在创建网卡失败后留下带标记、已禁用的半成品。其余字段仍须逐项相同。
        internal bool Owns(Map live)
        {
            if(live==null || !JsonData.Is(live,"device",Device)) return false;
            if(JsonData.Is(live,"enable",true)) return Matches(live,true);
            if(!JsonData.Is(live,"enable",false))return false;
            var copy=new Map(live);
            copy["enable"]=true;
            return Matches(copy,true);
        }

        // TLS 复核后采用 IPv4 单栈时，未采用的 IPv6 轮换不构成扩权。
        internal string[] Selection(IEnumerable<string> answers)
        {
            if(!Persistent)return Addresses(answers);
            return RemoteDns.Candidates(answers).Where(s=>!V4Only || s.Contains(".")).ToArray();
        }
        internal bool CoversCurrent(IEnumerable<string> answers)
        {
            return Selection(answers).SequenceEqual(targets.Select(ip=>ip.ToString()));
        }
        internal bool HasConnection(NetworkView view)
        {
            return view.ClientConnections.Any(ip=>targets.Contains(ip));
        }
        internal bool ReconnectsTo(NetworkView view,IEnumerable<string> fresh)
        {
            var next=new HashSet<string>(fresh);
            return view.ClientAttempts.Any(ip=>!targets.Contains(ip) && next.Contains(ip.ToString()));
        }

        internal bool SameProposal(RemotePlan other)
        {
            return other!=null && BaseKey==other.BaseKey && NetworkKey==other.NetworkKey &&
                Targets.SequenceEqual(other.Targets) && Duration==other.Duration && Accelerator==other.Accelerator;
        }
        internal void CheckNetwork(NetworkView view,Func<NetworkPath,bool> leased=null)
        {
            RemoteFault.Require(view.DeviceIndex>0 && !view.OtherEnhancement && !view.UnexpectedDns && NetworkKey==view.Key,
                "实际网卡、默认出口或 DNS 不符合预期，正在停止。");
            var paths=view.Routes.Where(r=>r.Index==view.DeviceIndex).ToArray();
            RemoteFault.Require(Targets.All(prefix=>paths.Any(r=>r.Prefix==prefix)),"Windows 未安装完整的单地址路由。");
            foreach(var r in paths)
            {
                if(Targets.Contains(r.Prefix) || (leased!=null && leased(r)) || subnets.Any(s=>s.Contains(r)) ||
                    r.Prefix=="255.255.255.255/32" || r.Prefix=="224.0.0.0/4" || r.Prefix=="ff00::/8" ||
                    Net("fe80::/10").Contains(r) || Net("169.254.0.0/16").Contains(r)) continue;
                throw new RemoteFault("临时网卡出现额外路由，正在停止。");
            }
            CheckOverlap(view);
        }
        RouteBinding dynamicBinding;
        internal void BindDynamic(RouteBinding bound)
        {
            RemoteFault.Require(Persistent && bound!=null && dynamicBinding==null,RouteBinding.Invalid);
            dynamicBinding=bound;
        }
        internal bool Restored(NetworkView net)
        {
            return net.DeviceIndex==0 && !net.OtherEnhancement && net.Key==NetworkKey &&
                (dynamicBinding==null || !net.Routes.Any(dynamicBinding.Residual)) &&
                !net.Routes.Any(r=>r.Length>0 && (targets.Any(r.Covers) || subnets.Any(r.Overlaps)));
        }
    }
}

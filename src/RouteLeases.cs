using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ProxyDock
{
    internal interface IRouteApi
    {
        void Create(NetworkPath rule);
        void Refresh(NetworkPath rule);
        void Delete(NetworkPath rule);
    }

    // 原始路由由 Clash 持有。动态路由只能复用相同协议族的 LUID、接口和网关。
    // 重新创建的同名网卡不是同一个设备。接口编号相同也不能继承当前操作。
    internal sealed class RouteBinding
    {
        readonly NetworkPath[] anchors;
        readonly string network;
        readonly int index;
        readonly ulong luid;
        internal readonly int Metric;
        internal const string Invalid="临时网卡身份、网络或单地址路由不符合预期，无法继续自动换址。";

        internal static string Prefix(IPAddress a) { return a+(a.GetAddressBytes().Length==4?"/32":"/128"); }

        internal static string[] ParseTargets(string input,int max=6)
        {
            if(input=="")return new string[0];
            RemoteFault.Require(input!=null && input.Length<=600,Invalid);
            var values=input.Split(',');
            RemoteFault.Require(values.Length<=max && values.Distinct().Count()==values.Length,Invalid);
            foreach(string raw in values)RemoteFault.Require(RemotePlan.PublicAddress(raw).ToString()==raw,Invalid);
            return values;
        }

        internal RouteBinding(NetworkView view,string[] initial,string device)
        {
            RemoteFault.Require(Regex.IsMatch(device??"",RemotePlan.DevicePattern) &&
                initial.Length>=1 && initial.Length<=6 && initial.Distinct().Count()==initial.Length,Invalid);
            network=view.Key;
            index=view.DeviceIndex;
            Metric=1000+Convert.ToInt32(device.Substring(3,4),16)%7000;
            var roots=new List<NetworkPath>();
            foreach(string prefix in initial)
            {
                var address=RemotePlan.PublicAddress(prefix.Split('/')[0]);
                RemoteFault.Require(prefix==Prefix(address),Invalid);
                var hits=view.Routes.Where(n=>n.Index==index && n.Prefix==prefix).ToArray();
                RemoteFault.Require(hits.Length==1 && hits[0].Metric==0 && hits[0].Luid!=0 &&
                    hits[0].Protocol==3 && hits[0].Remaining==UInt32.MaxValue,Invalid);
                var row=hits[0];
                var hop=IPAddress.Parse(row.Gateway);
                var bytes=hop.GetAddressBytes();
                RemoteFault.Require(hop.AddressFamily==address.AddressFamily &&
                    (bytes.Length==4 ? row.Gateway=="28.0.0.2" : (bytes[0]&254)==252 && (bytes[15]&3)==2),Invalid);
                roots.Add(row);
            }
            anchors=roots.ToArray();
            luid=anchors[0].Luid;
            RemoteFault.Require(anchors.All(r=>r.Luid==luid) && anchors.GroupBy(n=>n.Length)
                .All(g=>g.Select(n=>n.Gateway).Distinct().Count()==1),Invalid);
            Verify(view);
        }

        internal void Verify(NetworkView view)
        {
            RemoteFault.Require(index>0 && view.DeviceIndex==index && network==view.Key &&
                !view.OtherEnhancement && !view.UnexpectedDns && view.Routes.Any(n=>n.Length==0 && n.Index!=index) &&
                anchors.All(root=>view.Routes.Any(n=>n.Key==root.Key && n.Luid==luid && n.Protocol==3 &&
                    n.Remaining==UInt32.MaxValue)),Invalid);
            RemoteFault.Require(!view.Routes.Any(n=>n.Index==index && (n.Length==0 || (n.Luid!=0 && n.Luid!=luid))),Invalid);
        }
        internal bool IsAnchor(string ip) { return anchors.Any(n=>n.Address.ToString()==ip); }

        internal NetworkPath For(string value)
        {
            var address=RemotePlan.PublicAddress(value);
            var root=anchors.FirstOrDefault(n=>n.Address.AddressFamily==address.AddressFamily);
            RemoteFault.Require(root!=null && !IsAnchor(value),Invalid);
            return new NetworkPath(Prefix(address),index,root.Gateway,Metric,luid,3,LeasedRoutes.Lifetime,false);
        }

        internal bool Allowed(NetworkPath row,IEnumerable<string> registered)
        {
            return row.Index==index && row.Luid==luid && row.Metric==Metric && row.Protocol==3 && !row.UnsafeFlags &&
                row.Remaining<=LeasedRoutes.Lifetime && row.Prefix==Prefix(row.Address) &&
                registered.Contains(row.Address.ToString()) && !IsAnchor(row.Address.ToString()) &&
                anchors.Any(a=>a.Length==row.Length && a.Gateway==row.Gateway);
        }

        internal bool Residual(NetworkPath row)
        {
            return row.Luid==luid && row.Index==index && row.Metric==Metric;
        }

        internal bool Free(NetworkView v,string value)
        {
            var ip=RemotePlan.PublicAddress(value);
            return anchors.Any(t=>t.Address.AddressFamily==ip.AddressFamily) &&
                !v.Routes.Any(n=>n.Length!=0 && n.Covers(ip)) && !v.Connected.Contains(ip) &&
                !v.ClientConnections.Contains(ip);
        }

        internal void CheckOverlap(NetworkView view,NetworkPath owned)
        {
            // 加速器未必有可识别的进程名。动态地址也必须持续排除其他接口的具体路由。
            RemoteFault.Require(!view.Routes.Any(r=>r.Index!=index && r.Length>0 && r.Covers(owned.Address)),
                "其他网卡新增了与动态目标重叠的路由，已停止续期。请在对局结束后检查网络。");
        }
    }

    internal sealed class LeasedRoutes
    {
        internal const int Capacity=10;
        internal const uint Lifetime=90;
        const int UnusedMs=24000, RenewMs=18000;
        sealed class Entry
        {
            internal NetworkPath Row;
            internal long Last, Idle=-1;
        }
        readonly Dictionary<string,Entry> active=new Dictionary<string,Entry>();
        readonly RouteBinding binding;
        readonly IRouteApi api;
        internal LeasedRoutes(RouteBinding pinned,IRouteApi os) { binding=pinned;api=os; }

        NetworkPath Own(NetworkView view,Entry entry)
        {
            return view.Routes.FirstOrDefault(n=>n.Key==entry.Row.Key &&
                binding.Allowed(n,new[]{entry.Row.Address.ToString()}));
        }

        internal string[] Step(NetworkView view,string[] approved,string[] resolved,long now)
        {
            binding.Verify(view);
            var wanted=new HashSet<string>(approved.Intersect(resolved));
            // 地址已过期但仍有 TCP 流量时继续续租。不能因另一个目标变化而切断旧连接。
            foreach(var item in active.ToArray())
            {
                var e=item.Value;
                var actual=Own(view,e);
                if(actual==null) {active.Remove(item.Key);continue;}
                binding.CheckOverlap(view,actual);
                bool inUse=view.Connected.Contains(actual.Address) || view.ClientConnections.Contains(actual.Address) ||
                    view.ClientAttempts.Contains(actual.Address);
                if(inUse || wanted.Contains(item.Key))e.Idle=-1;
                else if(e.Idle<0)e.Idle=now;
                if(!view.Busy && e.Idle>=0 && now-e.Idle>=UnusedMs)
                {
                    api.Delete(e.Row);
                    active.Remove(item.Key);
                    continue;
                }
                if(now-e.Last>=RenewMs || actual.Remaining<30)
                {
                    api.Refresh(e.Row);
                    e.Last=now;
                }
            }
            if(!view.Busy && view.ClientRunning)
            {
                foreach(string value in wanted)
                {
                    if(active.Count>=Capacity)break;
                    if(active.ContainsKey(value) || !binding.Free(view,value))continue;
                    var row=binding.For(value);
                    api.Create(row);
                    active.Add(value,new Entry {Row=row,Last=now});
                }
            }
            return active.Keys.OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        }
        internal void Release(NetworkView view)
        {
            // 原接口已消失、标记不符、其他程序换过网关时绝不删除外部记录。
            foreach(var entry in active.Values)
                if(Own(view,entry)!=null)try { api.Delete(entry.Row); } catch { }
            active.Clear();
        }
    }

    // Windows x64 IP Helper。没有持久化分支，没有默认路由、网段或变更 DNS 的入口。
    internal sealed class NativeLease : IRouteApi
    {
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        static extern void InitializeIpForwardEntry([In,Out] byte[] row);
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        static extern uint CreateIpForwardEntry2([In] byte[] row);
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        static extern uint SetIpForwardEntry2([In] byte[] row);
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        static extern uint DeleteIpForwardEntry2([In] byte[] row);
        [DllImport("iphlpapi.dll",ExactSpelling=true)]
        static extern uint GetIpForwardEntry2([In,Out] byte[] row);

        static void Address(byte[] row,int pos,IPAddress ip)
        {
            var bytes=ip.GetAddressBytes();
            Array.Clear(row,pos,28);
            row[pos]=(byte)(bytes.Length==4?2:23);
            bytes.CopyTo(row,pos+(bytes.Length==4?4:8));
        }
        internal static byte[] Encode(NetworkPath p,byte[] row)
        {
            var hop=IPAddress.Parse(p.Gateway);
            RemoteFault.Require(row.Length==104 && Environment.Is64BitProcess && p.Luid!=0 && p.Index>0 &&
                p.Length==p.Address.GetAddressBytes().Length*8 && p.Address.AddressFamily==hop.AddressFamily &&
                p.Metric>=1000 && p.Metric<8000 && p.Protocol==3 && p.Remaining==LeasedRoutes.Lifetime &&
                !p.UnsafeFlags && RemotePlan.PublicAddress(p.Address.ToString()).Equals(p.Address),RouteBinding.Invalid);
            BitConverter.GetBytes(p.Luid).CopyTo(row,0);
            BitConverter.GetBytes(p.Index).CopyTo(row,8);
            Address(row,12,p.Address);
            row[40]=(byte)p.Length;
            Address(row,44,hop);
            row[72]=(byte)p.Length;
            BitConverter.GetBytes(LeasedRoutes.Lifetime).CopyTo(row,76);
            BitConverter.GetBytes(LeasedRoutes.Lifetime).CopyTo(row,80);
            BitConverter.GetBytes(p.Metric).CopyTo(row,84);
            BitConverter.GetBytes(3).CopyTo(row,88);
            Array.Clear(row,92,12);
            return row;
        }

        static byte[] Prepare(NetworkPath p)
        {
            var data=new byte[104];
            InitializeIpForwardEntry(data);
            return Encode(p,data);
        }
        static bool Same(NetworkPath p)
        {
            var bytes=Prepare(p);
            if(GetIpForwardEntry2(bytes)!=0)return false;
            var live=WindowsNetwork.Row(bytes);
            return live.Key==p.Key && live.Luid==p.Luid && live.Protocol==p.Protocol &&
                !live.UnsafeFlags && live.Remaining<=LeasedRoutes.Lifetime;
        }

        public void Create(NetworkPath p)
        {
            RemoteFault.Require(CreateIpForwardEntry2(Prepare(p))==0,"Windows 没有添加临时单地址路由。");
            RemoteFault.Require(Same(p),"Windows 未能确认新地址。");
        }

        public void Refresh(NetworkPath p)
        {
            RemoteFault.Require(Same(p) && SetIpForwardEntry2(Prepare(p))==0 && Same(p),"临时地址未能续期。");
        }
        public void Delete(NetworkPath p)
        {
            if(Same(p))RemoteFault.Require(DeleteIpForwardEntry2(Prepare(p))==0,"Windows 未能释放原地址。");
        }
    }
}

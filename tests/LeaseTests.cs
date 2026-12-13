using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
namespace ProxyDock
{
    internal static class LeaseTests
    {
        sealed class FakeApi : IRouteApi
        {
            internal readonly List<NetworkPath> Items=new List<NetworkPath>();
            internal int Created,Refreshed,Removed;
            public void Create(NetworkPath rule) { Created++; Items.Add(rule); }
            public void Refresh(NetworkPath rule) { Refreshed++; }
            public void Delete(NetworkPath rule) { Removed++;Items.RemoveAll(n=>n.Key==rule.Key); }
        }
        static readonly string[] initial=RemoteTests.Pair();
        static NetworkView State(FakeApi api)
        {
            var view=RemoteTests.Before();
            view.ClientRunning=true;
            view.DeviceIndex=51;
            view.Accelerator=true;
            view.Routes.Add(new NetworkPath(initial[0]+"/32",51,"28.0.0.2",0,71,3,UInt32.MaxValue,false));
            view.Routes.Add(new NetworkPath(initial[1]+"/128",51,"fd00:abcd::2",0,71,3,UInt32.MaxValue,false));
            view.Routes.AddRange(api.Items);
            return view;
        }

        internal static int Peer(string[] args)
        {
            try
            {
                if(!RouteBridge.ValidRequest(args))return 1;
                int pid=Int32.Parse(args[1]);
                using(var wire=VergeClient.ConnectLocal("ProxyDock-Routes-"+args[2],pid))
                {
                    RouteBridge.Write(wire,"READY");
                    var bind=RouteBridge.Read(wire,4000);
                    if(!bind.StartsWith("BIND PD-") || bind.Split(' ').Length!=3)return 2;
                    RouteBridge.Write(wire,"BOUND");
                    if(RouteBridge.Read(wire,4000)!="SYNC 1.0.0.1")return 3;
                    RouteBridge.Write(wire,"OK 1.0.0.1");
                    if(RouteBridge.Read(wire,4000)!="SYNC ")return 4;
                    RouteBridge.Write(wire,"OK ");
                    return RouteBridge.Read(wire,4000)=="END"?0:5;
                }
            }
            catch { return 6; }
        }

        static void Pipe()
        {
            var p=RemotePlan.Create(RemoteTests.Baseline(),initial,RemoteTests.Before(),-1);
            using(var link=RouteBridge.Open(System.Threading.CancellationToken.None,info=>{
                RemoteTests.Check(info.UseShellExecute && info.Verb=="runas" &&
                    info.WindowStyle==System.Diagnostics.ProcessWindowStyle.Hidden &&
                    RouteBridge.ValidRequest(info.Arguments.Split(' ')),"换址前只请求独立助手，不通过参数传入目标");
                return System.Diagnostics.Process.Start(RemoteGuard.Hidden(info.FileName,info.Arguments));
            }))
            {
                link.Bind(p,State(new FakeApi()),"test",p.Active);
                var reply=link.Sync(new[]{"1.0.0.1"});
                RemoteTests.Check(reply.SequenceEqual(new[]{"1.0.0.1"}) && link.Sync(new string[0]).Length==0,
                    "独立测试进程核对双方身份，双向交换授权地址及空回执，无系统授权或网络操作");
            }
        }

        internal static void Run()
        {
            RemoteTests.Check(RouteBridge.ValidRequest(new[]{"--route-lease","123",new string('e',32)}) &&
                !RouteBridge.ValidRequest(new[]{"--route-lease","0",new string('e',32)}) &&
                !RouteBridge.ValidRequest(new[]{"--route-lease","123","localhost"}) &&
                !RouteBridge.ValidRequest(new[]{"--route-lease","123",new string('e',32),"1.2.3.4"}),
                "辅助程序入口不能指定主机、路由或文件路径");
            var subset=RemoteDns.Additional(initial,ip=>ip==initial[1]);
            RemoteTests.Check(subset.SequenceEqual(initial.Skip(1)) &&
                RemoteDns.Additional(subset,ip=>true).SequenceEqual(subset),
                "仅 IPv6 轮换时，允许只验新的 IPv6，失败的地址不接管");
            Pipe();
            var p=RemotePlan.Create(RemoteTests.Baseline(),initial,RemoteTests.Before(),-1);
            var api=new FakeApi();
            var binding=new RouteBinding(State(api),p.Targets,p.Device);
            var manager=new LeasedRoutes(binding,api);
            string a="1.0.0.1",b="2606:4700:4700::1001";
            string[] fresh={a,b};
            var old=State(api);
            old.ClientConnections.Add(IPAddress.Parse(initial[0]));
            old.Hold=true;
            var got=manager.Step(old,fresh,fresh,0);
            RemoteTests.Check(got.Length==2 && api.Created==2 && api.Removed==0 &&
                api.Items.Any(n=>n.Prefix==a+"/32" && n.Gateway=="28.0.0.2") &&
                api.Items.Any(n=>n.Prefix==b+"/128" && n.Gateway=="fd00:abcd::2"),
                "UU 热换址只加双栈单地址，保留原连接和网卡");
            var live=State(api);
            p.CheckNetwork(live,n=>binding.Allowed(n,got));
            RemoteTests.Refuse(()=>p.CheckNetwork(live),"普通模式仍拒绝额外单地址路由");
            var foreign=State(api);
            foreign.Routes.Add(new NetworkPath("18.0.0.1/32",51,"28.0.0.2",0));
            RemoteTests.Refuse(()=>p.CheckNetwork(foreign,n=>binding.Allowed(n,got)),"不允许接管未经确认的外部路由");
            RemoteTests.Check(!binding.Allowed(new NetworkPath(a+"/32",51,"28.0.0.2",0),got) &&
                !binding.Allowed(new NetworkPath(a+"/32",51,"28.0.0.2",binding.Metric,88,3,80,false),got),
                "不同网卡身份、协议或有效期不视为本次租约");
            manager.Step(State(api),fresh,fresh,22000);
            RemoteTests.Check(api.Created==2 && api.Refreshed==2,"临时租约到期前续期，不累积重复路由");
            string[] next={"8.8.8.8"};
            var active=State(api);
            active.Connected.Add(IPAddress.Parse(a));
            manager.Step(active,next,next,26000);
            var busy=State(api);
            busy.Connected.Add(IPAddress.Parse(a));
            busy.Busy=true;
            manager.Step(busy,new[]{"9.9.9.9"},new[]{"9.9.9.9"},65000);
            RemoteTests.Check(api.Created==3 && api.Items.Any(n=>n.Address.ToString()==a),
                "旧连接继续续期，对局中不新增地址");
            active=State(api);
            active.Connected.Add(IPAddress.Parse(a));
            manager.Step(active,next,next,70000);
            RemoteTests.Check(api.Items.Any(n=>n.Address.ToString()==a) && !api.Items.Any(n=>n.Address.ToString()==b),
                "同一网卡中只回收已空闲、已轮换且过了宽限的旧地址");
            manager.Step(State(api),next,next,73000);
            manager.Step(State(api),next,next,106000);
            RemoteTests.Check(!api.Items.Any(n=>n.Address.ToString()==a) && api.Items.Count==1,"空闲后清理最后一个旧地址");
            var shared=State(api);
            shared.Connected.Add(IPAddress.Parse(a));
            shared.Routes.Add(new NetworkPath("2606:4700::/32",9,"::",2));
            manager.Step(shared,fresh,fresh,111000);
            RemoteTests.Check(api.Created==3,"其他程序占用或与其他路由重叠时不接管");
            manager.Step(State(api),fresh,next,112000);
            RemoteTests.Check(api.Created==3,"新目标必须属于写入时重新解析的地址");
            var occupied=State(api);
            occupied.Accelerator=false;
            occupied.Routes.Add(new NetworkPath("8.8.8.8/32",91,"0.0.0.0",2));
            RemoteTests.Refuse(()=>manager.Step(occupied,next,next,119000),
                "未知加速器新增冲突路由，不能继续续租并误报可用");
            var unrelated=State(api);
            unrelated.Accelerator=false;
            unrelated.Routes.Add(new NetworkPath("9.9.9.9/32",91,"0.0.0.0",2));
            RemoteTests.Check(manager.Step(unrelated,next,next,120000).SequenceEqual(next),
                "其他加速器的无关目标不应阻断续租");
            var late=State(api);
            late.Dns.Add("changed");
            RemoteTests.Refuse(()=>manager.Step(late,fresh,fresh,123000),"基础网络改变时拒绝新增");
            RemoteTests.Refuse(()=>RouteBinding.ParseTargets("127.0.0.1"),"辅助程序不接受内网地址");
            RemoteTests.Refuse(()=>RouteBinding.ParseTargets("1.2.3.4/0"),"辅助程序不接受前缀");
            RemoteTests.Refuse(()=>RouteBinding.ParseTargets("1.2.3.4,1.2.3.4"),"辅助程序拒绝重复候选");
            RemoteTests.Refuse(()=>RouteBinding.ParseTargets("1.2.3.4,1.0.0.1,8.8.8.8,8.8.4.4,9.9.9.9,4.2.2.1,4.2.2.2"),
                "辅助程序拒绝过多地址");
            var reused=State(api);
            reused.Routes.RemoveAll(n=>n.Metric==binding.Metric);
            reused.Routes.Add(new NetworkPath("8.8.8.8/32",51,"28.0.0.2",binding.Metric,71,3,UInt32.MaxValue,false));
            manager.Release(reused);
            RemoteTests.Check(api.Items.Count==1,"外部替换过的路由不予删除");
            var many=new FakeApi();
            var batch=new LeasedRoutes(new RouteBinding(State(many),p.Targets,p.Device),many);
            for(int i=1;i<18;i++)
            {
                var v=State(many);
                foreach(var n in many.Items)v.Connected.Add(n.Address);
                var request=new[]{"4.2.2."+i};
                batch.Step(v,request,request,1000*i);
            }
            RemoteTests.Check(many.Items.Count==LeasedRoutes.Capacity,"限制同时保留的动态目标，活跃连接不驱逐");
            batch.Release(State(many));
            RemoteTests.Check(many.Items.Count==0 && many.Removed==many.Created,"退出时只清理本次确实创建的地址");
            foreach(var ip in fresh)
            {
                var rule=binding.For(ip);
                var data=NativeLease.Encode(rule,new byte[104]);
                // 系统可能根据接口回填 AutoconfigureAddress。它与路由是否永久、是否发布无关。
                data[93]=1;
                var decoded=WindowsNetwork.Row(data);
                RemoteTests.Check(binding.Allowed(decoded,fresh) && decoded.Remaining==LeasedRoutes.Lifetime &&
                    decoded.Key==rule.Key && decoded.Luid==rule.Luid && data[95]==0 && data[94]==0,
                    "限期单地址在 Windows 的布局和网关可往返 "+(ip.Contains(":")?"IPv6":"IPv4"));
            }
            var cleanupView=RemoteTests.Before();
            cleanupView.Routes.Add(binding.For(a));
            p.BindDynamic(binding);
            RemoteTests.Check(!p.Restored(cleanupView),"残留的原接口动态路由也阻止显示已恢复");
            cleanupView=RemoteTests.Before();
            cleanupView.Routes.Add(new NetworkPath(a+"/32",33,"28.0.0.2",binding.Metric,88,3,80));
            RemoteTests.Check(p.Restored(cleanupView),"其他接口使用相同目标不冒充遗留租约");
            var changed=State(new FakeApi());
            changed.Routes.RemoveAt(2);
            RemoteTests.Refuse(()=>binding.Verify(changed),"原网卡证明缺失时拒绝写入");
        }
    }
}

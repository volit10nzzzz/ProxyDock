using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ProxyDock
{
    using Map = Dictionary<string,object>;

    internal static class RemoteTests
    {
        static int count;
        internal static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception("FAILED "+message);
            Console.WriteLine("OK "+(++count)+"  "+message);
        }
        internal static void Refuse(Action action,string message)
        {
            try { action(); }
            catch (RemoteFault) { Check(true,message); return; }
            throw new Exception("Expected refusal: "+message);
        }

        internal static Map Baseline()
        {
            return new Map { {"enable",false},{"device",""},{"stack","gVisor"},{"dns-mode",""},
                {"dns-hijack",new string[]{"any:53"}},{"auto-route",true},{"auto-detect-interface",true},
                {"inet4-address",new string[]{"28.0.0.1/30"}},{"inet6-address",new string[]{"fd00:abcd::1/126"}},
                {"mtu",9000} };
        }
        internal static string[] Pair() { return new [] {"1.1.1.1","2606:4700:4700::1111"}; }
        internal static NetworkView Before()
        {
            var v = new NetworkView();
            v.Dns.Add("if1|dns");
            v.Routes.Add(new NetworkPath("0.0.0.0/0",2,"192.168.1.1",22));
            v.Routes.Add(new NetworkPath("192.168.1.0/24",2,"0.0.0.0",250));
            return v;
        }
        internal static NetworkView During(RemotePlan plan)
        {
            var v=Before();
            v.DeviceIndex=51;
            foreach (var prefix in plan.Targets)
                v.Routes.Add(new NetworkPath(prefix,51,prefix.Contains(":") ? "fd00:abcd::2" : "28.0.0.2",0,71,3));
            v.Routes.Add(new NetworkPath("28.0.0.0/30",51,"0.0.0.0",256));
            v.Routes.Add(new NetworkPath("224.0.0.0/4",51,"0.0.0.0",256));
            v.Routes.Add(new NetworkPath("ff00::/8",51,"::",256));
            v.Routes.Add(new NetworkPath("fe80::/64",51,"::",256));
            return v;
        }

        static void Policy()
        {
            Check(RemotePlan.Durations.Contains(-1),"按需持续和限时运行分别选择");
            var plan=RemotePlan.Create(Baseline(),Pair(),Before(),90);
            Check(plan.Targets.Length==2 && plan.Targets.Contains("1.1.1.1/32") &&
                plan.Targets.Contains("2606:4700:4700::1111/128"),"仅生成两个单地址前缀");
            Check(plan.Device.StartsWith("PD-") && plan.Device!=RemotePlan.Create(Baseline(),Pair(),Before(),90).Device,
                "每次运行使用不同的设备标记");
            Check(plan.Patch(true).Count==8 && (string)plan.Patch(true)["dns-mode"]=="disabled" &&
                !(bool)plan.Patch(true)["strict-route"] && JsonData.Strings(plan.Patch(true),"dns-hijack").Length==0,
                "不改全局代理，增强不劫持 DNS");
            Check(plan.Patch(false).Count==8 && !(bool)plan.Patch(false)["enable"] &&
                JsonData.Strings(plan.Patch(false),"dns-hijack").Single()=="any:53","恢复原有关闭配置");
            foreach (var s in new[]{"0.0.0.0","127.0.0.1","192.168.1.1","172.20.1.1","10.0.0.1","100.64.0.1",
                "169.254.2.2","224.0.0.1","192.0.2.8","198.18.0.8","198.51.100.2","203.0.113.42",
                "255.255.255.255","::","::1","::ffff:1.1.1.1","fd00::1","fe80::1","ff02::1","2001:db8::1",
                "2002::1","100::1","64:ff9b::1","1.1.1.1/0","test","1.1.1","2606:4700::1%2"})
                Refuse(()=>RemotePlan.Create(Baseline(),Pair().Concat(new[]{s}),Before(),90),"拒绝保留或非法目标 "+s);
            Refuse(()=>RemotePlan.Create(Baseline(),Pair().Take(1),Before(),90),"不接受单独 IPv4");
            Refuse(()=>RemotePlan.Create(Baseline(),Pair().Skip(1),Before(),90),"不接受单独 IPv6");
            Refuse(()=>RemotePlan.Create(Baseline(),Pair().Concat(Enumerable.Range(1,12).Select(i=>"8.8.8."+i)),Before(),90),"限定目标数量");
            Refuse(()=>RemotePlan.Create(Baseline(),Pair(),Before(),0),"拒绝无限期");
            Refuse(()=>RemotePlan.Create(Baseline(),Pair(),Before(),86400),"拒绝非预设时长");
            foreach(var key in new[]{"enable","strict-route","auto-redirect","route-address","route-address-set",
                "inet4-route-address","route-exclude-address","include-interface","exclude-interface","file-descriptor",
                "exclude-uid","include-package","loopback-address","device","dns-mode","stack"})
            {
                var raw=Baseline(); raw[key]=true;
                Refuse(()=>RemotePlan.Create(raw,Pair(),Before(),90),"阻止覆盖现有策略 "+key);
            }
            var missing=Baseline();missing.Remove("enable");
            Refuse(()=>RemotePlan.Create(missing,Pair(),Before(),90),"不能推断开关缺失");
            var foreign=Before();foreign.DeviceIndex=2;
            Refuse(()=>RemotePlan.Create(Baseline(),Pair(),foreign,90),"已有同类网卡");
            var changedTargets=plan.Targets;
            changedTargets[0]="0.0.0.0/0";
            Check(!JsonData.Strings(plan.Patch(true),"route-address").Contains("0.0.0.0/0"),"不可替换预览后的地址列表");
            var old=Before();old.Connected.Add(IPAddress.Parse("1.1.1.1"));
            Refuse(()=>RemotePlan.Create(Baseline(),Pair(),old,90),"已有目标连接时拒绝");
            var occupied=Before();occupied.Routes.Add(new NetworkPath("1.1.0.0/16",5,"0.0.0.0",33));
            Refuse(()=>RemotePlan.Create(Baseline(),Pair(),occupied,90),"重叠的网卡路由");
            var ipv6=Before();ipv6.Routes.Add(new NetworkPath("2606:4700::/32",5,"::",33));
            Refuse(()=>RemotePlan.Create(Baseline(),Pair(),ipv6,90),"IPv6 目标冲突");
            var local=Before();local.Routes.Add(new NetworkPath("28.0.0.0/8",2,"0.0.0.0",1));
            Refuse(()=>RemotePlan.Create(Baseline(),Pair(),local,90),"虚拟子网冲突");
            var view=During(plan);
            plan.CheckNetwork(view);
            var on=plan.Active;
            on.Remove("strict-route");on["dns-hijack"]=null;
            on["route-address"]=plan.Targets.Reverse().ToArray();
            Check(plan.Matches(on,true),"接纳内核省略默认值、空数组和顺序变化");
            on["mtu"]=1420;
            Check(!plan.Owns(on),"不覆盖开启后外部修改的 MTU");
            var normalized=Baseline();
            normalized["strict-route"]=false;
            normalized["route-address"]=null;
            Check(plan.Matches(normalized,false),"恢复后接纳等价空配置");
            var residual=Before();
            residual.Routes.Add(new NetworkPath("1.0.0.0/8",9,"0.0.0.0",11));
            Check(!plan.Restored(residual),"恢复后仍有额外覆盖路由不算通过");
            var broad=During(plan);
            broad.Routes.Add(new NetworkPath("::/1",51,"::",1));
            Refuse(()=>plan.CheckNetwork(broad),"IPv6 不允许宽泛目标");
            var malformed=Baseline();malformed["strict-route"]="";
            Refuse(()=>RemotePlan.Create(malformed,Pair(),Before(),90),"拒绝类型不正确的严格路由");
            var invalid=Baseline();invalid["route-address"]=false;
            Refuse(()=>RemotePlan.Create(invalid,Pair(),Before(),90),"拒绝类型不正确的原地址列表");
            var exotic=Baseline();exotic["exclude-uid-range"]=new[]{"100:200"};
            Refuse(()=>RemotePlan.Create(exotic,Pair(),Before(),90),"不接管已有排除策略");
            Check(plan.Matches(plan.Active,true),"确认精确的临时配置");
            var gso=new Map(plan.Active); gso["gso-max-size"]=65536;
            Check(plan.Matches(gso,true),"允许内核初始化 GSO 的已知差异");
            gso["device"]="human";
            Check(!plan.Matches(gso,true),"配置所有权不符");
            var gone=During(plan);gone.Routes.RemoveAll(r=>r.Prefix=="1.1.1.1/32");
            Refuse(()=>plan.CheckNetwork(gone),"实际网卡缺少目标路由");
            var dns=During(plan);dns.Dns.Add("changed");
            Refuse(()=>plan.CheckNetwork(dns),"DNS 发生变化");
            var dnsExtra=During(plan);
            WindowsNetwork.RecordDns(dnsExtra,"accelerator",new IPAddress[0]);
            plan.CheckNetwork(dnsExtra);
            var restoredExtra=Before();
            WindowsNetwork.RecordDns(restoredExtra,"accelerator",new IPAddress[0]);
            Check(plan.Restored(restoredExtra) && dnsExtra.Dns.Count==During(plan).Dns.Count,
                "加速器增删无 DNS 且不改变默认及目标路由的网卡不打断连接或恢复核对");
            WindowsNetwork.RecordDns(dnsExtra,"accelerator",new[]{IPAddress.Parse("192.0.2.4")});
            Refuse(()=>plan.CheckNetwork(dnsExtra),"新增网卡实际提供 DNS 时仍阻止继续");
            WindowsNetwork.RecordDns(restoredExtra,"accelerator",new[]{IPAddress.Parse("fe80::5%3")});
            Check(!plan.Restored(restoredExtra) && restoredExtra.Dns.Contains("accelerator|fe80::5%3"),
                "新 DNS 及其作用域参与恢复核对");
            var conflict=During(plan);conflict.OtherEnhancement=true;
            Refuse(()=>plan.CheckNetwork(conflict),"拒绝重复网卡");
            var ownDns=During(plan);ownDns.UnexpectedDns=true;
            Refuse(()=>plan.CheckNetwork(ownDns),"临时网卡意外配置了 DNS");
            var game=Before();game.Accelerator=true;
            Check(!plan.SameProposal(RemotePlan.Create(Baseline(),Pair(),game,90)),"检查后启动了加速器时拒绝沿用旧确认");
            var def=During(plan);def.Routes.RemoveAt(0);
            Refuse(()=>plan.CheckNetwork(def),"丢失原默认路由");
            var extra=During(plan);extra.Routes.Add(new NetworkPath("0.0.0.0/1",51,"0.0.0.0",1));
            Refuse(()=>plan.CheckNetwork(extra),"临时网卡出现额外大范围路由");
            var shared=During(plan);shared.Routes.Add(new NetworkPath("1.1.1.1/32",6,"0.0.0.0",0));
            Refuse(()=>plan.CheckNetwork(shared),"其他接口出现竞争路由");
            Check(plan.Restored(Before()) && !plan.Restored(view) && !plan.Restored(dns),"恢复后必须检查网卡、路由、DNS");
        }

        static void Messages()
        {
            string objectBody="{\"version\":\"v1.19.33\"}";
            byte[] fixedBody=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: "+objectBody.Length+"\r\n\r\n"+objectBody);
            string parsed;
            Check(VergeReply.Decode(fixedBody,200,out parsed) && parsed==objectBody,"完整 JSON 响应");
            Check(!VergeReply.Decode(fixedBody.Take(fixedBody.Length-3).ToArray(),200,out parsed),"不完整 HTTP 响应不能使用");
            string chunked="HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n"+
                objectBody.Length.ToString("x")+"\r\n"+objectBody+"\r\n0\r\n\r\n";
            Check(VergeReply.Decode(Encoding.ASCII.GetBytes(chunked),200,out parsed) && parsed==objectBody,"分块响应");
            Check(VergeReply.Decode(Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\n\r\n"),204,out parsed),"配置变更回执");
            foreach(var bad in new[]{"HTTP/1.1 403 Forbidden\r\nContent-Length: 1\r\n\r\nx",
                "HTTP/1.1 200 OK\r\nContent-Length: 100000000\r\n\r\n",
                "HTTP/1.1 200 OK\r\nContent-Length: 1\r\nTransfer-Encoding: chunked\r\n\r\n4\r\nbody\r\n0\r\n\r\n",
                "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nContent-Length: 3\r\n\r\nabc",
                "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\nzz\r\nx\r\n"})
                Refuse(()=>{string ignored;VergeReply.Decode(Encoding.ASCII.GetBytes(bad),200,out ignored);},"不采纳异常内核响应");
            Check(VergeClient.PipeAllowed("verge-mihomo-production-"+new string('a',64)) &&
                !VergeClient.PipeAllowed("verge-mihomo-production-other") && !VergeClient.PipeAllowed("remote"),"只使用本机指定类型的管道");
            var plan=RemotePlan.Create(Baseline(),Pair(),Before(),90);
            var patch=VergeClient.Body(plan,true);
            var pay=JsonData.Read(patch);
            Check(pay.Count==1 && pay.ContainsKey("tun") && (pay["tun"] as Map).Count==8 && !patch.Contains("proxy-groups"),
                "只向内核提交八个必要的临时字段");
            Check(!VergeClient.Body(plan,false).Contains("1.1.1.1"),"恢复请求不残留目标");
            var table=new byte[104];
            table[8]=7;
            table[12]=2;
            table[16]=192;
            table[17]=168;
            table[18]=10;
            table[40]=24;
            table[44]=2;
            table[84]=18;
            var r=WindowsNetwork.Row(table);
            Check(r.Index==7 && r.Prefix=="192.168.10.0/24" && r.Key.EndsWith("|18"),"读取 IPv4 路由结构偏移");
            table[12]=23;table[16]=table[17]=table[18]=0;
            table[20]=0x26;table[21]=0x06;
            table[40]=32;table[44]=23;
            Check(WindowsNetwork.Row(table).Prefix=="2606::/32","读取 IPv6 路由结构偏移");
            Refuse(()=>WindowsNetwork.Row(new byte[10]),"拒绝错位记录");
            var system=JsonData.Read("{\"mode\":\"rule\",\"mixed-port\":7890,\"allow-lan\":false,\"sniffing\":false}");
            system["tun"]=Baseline();
            Check(VergeClient.Tun(system,7890,true)!=null,"限制内核运行模式");
            Refuse(()=>VergeClient.Tun(system,7891,true),"不使用已变化的端口");
            system["mode"]="global";
            Refuse(()=>VergeClient.Tun(system,7890,true),"不接管全局代理模式");
            Check(VergeClient.Tun(system,7890,false)!=null,"恢复阶段允许读取原设备，保留其他设置变更");
        }

        internal sealed class StandIn : IRemoteIO, IRemoteGuard
        {
            public int Opened,Started,Stopped,Signalled,Pulses;
            public bool MissPulse,Established,Uu,Playing,Hold,NoApp,Attempt,CancelAtRestore;
            public bool FailProof,ConnectedDuringProof,Shared;
            public bool PlayAtSend;
            public bool ProtectedActivity() { return Playing; }
            public int Proofs;
            public Action<StandIn> Hook;
            public bool Renew(long until) { Pulses++;return !MissPulse && Alive && until>Now; }
            public bool Alive { get; set; }
            public bool BadGuard,LostReceipt,FailStop,StopDuringArm,Foreign,EarlyExit,NewRoute,LateChange,DelayRefresh;
            public int Now;
            public RemotePlan Plan;
            public Map Tun;
            public string Identity="verified";
            public CancellationTokenSource Cancel=new CancellationTokenSource();
            public List<int> Updates=new List<int>();
            public long Milliseconds { get { return Now; } }
            public int StopAt=4500;
            public bool Interactive { get; set; }
            public string[] Current=Pair();
            public StandIn()
            {
                Tun=Baseline();
                Plan=RemotePlan.Create(Tun,Pair(),Before(),90);
            }
            public RemotePreview Check(int duration,string device)
            {
                return new RemotePreview(Identity,RemotePlan.Create(Tun,Current,Before(),duration,device),Now);
            }
            public RemotePreview Preview { get { return new RemotePreview("verified",Plan,0); } }
            public Map Read(bool strict) { return Tun; }
            public NetworkView State(string device,bool includeTcp)
            {
                if(LateChange && includeTcp) { var changed=Before();changed.Accelerator=true;return changed; }
                var view=JsonData.Is(Tun,"enable",true)?During(Plan):Before();
                view.ClientRunning=!NoApp;
                view.Accelerator=Uu;
                view.Busy=Playing;
                view.Hold=Hold;
                if(Established)view.ClientConnections.Add(IPAddress.Parse(Pair()[0]));
                if(Shared)view.Connected.Add(IPAddress.Parse("1.0.0.1"));
                if(Attempt)view.ClientAttempts.Add(IPAddress.Parse(Current[0]));
                if(view.DeviceIndex==0)return view;
                if(NewRoute) view.Routes.Add(new NetworkPath("0.0.0.0/1",51,"0.0.0.0",1));
                if(DelayRefresh && Now<500) view.DeviceIndex=0;
                return view;
            }
            public string[] Resolve() { return Current; }
            public string[] Prove(string[] fresh)
            {
                Proofs++;
                if(FailProof)throw new RemoteFault("unverified");
                if(ConnectedDuringProof)Established=true;
                return fresh;
            }
            public string[] ProveAdditional(string[] fresh) { return Prove(fresh); }
            public IRemoteGuard Arm(RemotePreview preview)
            {
                Opened++;
                if(Interactive || preview.Plan.Persistent) Plan=preview.Plan;
                if(BadGuard)throw new RemoteFault("not ready");
                if(StopDuringArm) Cancel.Cancel();
                Alive=!EarlyExit;
                return this;
            }
            public void Apply(RemotePlan plan,bool on,Action send)
            {
                if(on && PlayAtSend)Playing=true;
                if(send!=null)send();
                if(on)
                {
                    Started++;
                    Tun=Plan.Active;
                    if(LostReceipt) throw new IOException("receipt lost");
                }
                else
                {
                    Stopped++;
                    if(CancelAtRestore)Cancel.Cancel();
                    if(FailStop)throw new IOException("no receipt");
                    Tun=Baseline();
                }
            }
            public void Pause(int ms,CancellationToken token)
            {
                if(Interactive && token.CanBeCanceled) token.WaitHandle.WaitOne(3200);
                Now+=ms;
                if(Hook!=null)Hook(this);
                if(Now>=StopAt) Cancel.Cancel();
                if(Started!=0 && Foreign) Tun["device"]="other";
            }
            public void Dispose() { Signalled++;Alive=false; }
            public RemoteResult Start(bool confirmed)
            {
                return RemoteRun.Execute(this,Preview,confirmed,Cancel.Token,seconds=>Updates.Add(seconds));
            }
        }

        static void Lifecycle()
        {
            var none=new StandIn();
            var r=none.Start(false);
            Check(!r.Attempted && none.Opened==0 && none.Started==0,"未勾选影响确认不能开启");
            var stale=new StandIn{Now=1000000};
            Check(!stale.Start(true).Attempted && stale.Opened==0,"不接受过期预览");
            var changed=new StandIn{Identity="changed"};
            Check(!changed.Start(true).Attempted && changed.Opened==0,"更换内核实例需重新确认");
            var diff=new StandIn();
            diff.Current=new[]{"1.0.0.1",Pair()[1]};
            Check(!diff.Start(true).Attempted && diff.Opened==0,"目标变化后不扩张路由");
            foreach(var x in new[]{new StandIn{BadGuard=true},new StandIn{StopDuringArm=true},
                new StandIn{EarlyExit=true},new StandIn{LateChange=true}})
                Check(!x.Start(true).Attempted && x.Started==0 && x.Stopped==0,"恢复未就绪、取消或临时变化时不写入");
            var normal=new StandIn();
            var raced=new StandIn{PlayAtSend=true};
            var refused=raced.Start(true);
            Check(!refused.Attempted && raced.Opened==1 && raced.Signalled==1 &&
                raced.Started==0 && raced.Stopped==0 && refused.Reason.Contains("游戏"),
                "授权及复核通过后，发送前进入游戏仍不得启用网卡或触发无效恢复");
            r=normal.Start(true);
            Check(r.Attempted && r.Verified && r.Restored && normal.Started==1 && normal.Stopped==1 &&
                normal.Signalled==1 && normal.Updates.Count>1,"用户操作后先验证网络，停止后验证恢复并释放守护");
            var full=new StandIn{StopAt=Int32.MaxValue};
            r=full.Start(true);
            Check(r.Verified && r.Restored && full.Now>=90000 && full.Now<91500 &&
                full.Updates.First()<=90 && full.Updates.Last()<=2,"到期停止，不自动续期");
            var lag=new StandIn{DelayRefresh=true};
            Check(lag.Start(true).Verified,"接纳有限的路由安装延迟");
            var lost=new StandIn{LostReceipt=true};
            r=lost.Start(true);
            Check(r.Attempted && !r.Verified && r.Restored && lost.Stopped==1,"开启回执丢失仍恢复，无二次开启");
            var bad=new StandIn{NewRoute=true};
            r=bad.Start(true);
            Check(!r.Verified && r.Restored && bad.Stopped==1,"额外路由触发停止");
            var manual=new StandIn{Foreign=true};
            r=manual.Start(true);
            Check(!r.Restored && manual.Stopped==0,"检测到他人修改不覆盖");
            var failed=new StandIn{FailStop=true};
            r=failed.Start(true);
            Check(!r.Restored && failed.Stopped>0 && failed.Stopped<=3 && !r.Reason.Contains("receipt"),
                "恢复失败时有界重试、隐藏内部响应、保留告警");
            var half=new StandIn();
            half.Tun=half.Plan.Active;
            half.Tun["enable"]=false;
            Check(RemoteRun.Restore(half,half.Plan,false) && half.Stopped==1,"可识别并回退带本次标记的失败网卡");
            var repeat=new StandIn();
            Check(RemoteRun.Restore(repeat,repeat.Plan,false) && repeat.Stopped==0,"重复停止不改配置");
            var timeout=new StandIn{StopAt=Int32.MaxValue};
            var preview=timeout.Preview;
            r=RemoteRun.Execute(timeout,preview,true,timeout.Cancel.Token,seconds=>{
                if(seconds<84) timeout.Current=new[]{"1.0.0.1",Pair()[1]};
            });
            Check(r.Restored && timeout.Now<22000 && timeout.Stopped==1,"运行期间地址变化仅停止，绝不追加目标");
            var killed=new StandIn{StopAt=Int32.MaxValue};
            r=RemoteRun.Execute(killed,killed.Preview,true,killed.Cancel.Token,seconds=>killed.Alive=false);
            Check(r.Restored && killed.Now<5000 && killed.Stopped==1,"独立进程异常退出，主程序恢复");
        }

        static void Indicators()
        {
            string t="2026-11-02T02:06:";
            var now=new DateTime(2026,11,2,2,6,30,DateTimeKind.Utc);
            var health=new RemoteHealth(now.AddSeconds(-22));
            string host=" hostId=remote-control:privatehost-123 ";
            string ok=host+"hasConnection=true initialized=true next=connected";
            string fail=host+"hasConnection=false initialized=false next=error";
            string recent=host+"refreshRecentConversationsFailed=false";
            health.Accept(t+"01.000Z"+ok,now);
            health.Accept(t+"31.000Z"+ok,now);
            health.Accept(t+"10.000Z not-a-host hasConnection=true initialized=true next=connected",now);
            health.Accept(t+"11.000Z"+host+"hasConnection=true initialized=false next=connecting",now);
            Check(!health.Result.Contains("初始化成功"),"不将旧记录、未来记录、不明主机或仅 TCP 成功算作远端在线");
            health.Accept(t+"12.000Z"+recent,now);
            health.Accept(t+"13.000Z"+ok,now);
            Check(health.Result.Contains("初始化成功") && !health.Result.Contains("会话列表已刷新"),"初始化和列表刷新单独记录");
            health.Accept(t+"15.000Z"+recent,now);
            health.Accept(t+"12.000Z"+fail,now);
            Check(health.Result.Contains("会话列表已刷新") && !health.Result.Contains("privatehost"),"按时间组合记录且不显示设备信息");
            health.Accept(t+"16.000Z"+fail,now);
            Check(!health.Result.Contains("初始化成功") && health.Result.Contains("失败"),"后来的超时覆盖此前成功");
            health.Accept(t+"18.000Z"+ok.Replace("privatehost","another"),now);
            Check(health.Result.Contains("多个") && !health.Result.Contains("初始化成功"),"多个主机不混合成一次成功");
            // 桌面与管理器各写一份日志，清理失败连接的记录可能先读到。
            var trace=new[]{
                t+"10.000Z"+host+"next=connecting",
                t+"22.226Z app_server_connection.transport_connect_failed errorMessage=\"Opening handshake has timed out\""+host+"transport=websocket",
                t+"22.226Z"+fail+" previous=connecting",
                t+"22.227Z"+host+"nextError={\"code\":\"connection-failed\",\"message\":\"Opening handshake has timed out\"} nextState=error previousState=connecting",
                t+"22.228Z"+host+"next=disconnected previous=error",
                t+"22.237Z"+host+"nextState=disconnected previousState=error"
            };
            // Windows may cache the directory timestamp until an active log handle is closed.
            var folder=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"ProxyDock-history-"+Guid.NewGuid().ToString("N")));
            var log=Path.Combine(folder.FullName,"client.log");
            try
            {
                var poll=new RemoteHealth(now.AddSeconds(-22));
                File.WriteAllText(log,t+"01.000Z"+ok+"\n"+String.Join("\n",trace)+"\n",new UTF8Encoding(false));
                File.SetLastWriteTimeUtc(log,now.AddHours(-2));
                poll.PollFolder(folder,now);
                Check(poll.Result.Contains("握手超时"),"目录时间过期时仍按真实事件时间判断新握手");
                File.AppendAllText(log,t+"27.000Z"+ok+"\n",new UTF8Encoding(false));
                File.SetLastWriteTimeUtc(log,now.AddHours(-2));
                poll.PollFolder(folder,now);
                Check(poll.Result.Contains("初始化成功"),"文件时间未变化也能看到后续追加的成功记录");
                var later=new RemoteHealth(now.AddMinutes(1));
                later.PollFolder(folder,now.AddMinutes(2));
                Check(!later.Result.Contains("成功") && !later.Result.Contains("超时"),"检查日志尾部不复用上次会话");
            }
            finally { File.Delete(log);folder.Delete(); }
            foreach(var events in new[]{trace,trace.Reverse().ToArray(),new[]{trace[1],trace[2],trace[4]},new[]{trace[3],trace[5]}})
            {
                var attempt=new RemoteHealth(now.AddSeconds(-22));
                foreach(var line in events)attempt.Accept(line,now);
                Check(attempt.Result.Contains("握手超时") && !attempt.Result.Contains("privatehost") &&
                    !attempt.Result.Contains("Opening"),"保留本轮握手超时，清理连接和日志乱序不掩盖原因，也不回显原文");
                attempt.Accept(t+"22.400Z"+host+"next=connecting",now);
                Check(attempt.Result.Contains("正在连接"),"新的连接取代上次握手失败");
                attempt.Accept(t+"22.500Z"+fail,now);
                Check(attempt.Result.Contains("失败") && !attempt.Result.Contains("超时"),"下一轮普通错误不复用上次的超时原因");
                attempt.Accept(t+"23.000Z"+ok,now);
                attempt.Accept(t+"24.000Z"+host+"next=disconnected previous=connected",now);
                Check(attempt.Result.Contains("断开") && !attempt.Result.Contains("超时"),"成功之后的正常断开独立报告");
            }
            var tcpTimeout=new RemoteHealth(now.AddSeconds(-22));
            tcpTimeout.Accept(t+"25.000Z app_server_connection.transport_connect_failed errorCode=ETIMEDOUT"+host+"transport=websocket",now);
            tcpTimeout.Accept(t+"25.001Z"+fail,now);
            tcpTimeout.Accept(t+"25.005Z"+host+"nextState=disconnected previousState=error",now);
            Check(tcpTimeout.Result.Contains("连接超时") && !tcpTimeout.Result.Contains("握手超时"),"建立连接超时和远端握手超时分别报告");
            var ignored=new RemoteHealth(now.AddSeconds(-22));
            ignored.Accept(t+"25.000Z app_server_connection.transport_connect_failed errorCode=ETIMEDOUT hostId=local transport=websocket",now);
            ignored.Accept(t+"25.001Z"+host+"previousError={\"message\":\"Opening handshake has timed out\"} nextState=connecting",now);
            ignored.Accept(t+"25.050Z"+fail,now);
            ignored.Accept(t+"25.051Z"+host+"next=disconnected previous=error",now);
            Check(ignored.Result.Contains("失败") && !ignored.Result.Contains("超时"),"忽略本机超时和重试记录中的历史错误");
            var view=Before();
            WindowsNetwork.Connections(view,new[]{
                new PortRow { Pid=11,Remote=IPAddress.Parse("1.1.1.1"),RemotePort=443,Connecting=true },
                new PortRow { Pid=11,Remote=IPAddress.Parse("1.1.1.2"),RemotePort=80 },
                new PortRow { Pid=11,Remote=IPAddress.Parse("::ffff:1.1.1.3"),RemotePort=443 },
                new PortRow { Pid=11,Remote=IPAddress.Loopback,RemotePort=443 },
                new PortRow { Pid=12,Remote=IPAddress.Parse("1.1.1.4"),RemotePort=443,Connecting=true },
                new PortRow { Pid=11,Listen=true,RemotePort=443 }
            },new HashSet<int>{11});
            Check(view.ClientRunning && view.ClientConnections.Single().ToString()=="1.1.1.3" &&
                view.ClientAttempts.Single().ToString()=="1.1.1.1" && view.Connected.Count==4,
                "只认客户端向外部 443 的实际连接，排除普通代理、监听和其他应用");
            Check(RemoteDns.Request(Pair()[0]).StartsWith("CONNECT 1.1.1.1:443 ") &&
                RemoteDns.Request(Pair()[1]).StartsWith("CONNECT [2606:4700:4700::1111]:443 "),
                "证书握手按系统地址连接，域名固定由应用验证");
            Refuse(()=>RemoteDns.Request("10.0.0.5"),"不向代理提交内网地址");
            Refuse(()=>RemoteDns.Request("1.1.1.1\r\nHost: example.com"),"不允许注入其他目标");
            foreach(var line in new[]{"HTTP/1.1 2000 invalid\r\n\r\n","HTTP/1.1 407 Proxy\r\n\r\n",
                "HTTP/1.1 302 Found\r\n\r\n","HTTP/1.1 200 OK\r\n","HTTP/1.1 200 OK\r\n"+new string('x',8192)+"\r\n\r\n"})
                Check(!RemoteDns.AcceptProxy(new MemoryStream(Encoding.ASCII.GetBytes(line))),"认证、重定向、截断和异常响应均拒绝");
            Check(RemoteDns.AcceptProxy(new MemoryStream(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n"))),
                "只在本机混合端口确认接通后验证远端证书");
        }

        static void ContinuousPolicy()
        {
            Check(RemoteDns.Protocol==System.Security.Authentication.SslProtocols.Tls12,
                "独立 EXE 与交互宿主均显式使用 TLS 1.2，避免旧版框架默认 SSL3 和 TLS 1.0");
            int attempts=0;
            var proof=RemoteDns.Stable(Pair(),ips=>{attempts++;return ips;},()=>new[]{"1.0.0.1",Pair()[1]});
            Check(attempts==2 && proof[0]=="1.0.0.1","验证过程中换址时只读复核一次，不带用旧证书结果");
            attempts=0;
            Refuse(()=>RemoteDns.Stable(Pair(),ips=>ips,()=>new[]{"1.0.0."+(++attempts),Pair()[1]}),
                "预检期间连续变化时拒绝写入");
            attempts=0;
            Refuse(()=>RemoteDns.Stable(Pair(),ips=>{attempts++;throw new RemoteFault("failed");},Pair),
                "校验失败不临时接受任何地址");
            Check(attempts==1,"不重复探测固定失败地址");
            var origin=Before();
            var v4=RemotePlan.Create(Baseline(),Pair().Take(1),origin,-1);
            Check(v4.Persistent && v4.V4Only && v4.Targets.SequenceEqual(new[]{"1.1.1.1/32"}) &&
                JsonData.Strings(v4.Patch(true),"inet6-address").Length==0 &&
                v4.Patch(true).ContainsKey("inet6-address"),"只增强 IPv4 时清空临时接口的 IPv6 网段，不能隐式接管默认路由");
            Check(JsonData.Strings(v4.Patch(false),"inet6-address").SequenceEqual(new[]{"fd00:abcd::1/126"}) &&
                v4.Matches(v4.Active,true),"退出恢复原始虚拟网卡 IPv6 配置");
            var omitted=v4.Active;
            omitted.Remove("inet6-address");
            Check(v4.Owns(omitted),"识别内核省略的空 IPv6 配置");
            omitted["inet6-address"]=new[]{"fd00:ffff::1/126"};
            Check(!v4.Owns(omitted),"IPv6 网段被别人修改时不覆盖");
            v4.CheckNetwork(During(v4));
            var broad=During(v4);
            broad.Routes.Add(new NetworkPath("::/0",51,"::",2));
            Refuse(()=>v4.CheckNetwork(broad),"单栈模式也拒绝额外 IPv6 默认路由");
            Refuse(()=>RemotePlan.Create(Baseline(),Pair().Skip(1),origin,-1),"不支持没有明确 IPv4 目标的增强");
            Refuse(()=>RemotePlan.Create(Baseline(),new[]{"198.18.0.1"},origin,-1),"持续运行拒绝虚假 IPv4 地址");
            var addresses=RemoteDns.Candidates(new[]{"1.1.1.1","2001::1","::1","fc00::123","1.1.1.1"});
            Check(addresses.SequenceEqual(new[]{"1.1.1.1"}),"异常 IPv6 不进入路由，也不阻断 IPv4");
            Refuse(()=>RemoteDns.Candidates(new[]{"127.0.0.1","1.1.1.1"}),"IPv4 有本地记录时拒绝，不尝试探测");
            Refuse(()=>RemoteDns.Candidates(new[]{"1.1.1.1","not:a:host"}),"拒绝伪造的主机名");
            Refuse(()=>RemoteDns.Candidates(Enumerable.Range(1,13).Select(i=>"1.1.1."+i)),"限制候选目标数量");
            Check(RemoteDns.Select(Pair(),ip=>ip.Contains(".")).SequenceEqual(new[]{"1.1.1.1"}),"IPv6 证书不可用时仅保留验证成功的 IPv4");
            Refuse(()=>RemoteDns.Select(Pair(),ip=>ip.Contains(":")),"IPv4 证书不通过拒绝开启");
            Refuse(()=>RemoteDns.Select(new[]{"1.1.1.1","1.0.0.1"},ip=>ip=="1.1.1.1"),"不接管未全部验证的 IPv4 记录");
            Check(RemoteDns.Select(Pair(),ip=>true).SequenceEqual(Pair()),"两类都通过验证时使用完整目标");
            Check(v4.CoversCurrent(new[]{"1.1.1.1","2001::2"}) && !v4.CoversCurrent(new[]{"1.0.0.1"}),
                "只增强 IPv4 时不因 IPv6 轮换重建网卡");
            var game=Before();
            Check(WindowsNetwork.KnownGame(n=>n=="League of Legends") &&
                WindowsNetwork.KnownGame(n=>n=="r5apex") && WindowsNetwork.KnownGame(n=>n=="r5apex_dx12"),
                "切回桌面也能识别英雄联盟对局和 Apex 两种进程");
            Check(!WindowsNetwork.KnownGame(n=>new[]{"LeagueClient","LeagueClientUx","uu","uu_neths_helper"}.Contains(n)),
                "只留大厅、加速器或二者同时运行不视为对局");
            Check(WindowsNetwork.BlockStart(3,false) && WindowsNetwork.BlockStart(5,true) &&
                !WindowsNetwork.BlockStart(2,false) && !WindowsNetwork.BlockStart(5,false) &&
                WindowsNetwork.BlockStart(1,false),"一般忙碌需另查全屏覆盖，独占游戏、锁屏和已知游戏仍禁止开启");
            Check(WindowsNetwork.CoversScreen(-1920,0,0,1080,-1920,0,0,1080) &&
                WindowsNetwork.CoversScreen(-1,-1,1921,1081,0,0,1920,1080),
                "负坐标副屏及略宽于显示器的无边框全屏受保护");
            Check(!WindowsNetwork.CoversScreen(0,0,1920,1040,0,0,1920,1080) &&
                !WindowsNetwork.CoversScreen(0,36,1920,1080,0,0,1920,1080),
                "普通最大化窗口有标题栏或任务栏，不误判成整屏");
            Check(WindowsNetwork.ExcludeShell("Progman") && WindowsNetwork.ExcludeShell("WorkerW") &&
                WindowsNetwork.ExcludeShell("Shell_SecondaryTrayWnd") && !WindowsNetwork.ExcludeShell("GameWindow"),
                "桌面外壳和副屏任务栏不触发对局保护");
            game.Busy=true;
            Refuse(()=>RemotePlan.Create(Baseline(),Pair(),game,-1),"全屏或游戏活动时不启动增强");
        }

        static StandIn LongRun(int stop)
        {
            var io=new StandIn { StopAt=stop };
            io.Plan=RemotePlan.Create(io.Tun,Pair(),Before(),-1);
            return io;
        }

        sealed class FakeRouteWriter : IRouteWriter
        {
            internal readonly List<string> Accepted=new List<string>();
            internal int Opened;
            internal bool Ended,Lost,Wrong,ReleaseIdle;
            public void Bind(RemotePlan plan,NetworkView network,string identity,Map tun) { Opened++; }
            public string[] Sync(string[] approved)
            {
                if(Lost)throw new RemoteFault("模拟失联");
                if(Wrong)return new[]{"8.8.8.8"};
                if(ReleaseIdle)Accepted.RemoveAll(ip=>!approved.Contains(ip));
                foreach(string ip in approved)if(!Accepted.Contains(ip))Accepted.Add(ip);
                return Accepted.ToArray();
            }
            public void Dispose() { Ended=true; }
        }

        static void ContinuousLifecycle()
        {
            var run=LongRun(3700000);
            var result=run.Start(true);
            Check(result.Verified && result.Restored && run.Started==1 && run.Stopped==1 && run.Now>=3700000 &&
                run.Pulses>300 && run.Updates.First()==-1,"模拟超过一小时，保持原连接并续约，停止只恢复一次");
            var loss=LongRun(120000);
            loss.MissPulse=true;
            result=loss.Start(true);
            Check(result.Restored && loss.Now<45000 && loss.Stopped==1,"恢复进程不响应时尽快撤销");
            var frozen=LongRun(120000);
            frozen.Hook=x=>{ if(x.Now>=5000 && x.Now<6000) x.Now+=60000; };
            result=frozen.Start(true);
            Check(result.Restored && frozen.Now<80000 && frozen.Pulses<=1,"主进程卡顿或长时睡眠后拒绝追补续约");
            var ui=LongRun(170000);
            result=RemoteRun.Execute(ui,ui.Preview,true,ui.Cancel.Token,n=>{},null,()=>ui.Now<15000);
            Check(result.Restored && ui.Now<30000 && ui.Stopped==1 && ui.Pulses==1,
                "窗口失去响应时不再续约，并停止此次增强");
            var neverReady=LongRun(51000);
            result=RemoteRun.Execute(neverReady,neverReady.Preview,true,neverReady.Cancel.Token,n=>{},null,()=>false);
            Check(!result.Attempted && neverReady.Started==0,"开启前界面不再响应时不得发送请求");
            var open=LongRun(125000);
            open.Hook=x=>{ x.Established=true; x.Current=new[]{"1.0.0.1",Pair()[1]}; };
            result=open.Start(true);
            Check(result.Restored && open.Now>=125000 && open.Started==1 && open.Stopped==1,
                "地址变化不打断 ChatGPT 正在使用的 TCP 连接");
            var uu=LongRun(155000);
            uu.Hook=x=>{ x.Uu=true; x.Attempt=true; x.Current=new[]{"1.0.0.1",Pair()[1]}; };
            result=uu.Start(true);
            Check(result.Restored && uu.Now>=155000 && uu.Started==1 && uu.Stopped==1,"UU 进程启动后不自动换路由，不因进程变化立即切网");
            var parallel=LongRun(50000);
            parallel.Hook=x=>{ x.Uu=true; x.Attempt=true; x.Established=true; x.Current=new[]{"1.0.0.1",Pair()[1]}; };
            var added=new FakeRouteWriter();
            result=RemoteRun.Execute(parallel,parallel.Preview,true,parallel.Cancel.Token,v=>{},null,null,added);
            Check(result.Restored && parallel.Started==1 && parallel.Stopped==1 && parallel.Proofs>0 &&
                added.Accepted.Contains("1.0.0.1") && added.Ended && added.Opened==1,
                "UU 热换址在旧连接存活期间也校验新地址，不重启临时网卡");
            var delayed=LongRun(20000);
            delayed.Current=new[]{"1.0.0.1",Pair()[1]};
            var delayedWriter=new FakeRouteWriter();
            result=RemoteRun.Execute(delayed,delayed.Preview,true,delayed.Cancel.Token,v=>{},null,null,delayedWriter);
            Check(result.Verified && result.Restored && delayed.Started==1 && delayed.Plan.Targets.Contains("1.0.0.1/32") &&
                !delayed.Plan.Targets.Contains("1.1.1.1/32"),"换址授权期间 DNS 轮换，同一内核与配置下采用重新核验的候选");
            var different=LongRun(20000);
            different.Identity="other";
            result=RemoteRun.Execute(different,different.Preview,true,different.Cancel.Token,v=>{},null,null,new FakeRouteWriter());
            Check(!result.Attempted && different.Started==0,"换址授权期间内核实例变化必须拒绝");
            var scoped=LongRun(20000);
            scoped.Plan=RemotePlan.Create(scoped.Tun,new[]{"1.1.1.1"},Before(),-1);
            result=RemoteRun.Execute(scoped,scoped.Preview,true,scoped.Cancel.Token,v=>{},null,null,new FakeRouteWriter());
            Check(!result.Attempted && scoped.Started==0,"单栈预览不能在确认后扩张到双栈");
            foreach(var fault in new[]{new FakeRouteWriter { Lost=true },new FakeRouteWriter { Wrong=true }})
            {
                var problem=LongRun(90000);
                result=RemoteRun.Execute(problem,problem.Preview,true,problem.Cancel.Token,v=>{},null,null,fault);
                Check(fault.Ended && problem.Started==1 && problem.Stopped==1 && result.Restored && problem.Now<14000,
                    "换址助手失联或越权回执触发退出和恢复");
            }
            var play=LongRun(45000);
            play.Hook=x=>{ x.Playing=true; x.Uu=true; x.Current=new[]{"1.0.0.1",Pair()[1]}; };
            var updater=new FakeRouteWriter();
            result=RemoteRun.Execute(play,play.Preview,true,play.Cancel.Token,v=>{},null,null,updater);
            Check(play.Started==1 && play.Proofs==0 && updater.Accepted.Count==0 && result.Restored,"识别到对局时不接管新地址");
            var failedProof=LongRun(51000);
            failedProof.Hook=parallel.Hook;
            failedProof.FailProof=true;
            var empty=new FakeRouteWriter();
            result=RemoteRun.Execute(failedProof,failedProof.Preview,true,failedProof.Cancel.Token,v=>{},null,null,empty);
            Check(failedProof.Started==1 && failedProof.Proofs>0 && empty.Accepted.Count==0 && result.Restored &&
                failedProof.Now>=51000,"动态地址证书失败时保持旧网卡，不授予地址");
            var mixed=LongRun(7300000);
            mixed.Hook=x=>{x.Current=new[]{x.Now%140000<70000?"1.0.0.1":"8.8.4.4",Pair()[1]};
                x.Uu=x.Now%120000<60000;x.Established=true;x.Playing=x.Now%96000>72000;};
            var changing=new FakeRouteWriter { ReleaseIdle=true };
            result=RemoteRun.Execute(mixed,mixed.Preview,true,mixed.Cancel.Token,v=>{},null,null,changing);
            Check(result.Verified && result.Restored && mixed.Started==1 && mixed.Stopped==1 &&
                mixed.Now>=7300000 && mixed.Pulses>700 && mixed.Proofs>70,
                "双小时模拟跨多次换址、加速器切换和对局，不重复启停原网卡");
            var game=LongRun(155000);
            game.Hook=x=>{ x.Playing=true; x.Attempt=true; x.Current=new[]{"1.0.0.1",Pair()[1]}; };
            result=game.Start(true);
            Check(result.Restored && game.Now>=155000 && game.Started==1,"全屏游戏期间冻结自动重建");
            var notification=LongRun(155000);
            notification.Hook=x=>{x.Hold=true; x.Attempt=true; x.Current=new[]{"1.0.0.1",Pair()[1]};};
            result=notification.Start(true);
            Check(result.Restored && notification.Started==1 && notification.Now>=155000,"系统忙碌时也不自动重建");
            var offline=LongRun(90000);
            offline.Hook=x=>x.NoApp=x.Now>=2000;
            result=offline.Start(true);
            Check(result.Restored && offline.Now<35000 && offline.Stopped==1,"ChatGPT 持续退出后自动恢复");
            var noise=LongRun(150000);
            noise.Hook=x=>{ x.Current=new[]{"1.0.0.1",Pair()[1]}; };
            result=noise.Start(true);
            Check(result.Restored && noise.Started==1 && noise.Now>=150000,"只有 DNS 漂移、没有 ChatGPT 重试时不改网卡");
            var retry=LongRun(149000);
            retry.Hook=x=>{ x.Attempt=true; x.Current=new[]{"1.0.0.1",Pair()[1]}; };
            result=retry.Start(true);
            Check(result.Restored && retry.Now>=149000 && retry.Started==2 && retry.Stopped==2 &&
                retry.Plan.Targets.Contains("1.0.0.1/32") && !retry.Plan.Targets.Contains("1.1.1.1/32") &&
                retry.Signalled==2,"无原连接且观察到新地址重试，先恢复再复核，只替换不累积");
            var uncertain=LongRun(120000);
            uncertain.FailStop=true;
            uncertain.Hook=retry.Hook;
            result=uncertain.Start(true);
            Check(!result.Restored && uncertain.Started==1 && result.LastPlan.Device==uncertain.Plan.Device && result.LastPlan.Owns(uncertain.Tun),
                "撤销结果未知，不启动新一轮并保留准确恢复凭据");
            var abort=LongRun(120000);
            abort.Hook=x=>{retry.Hook(x);if(x.Stopped>0)x.Cancel.Cancel();};
            abort.CancelAtRestore=true;
            result=abort.Start(true);
            Check(result.Restored && abort.Started==1,"切换期间收到停止请求，不再开启");
            var lateDns=LongRun(100000);
            lateDns.FailProof=true;
            lateDns.Hook=retry.Hook;
            result=lateDns.Start(true);
            Check(result.Restored && lateDns.Started==1 && lateDns.Proofs==1 && lateDns.Now>=100000,
                "换址前验证失败，保持原网卡，避免持续重试");
            var race=LongRun(110000);
            race.ConnectedDuringProof=true;
            race.Hook=retry.Hook;
            result=race.Start(true);
            Check(result.Restored && race.Started==1 && race.Proofs==1,"新地址验证中旧会话恢复，放弃换址");
            var foreignUse=LongRun(140000);
            foreignUse.Shared=true;
            foreignUse.Hook=retry.Hook;
            result=foreignUse.Start(true);
            Check(result.Restored && foreignUse.Started==1 && foreignUse.Proofs==0,"其他程序占用新地址时不接管");
            var clash=LongRun(120000);
            clash.Hook=x=>{ retry.Hook(x);x.Identity="new-service"; };
            result=clash.Start(true);
            Check(result.Restored && clash.Started==1,"不同内核实例不能沿用上一轮的同意");
        }

        static StandIn Fixture()
        {
            var sim=new StandIn();
            sim.Plan=RemotePlan.Create(Baseline(),Pair(),Before(),90,"PD-0123456789ab");
            return sim;
        }

        static int FakeGuard(string flag)
        {
            bool foreign=flag=="--fake-external",timeout=flag=="--fake-timeout";
            var sim=Fixture();
            bool persistent=new[]{"--fake-renew","--fake-expire","--fake-broken","--fake-invalid"}.Contains(flag);
            if(persistent)sim.Plan=RemotePlan.Create(Baseline(),Pair(),Before(),-1,"PD-0123456789ab");
            int result=RemoteGuard.Run(()=>sim,delegate {
                sim.Tun=sim.Plan.Active;
                if(foreign)sim.Tun["device"]="unrelated";
                if(timeout)sim.Now=90000;
                if(persistent)sim.Now=flag=="--fake-expire"?45000:8000;
            });
            if(sim.Started!=0 || (foreign && sim.Stopped!=0)) return 21;
            if(!foreign && sim.Stopped!=1) return 22;
            return result;
        }

        static void ContinuousGuard()
        {
            var sim=LongRun(50000);
            var preview=sim.Preview;
            string frame=RemoteGuard.Frame(preview,45000);
            Check(RemoteGuard.Validate(sim,frame).Signature==preview.Signature &&
                !frame.Contains("2606:") && frame.Length<300,"持续模式签名独立校验，没有用户地址或凭据");
            Refuse(()=>RemoteGuard.Validate(sim,RemoteGuard.Frame(preview,45001)),"持续模式不能无限延长首次保护期限");
            var invalid=JsonData.Read(frame); invalid["v4"]=true;
            Refuse(()=>RemoteGuard.Validate(sim,JsonData.Write(invalid)),"守护不能接受与签名矛盾的单栈标记");
            long deadline=45000;
            foreach(string cmd in new[]{"KEEP 45000","KEEP 90000","KEEP 123","KEEP -1","PULSE","KEEP  53000","KEEP 5e4",null})
                Check(!RemoteGuard.AcceptRenewal(true,cmd,8000,ref deadline) && deadline==45000,"拒绝越时、重放、无效或空心跳");
            Check(!RemoteGuard.AcceptRenewal(false,"KEEP 53000",8000,ref deadline),"限时运行拒绝被转换为持续运行");
            Check(RemoteGuard.AcceptRenewal(true,"KEEP 53000",8000,ref deadline) && deadline==53000,"限期内心跳可续约");
            Check(!RemoteGuard.AcceptRenewal(true,"KEEP 98000",53000,ref deadline) && deadline==53000,
                "到期后的迟到消息不能恢复租期");
            string own=System.Reflection.Assembly.GetExecutingAssembly().Location;
            var fixedPlan=RemotePlan.Create(Baseline(),Pair(),Before(),-1,"PD-0123456789ab");
            var fixedPreview=new RemotePreview("verified",fixedPlan,0);
            foreach(var flag in new[]{"--fake-renew","--fake-expire","--fake-broken","--fake-invalid"})
            {
                using(var process=Process.Start(RemoteGuard.Hidden(own,flag)))
                {
                    process.StandardInput.WriteLine(RemoteGuard.Frame(fixedPreview,45000));
                    process.StandardInput.Flush();
                    var reply=process.StandardOutput.ReadLineAsync();
                    Check(reply.Wait(9000) && reply.Result=="PD-READY","独立持续守护进程就绪 "+flag);
                    if(flag=="--fake-renew")
                    {
                        process.StandardInput.WriteLine("KEEP 53000");
                        process.StandardInput.Flush();
                        var receipt=process.StandardOutput.ReadLineAsync();
                        Check(receipt.Wait(5000) && receipt.Result=="KEEP 53000","独立子进程确认保护期限");
                        process.StandardInput.WriteLine("DONE");
                        process.StandardInput.Flush();
                    }
                    else if(flag=="--fake-invalid")
                    {
                        process.StandardInput.WriteLine("KEEP 99999999");
                        process.StandardInput.Flush();
                    }
                    else if(flag=="--fake-broken")process.StandardInput.Close();
                    Check(process.WaitForExit(10000) && process.ExitCode==0,"续约、失联、超期或协议错误均能撤销 "+flag);
                }
            }
        }

        static void GuardTests()
        {
            var preview=Fixture().Preview;
            string frame=RemoteGuard.Frame(preview,90000);
            Check(!frame.Contains("2606:") && !frame.Contains("any:53") && !frame.Contains("1.1.1.1") &&
                !frame.Contains("verified"),"进程间只传递标记、时限和校验摘要");
            var test=Fixture();
            RemoteGuard.Validate(test,frame);
            Check(test.Opened==0 && test.Started==0,"恢复进程没有开启动作");
            foreach(string field in new[]{"key","device","seconds","until"})
            {
                var data=JsonData.Read(frame);
                data[field]=field=="seconds"?(object)600:field=="until"?(object)90001:"invalid";
                Refuse(()=>RemoteGuard.Validate(test,JsonData.Write(data)),"守护校验拒绝无效字段 "+field);
            }
            Refuse(()=>RemoteGuard.Validate(test,frame.PadRight(850,' ')),"限制传入消息大小");
            var changed=Fixture();
            changed.Current=new[]{"1.0.0.1",Pair()[1]};
            Refuse(()=>RemoteGuard.Validate(changed,frame),"恢复进程独立核对地址和网卡基线");
            string own=System.Reflection.Assembly.GetExecutingAssembly().Location;
            foreach(string mode in new[]{"--fake-normal","--fake-eof","--fake-external","--fake-timeout"})
            {
                using(var process=Process.Start(RemoteGuard.Hidden(own,mode)))
                {
                    process.StandardInput.WriteLine(frame);
                    process.StandardInput.Flush();
                    var reply=process.StandardOutput.ReadLineAsync();
                    Check(reply.Wait(9500) && reply.Result=="PD-READY","隔离子进程就绪 "+mode);
                    if(mode=="--fake-normal") process.StandardInput.WriteLine("DONE");
                    if(mode!="--fake-timeout")process.StandardInput.Close();
                    Check(process.WaitForExit(11000) && (mode=="--fake-external" ? process.ExitCode==2 :
                        process.ExitCode==0),"隔离子进程处理正常退出、异常断开与用户干预 "+mode);
                }
            }
        }

        static void PipeRoundTrip()
        {
            foreach(bool write in new[]{false,true})
            {
                string name="proxydock-fixture-"+Guid.NewGuid().ToString("N");
                int self=Process.GetCurrentProcess().Id, notified=0;
                var plan=RemotePlan.Create(Baseline(),Pair(),Before(),90);
                string payload=write?VergeClient.Body(plan,true):null;
                using(var server=new System.IO.Pipes.NamedPipeServerStream(name,System.IO.Pipes.PipeDirection.InOut,1,
                    System.IO.Pipes.PipeTransmissionMode.Byte,System.IO.Pipes.PipeOptions.Asynchronous))
                {
                    var mock=Task.Run(()=>{
                        server.WaitForConnection();
                        using(var reader=new StreamReader(server,Encoding.UTF8,false,256,true))
                        {
                            string action=reader.ReadLine();
                            string line;
                            int bytes=-1;
                            while((line=reader.ReadLine())!="")
                            {
                                if(line==null) throw new IOException();
                                if(line.StartsWith("Content-Length: "))bytes=Int32.Parse(line.Substring(16));
                            }
                            if(bytes<0 || bytes>3000)return false;
                            var body=new char[bytes];
                            reader.ReadBlock(body,0,bytes);
                            string response=write?"HTTP/1.1 204 No Content\r\n\r\n":
                                "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n2\r\n{}\r\n0\r\n\r\n";
                            byte[] encoded=Encoding.UTF8.GetBytes(response);
                            server.Write(encoded,0,5);
                            server.Write(encoded,5,encoded.Length-5);
                            server.Flush();
                            return action==(write?"PATCH /configs HTTP/1.1":"GET /configs HTTP/1.1") &&
                                new string(body)==(payload??"");
                        }
                    });
                    using(var client=VergeClient.ConnectLocal(name,self))
                    {
                        string answer=VergeClient.Transfer(client,false,payload,()=>notified++,Stopwatch.StartNew());
                        Check(mock.Wait(3000) && mock.Result && answer==(write?"":"{}") && notified==1,
                            "隔离管道完成带进程校验的"+(write?"模拟修改":"分块读取"));
                    }
                }
            }
            string mismatch="proxydock-fixture-"+Guid.NewGuid().ToString("N");
            using(var server=new System.IO.Pipes.NamedPipeServerStream(mismatch,System.IO.Pipes.PipeDirection.InOut))
            {
                Refuse(()=>{using(var client=VergeClient.ConnectLocal(mismatch,-1)){}},
                    "不同服务进程不能接收管道请求");
            }
        }

        static void PipeDiscovery()
        {
            string name="proxydock-offline-"+Guid.NewGuid().ToString("N");
            using(var dummy=new System.IO.Pipes.NamedPipeServerStream(name,System.IO.Pipes.PipeDirection.InOut))
            {
                Check(VergeClient.FindPipeNames(name).Single()==name,
                    "离线临时管道可按名称发现，未连接任何代理服务");
            }
        }

        static void SerializeWrites()
        {
            int inside=0, peak=0, finished=0;
            using(var go=new ManualResetEvent(false))
            {
                Action writer=delegate{
                    go.WaitOne();
                    RemoteWrite.Exclusive(delegate {
                        int n=Interlocked.Increment(ref inside);
                        if(n>peak) peak=n;
                        Thread.Sleep(35);
                        Interlocked.Decrement(ref inside);
                        Interlocked.Increment(ref finished);
                    });
                };
                var first=Task.Run(writer);var second=Task.Run(writer);
                go.Set();
                Check(Task.WaitAll(new[]{first,second},4000) && finished==2 && peak==1,
                    "倒计时和手动停止并发进入写入点时串行核对");
            }
            try { RemoteWrite.Exclusive(()=>{throw new IOException();}); } catch(IOException) { }
            RemoteWrite.Exclusive(()=>finished++);
            Check(finished==3,"写入异常会释放互斥锁");
        }

        static void PackagedGuard(string binary)
        {
            using(var p=Process.Start(RemoteGuard.Hidden(binary,"--remote-guard")))
            {
                // 输入缺少任何有效字段，必须在读本机状态之前被拒绝。没有可激活网络的开关。
                p.StandardInput.WriteLine("{}");
                p.StandardInput.Close();
                var answer=p.StandardOutput.ReadLineAsync();
                Check(answer.Wait(8000) && answer.Result=="PD-REJECTED" &&
                    p.WaitForExit(4000) && p.ExitCode==3,"实际桌面 EXE 的隐藏恢复入口能拒绝无效消息并退出");
            }
        }

        public static int Main(string[] args)
        {
            try
            {
                if(args.Length==3 && args[0]=="--route-lease")return LeaseTests.Peer(args);
                if(args.Length==1 && args[0].StartsWith("--fake-")) return FakeGuard(args[0]);
                Console.OutputEncoding = new UTF8Encoding(false);
                Policy();
                Messages();
                Lifecycle();
                Indicators();
                ContinuousPolicy();
                ContinuousLifecycle();
                LeaseTests.Run();
                GuardTests();
                ContinuousGuard();
                SerializeWrites();
                PipeDiscovery();
                PipeRoundTrip();
                if(args.Length==2 && args[0]=="--packaged") PackagedGuard(Path.GetFullPath(args[1]));
                Console.WriteLine("PASS Remote "+count);
                return 0;
            }
            catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}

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
                v.Routes.Add(new NetworkPath(prefix,51,prefix.Contains(":") ? "::" : "0.0.0.0",0));
            v.Routes.Add(new NetworkPath("28.0.0.0/30",51,"0.0.0.0",256));
            v.Routes.Add(new NetworkPath("224.0.0.0/4",51,"0.0.0.0",256));
            v.Routes.Add(new NetworkPath("ff00::/8",51,"::",256));
            v.Routes.Add(new NetworkPath("fe80::/64",51,"::",256));
            return v;
        }

        static void Policy()
        {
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
            public int Opened,Started,Stopped,Signalled;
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
                if(!JsonData.Is(Tun,"enable",true))return Before();
                var view=During(Plan);
                if(NewRoute) view.Routes.Add(new NetworkPath("0.0.0.0/1",51,"0.0.0.0",1));
                if(DelayRefresh && Now<500) view.DeviceIndex=0;
                return view;
            }
            public string[] Resolve() { return Current; }
            public IRemoteGuard Arm(RemotePreview preview)
            {
                Opened++;
                if(Interactive) Plan=preview.Plan;
                if(BadGuard)throw new RemoteFault("not ready");
                if(StopDuringArm) Cancel.Cancel();
                Alive=!EarlyExit;
                return this;
            }
            public void Apply(RemotePlan plan,bool on,Action send)
            {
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
                    if(FailStop)throw new IOException("no receipt");
                    Tun=Baseline();
                }
            }
            public void Pause(int ms,CancellationToken token)
            {
                if(Interactive && token.CanBeCanceled) token.WaitHandle.WaitOne(3200);
                Now+=ms;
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

        static StandIn Fixture()
        {
            var sim=new StandIn();
            sim.Plan=RemotePlan.Create(Baseline(),Pair(),Before(),90,"PD-0123456789ab");
            return sim;
        }

        static int FakeGuard(bool foreign,bool timeout)
        {
            var sim=Fixture();
            int result=RemoteGuard.Run(()=>sim,delegate {
                sim.Tun=sim.Plan.Active;
                if(foreign)sim.Tun["device"]="unrelated";
                if(timeout)sim.Now=90000;
            });
            if(sim.Started!=0 || (foreign && sim.Stopped!=0)) return 21;
            if(!foreign && sim.Stopped!=1) return 22;
            return result;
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
                if(args.Length==1 && args[0].StartsWith("--fake-")) return FakeGuard(args[0]=="--fake-external",args[0]=="--fake-timeout");
                Console.OutputEncoding = new UTF8Encoding(false);
                Policy();
                Messages();
                Lifecycle();
                GuardTests();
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

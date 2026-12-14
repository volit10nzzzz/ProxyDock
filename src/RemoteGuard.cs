using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ProxyDock
{
    using Map = Dictionary<string,object>;

    internal sealed class WindowsRemote : IRemoteIO
    {
        [DllImport("kernel32.dll",ExactSpelling=true)]
        static extern ulong GetTickCount64();

        VergeClient service;
        readonly bool restoreOnly;
        internal bool OnlyV4;
        internal WindowsRemote(bool recovery=false) { restoreOnly=recovery; }
        public long Milliseconds { get { return (long)GetTickCount64(); } }
        public bool ProtectedActivity() { return WindowsNetwork.ProtectedActivity(); }
        public RemotePreview Check(int duration,string device)
        {
            RemoteFault.Require(!WindowsNetwork.DomainAdapter(),
                "已发现 Clash 域名专用网卡，无需再开临时路由。请直接在 ChatGPT 里选择远端设备。");
            var next=VergeClient.Discover();
            var config=next.Read(true);
            var addresses=Resolve();
            var view=State(device,true);
            if(duration==RemotePlan.Continuous)
            {
                RemoteFault.Require(view.ClientRunning,"请先打开 ChatGPT 桌面应用，并在此电脑选择要控制的设备。");
                var candidates=RemoteDns.Candidates(addresses);
                if(restoreOnly)
                {
                    // 恢复进程不做外部证书探测。自行查询系统地址后核对相同或更小的清单。
                    addresses=OnlyV4?candidates.Where(ip=>ip.Contains(".")).ToArray():candidates;
                }
                else
                {
                    addresses=RemoteDns.Stable(candidates,ips=>{
                        RemotePlan.Create(config,ips,view,duration,device);
                        return RemoteDns.Verified(next,ips);
                    },Resolve);
                    view=State(device,true);
                    RemoteFault.Require(view.ClientRunning,"检查期间 ChatGPT 已退出，请重新打开后检查。");
                }
            }
            var plan=RemotePlan.Create(config,addresses,view,duration,device);
            service=next;
            return new RemotePreview(next.Identity,plan,Milliseconds);
        }
        public Map Read(bool strict) { return service.Read(strict); }
        public NetworkView State(string device,bool includeTcp) { return WindowsNetwork.Read(device,includeTcp); }
        public string[] Resolve() { return WindowsNetwork.Resolve(); }
        public string[] Prove(string[] fresh)
        {
            RemoteFault.Require(!restoreOnly,"恢复进程不探测新地址。");
            return RemoteDns.Verified(service,fresh);
        }
        public string[] ProveAdditional(string[] fresh)
        {
            RemoteFault.Require(!restoreOnly,"恢复进程不探测新地址。");
            return RemoteDns.VerifyAdditional(service,fresh);
        }
        public IRemoteGuard Arm(RemotePreview preview) { return RemoteGuard.Launch(preview,Milliseconds); }
        public void Apply(RemotePlan plan,bool on,Action send)
        {
            RemoteFault.Require(!on || !restoreOnly,"恢复进程不能开启增强。");
            service.Apply(plan,on,send);
        }
        public void Pause(int ms,CancellationToken token) { token.WaitHandle.WaitOne(ms); }
    }

    // 子进程只读核对自己的快照，不接受路径、用户指定地址或配置内容。它只能尝试撤销同一次操作。
    internal sealed class RemoteGuard : IRemoteGuard
    {
        const string Fault="独立恢复进程未能确认本次设置，请重新检查。";
        const string Ready="PD-READY";
        internal const int LeaseMs=45000;
        internal const int RenewalMs=8000;
        internal static long Span(int duration)
        {
            return duration==RemotePlan.Continuous?LeaseMs:duration*1000L;
        }
        readonly Process child;

        RemoteGuard(Process process) { child=process; }
        public bool Alive
        {
            get { try { return !child.HasExited; } catch { return false; } }
        }

        internal static ProcessStartInfo Hidden(string executable,string argument)
        {
            return new ProcessStartInfo(executable,argument) {
                UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true
            };
        }
        internal static string Frame(RemotePreview preview,long until)
        {
            var frame=new Map{{"key",preview.Signature},{"device",preview.Plan.Device},
                {"seconds",preview.Plan.Duration},{"until",until}};
            if(preview.Plan.Persistent)frame["v4"]=preview.Plan.V4Only;
            return JsonData.Write(frame);
        }
        internal static RemoteGuard Launch(RemotePreview preview,long now)
        {
            var info=Hidden(Assembly.GetExecutingAssembly().Location,"--remote-guard");
            var link=new RemoteGuard(Process.Start(info));
            try
            {
                link.child.StandardInput.WriteLine(Frame(preview,now+Span(preview.Plan.Duration)));
                link.child.StandardInput.Flush();
                var wait=Task.Run(()=>BoundedInput(link.child.StandardOutput));
                RemoteFault.Require(wait.Wait(12500) && wait.Result==Ready && link.Alive,Fault);
                return link;
            }
            catch
            {
                link.Dispose();
                throw new RemoteFault(Fault);
            }
        }
        // 始终只有一个待确认的续约。子进程卡死时不会不断向管道堆积数据。
        public bool Renew(long until)
        {
            try
            {
                string cmd="KEEP "+until.ToString(System.Globalization.CultureInfo.InvariantCulture);
                child.StandardInput.WriteLine(cmd);
                child.StandardInput.Flush();
                var reply=Task.Run(()=>BoundedInput(child.StandardOutput));
                return reply.Wait(2500) && reply.Result==cmd && Alive;
            }
            catch { return false; }
        }

        internal static bool AcceptRenewal(bool enabled,string line,long now,ref long until)
        {
            long next;
            if(!enabled || now>=until || line==null || !line.StartsWith("KEEP ",StringComparison.Ordinal) ||
                !Int64.TryParse(line.Substring(5),System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out next) ||
                next<=until || next>now+LeaseMs || next-now<LeaseMs-5000)return false;
            until=next;
            return true;
        }

        public void Dispose()
        {
            try { child.StandardInput.WriteLine("DONE"); child.StandardInput.Flush(); }
            catch { }
            try { child.StandardInput.Close(); } catch { }
            try { child.WaitForExit(2500); } catch { }
            child.Dispose();
        }

        static string BoundedInput(TextReader reader)
        {
            var line=new System.Text.StringBuilder();
            for(int i=0;i<=512;i++)
            {
                int b=reader.Read();
                if(b<0)return null;
                if(b==10)return line.ToString().TrimEnd('\r');
                if(b>127 || b==0)return null;
                line.Append((char)b);
            }
            return null;
        }

        static long Deadline(Map data)
        {
            object value=JsonData.Get(data,"until");
            RemoteFault.Require(value is int || value is long,Fault);
            return Convert.ToInt64(value);
        }

        internal static RemotePreview Validate(IRemoteIO io,string frame)
        {
            RemoteFault.Require(!String.IsNullOrEmpty(frame) && frame.Length<=512,Fault);
            Map data=JsonData.Read(frame);
            string device=JsonData.Get(data,"device") as string;
            string key=JsonData.Get(data,"key") as string;
            object duration=JsonData.Get(data,"seconds");
            bool persistent=Object.Equals(duration,RemotePlan.Continuous);
            RemoteFault.Require((persistent?data.Count==5 && JsonData.Get(data,"v4") is bool:data.Count==4) &&
                duration is int && RemotePlan.Durations.Contains((int)duration) &&
                Regex.IsMatch(device??"",RemotePlan.DevicePattern) && Regex.IsMatch(key??"",@"\A[A-Za-z0-9+/]{43}=\z"),Fault);
            long until=Deadline(data);
            RemoteFault.Require(until>io.Milliseconds && until<=io.Milliseconds+Span((int)duration),Fault);
            var windows=io as WindowsRemote;
            if(windows!=null)windows.OnlyV4=JsonData.Is(data,"v4",true);
            var check=io.Check((int)duration,device);
            RemoteFault.Require(check.Signature==key && until>io.Milliseconds+6000 &&
                (!persistent || JsonData.Is(data,"v4",check.Plan.V4Only)),Fault);
            return check;
        }

        internal static int Run(Func<IRemoteIO> create,Action afterReady)
        {
            try
            {
                var input=Task.Run(()=>BoundedInput(Console.In));
                if(!input.Wait(8000) || input.Result==null) return 3;
                var io=create();
                var preview=Validate(io,input.Result);
                long until=Deadline(JsonData.Read(input.Result));
                Console.Out.WriteLine(Ready);
                Console.Out.Flush();
                bool normal=false;
                try
                {
                    if(afterReady!=null)afterReady();
                    // .NET Framework 的 Console.In 是同步读取器。读取必须在另一线程，计时器不能被阻塞。
                    var command=Task.Run(()=>BoundedInput(Console.In));
                    while(io.Milliseconds<until)
                    {
                        if(command.Wait((int)Math.Max(1,Math.Min(500L,until-io.Milliseconds))))
                        {
                            string line=command.Result;
                            normal=line=="DONE";
                            if(normal || !AcceptRenewal(preview.Plan.Persistent,line,io.Milliseconds,ref until))break;
                            Console.Out.WriteLine(line);
                            Console.Out.Flush();
                            command=Task.Run(()=>BoundedInput(Console.In));
                        }
                    }
                }
                catch { }
                return RemoteRun.Restore(io,preview.Plan,!normal)?0:2;
            }
            catch { return 3; }
        }
    }
}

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
        public long Milliseconds { get { return (long)GetTickCount64(); } }
        public RemotePreview Check(int duration,string device)
        {
            var next=VergeClient.Discover();
            var config=next.Read(true);
            var addresses=Resolve();
            var view=State(device,true);
            var plan=RemotePlan.Create(config,addresses,view,duration,device);
            service=next;
            return new RemotePreview(next.Identity,plan,Milliseconds);
        }
        public Map Read(bool strict) { return service.Read(strict); }
        public NetworkView State(string device,bool includeTcp) { return WindowsNetwork.Read(device,includeTcp); }
        public string[] Resolve() { return WindowsNetwork.Resolve(); }
        public IRemoteGuard Arm(RemotePreview preview) { return RemoteGuard.Launch(preview,Milliseconds); }
        public void Apply(RemotePlan plan,bool on,Action send) { service.Apply(plan,on,send); }
        public void Pause(int ms,CancellationToken token) { token.WaitHandle.WaitOne(ms); }
    }

    // 子进程只读核对自己的快照，不接受路径、用户指定地址或配置内容。它只能尝试撤销同一次操作。
    internal sealed class RemoteGuard : IRemoteGuard
    {
        const string Fault="独立恢复进程未能确认本次设置，请重新检查。";
        const string Ready="PD-READY";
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
            return JsonData.Write(new Map{{"key",preview.Signature},{"device",preview.Plan.Device},
                {"seconds",preview.Plan.Duration},{"until",until}});
        }
        internal static RemoteGuard Launch(RemotePreview preview,long now)
        {
            var info=Hidden(Assembly.GetExecutingAssembly().Location,"--remote-guard");
            var link=new RemoteGuard(Process.Start(info));
            try
            {
                link.child.StandardInput.WriteLine(Frame(preview,now+preview.Plan.Duration*1000L));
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
            RemoteFault.Require(data.Count==4 && duration is int && RemotePlan.Durations.Contains((int)duration) &&
                Regex.IsMatch(device??"",RemotePlan.DevicePattern) && Regex.IsMatch(key??"",@"\A[A-Za-z0-9+/]{43}=\z"),Fault);
            long until=Deadline(data);
            RemoteFault.Require(until>io.Milliseconds && until<=io.Milliseconds+(int)duration*1000L,Fault);
            var check=io.Check((int)duration,device);
            RemoteFault.Require(check.Signature==key && until>io.Milliseconds+6000,Fault);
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
                            normal=command.Result=="DONE";
                            break;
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

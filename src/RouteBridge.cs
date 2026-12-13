using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace ProxyDock
{
    using Map=Dictionary<string,object>;

    internal interface IRouteWriter : IDisposable
    {
        void Bind(RemotePlan plan,NetworkView network,string identity,Map tun);
        string[] Sync(string[] approved);
    }

    // 主窗口保持普通权限。只有明确选择动态模式后才启动一次具有独立生命周期的助手。
    // 不通过命令行、文件或第三方进程指定目标地址或下一跳。只允许本机同一程序的一次性管道。
    internal sealed class RouteBridge : IRouteWriter
    {
        const string Lost="换址助手未就绪或已退出。可在非对局时重新检查。";
        const string Name="ProxyDock-Routes-";
        readonly NamedPipeServerStream pipe;
        Process child;
        bool bound,closed;

        [DllImport("kernel32.dll",ExactSpelling=true)]
        static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle,out uint pid);

        RouteBridge(NamedPipeServerStream server) { pipe=server; }
        internal static bool ValidRequest(string[] args)
        {
            int parent;
            return args!=null && args.Length==3 && args[0]=="--route-lease" &&
                Regex.IsMatch(args[1]??"",@"\A[1-9][0-9]{0,9}\z") && Int32.TryParse(args[1],out parent) &&
                Regex.IsMatch(args[2]??"",@"\A[0-9a-f]{32}\z");
        }

        internal static RouteBridge Start(CancellationToken token)
        {
            return Open(token,Process.Start);
        }

        internal static RouteBridge Open(CancellationToken token,Func<ProcessStartInfo,Process> launch)
        {
            token.ThrowIfCancellationRequested();
            string nonce=Guid.NewGuid().ToString("N");
            var acl=new PipeSecurity();
            acl.SetAccessRuleProtection(true,false);
            acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,PipeAccessRights.FullControl,
                AccessControlType.Allow));
            var link=new RouteBridge(new NamedPipeServerStream(Name+nonce,PipeDirection.InOut,1,
                PipeTransmissionMode.Byte,PipeOptions.Asynchronous,2048,2048,acl));
            try
            {
                string exe=Assembly.GetExecutingAssembly().Location;
                var args="--route-lease "+Process.GetCurrentProcess().Id+" "+nonce;
                var info=new ProcessStartInfo(exe,args){UseShellExecute=true,Verb="runas",
                    WorkingDirectory=Environment.SystemDirectory,WindowStyle=ProcessWindowStyle.Hidden};
                link.child=launch(info);
                token.ThrowIfCancellationRequested();
                RemoteFault.Require(link.child!=null && link.pipe.WaitForConnectionAsync().Wait(10000,token),Lost);
                uint pid;
                RemoteFault.Require(GetNamedPipeClientProcessId(link.pipe.SafePipeHandle,out pid) &&
                    pid==link.child.Id && !link.child.HasExited && Read(link.pipe,5000)=="READY",Lost);
                return link;
            }
            catch(System.ComponentModel.Win32Exception e)
            {
                link.Dispose();
                if(e.NativeErrorCode==1223)throw new RemoteFault("已取消 Windows 授权，未开启增强。");
                throw new RemoteFault(Lost);
            }
            catch { link.Dispose(); throw; }
        }

        internal static void Write(Stream wire,string message)
        {
            RemoteFault.Require(message.Length<=768 && message.All(c=>c>=32 && c<127),Lost);
            byte[] data=Encoding.ASCII.GetBytes(message+"\n");
            RemoteFault.Require(wire.WriteAsync(data,0,data.Length).Wait(2500),Lost);
        }

        internal static string Read(Stream wire,int timeout)
        {
            var work=Task.Run(()=>{
                var text=new StringBuilder();
                for(int i=0;i<=768;i++)
                {
                    int c=wire.ReadByte();
                    if(c=='\n')return text.ToString();
                    RemoteFault.Require(c>=32 && c<127,Lost);
                    text.Append((char)c);
                }
                throw new RemoteFault(Lost);
            });
            RemoteFault.Require(work.Wait(timeout),Lost);
            return work.Result;
        }

        static string Key(string device,NetworkView view,string identity,Map tun)
        {
            return JsonData.Fingerprint(new[]{device,identity,view.Key,view.DeviceIndex.ToString(),JsonData.Signature(tun)});
        }

        public void Bind(RemotePlan plan,NetworkView network,string identity,Map tun)
        {
            RemoteFault.Require(!closed && !bound && plan.Persistent && plan.Matches(tun,true),Lost);
            Write(pipe,"BIND "+plan.Device+" "+Key(plan.Device,network,identity,tun));
            RemoteFault.Require(Read(pipe,8500)=="BOUND",Lost);
            bound=true;
        }
        public string[] Sync(string[] approved)
        {
            RemoteFault.Require(bound && !closed && approved.Length<=6,Lost);
            Write(pipe,"SYNC "+String.Join(",",approved));
            string response=Read(pipe,10000);
            RemoteFault.Require(response.StartsWith("OK ",StringComparison.Ordinal),Lost);
            return RouteBinding.ParseTargets(response.Substring(3),LeasedRoutes.Capacity);
        }

        public void Dispose()
        {
            if(closed)return;
            closed=true;
            try { if(pipe.IsConnected)Write(pipe,"END"); } catch { }
            if(child!=null)try { child.WaitForExit(3600);child.Dispose(); } catch { }
            pipe.Dispose();
        }

        static int Serve(NamedPipeClientStream wire,Process parent)
        {
            Write(wire,"READY");
            string header=Read(wire,105000);
            if(header=="END")return 0;
            var parts=header.Split(' ');
            RemoteFault.Require(parts.Length==3 && parts[0]=="BIND" &&
                Regex.IsMatch(parts[1],RemotePlan.DevicePattern) && !parent.HasExited,Lost);
            string device=parts[1];
            var service=VergeClient.Discover();
            var live=service.Read(true);
            var current=WindowsNetwork.Read(device,true);
            RemoteFault.Require(JsonData.Is(live,"device",device) && JsonData.Is(live,"enable",true) &&
                JsonData.Is(live,"dns-mode","disabled") && JsonData.Empty(JsonData.Get(live,"dns-hijack")) &&
                current.ClientRunning && parts[2]==Key(device,current,service.Identity,live),Lost);
            var roots=JsonData.Strings(live,"route-address");
            var binding=new RouteBinding(current,roots,device);
            var table=new LeasedRoutes(binding,new NativeLease());
            string signed=JsonData.Signature(live);
            var timer=Stopwatch.StartNew();
            try
            {
                Write(wire,"BOUND");
                for(;;)
                {
                    string request=Read(wire,37000);
                    if(request=="END")break;
                    RemoteFault.Require(request.StartsWith("SYNC ",StringComparison.Ordinal) && !parent.HasExited,Lost);
                    string[] approved=RouteBinding.ParseTargets(request.Substring(5));
                    string[] resolved=new string[0];
                    // 主进程已完成证书检查。这里再独立核对系统解析，不能凭管道传来的 IP 写入路由。
                    if(approved.Length!=0)
                    {
                        try { resolved=RemoteDns.Candidates(WindowsNetwork.Resolve()); }
                        catch(RemoteFault) { }
                    }
                    RemoteFault.Require(JsonData.Signature(service.Read(true))==signed && !parent.HasExited,Lost);
                    var net=WindowsNetwork.Read(device,true);
                    string[] result=table.Step(net,approved,resolved,timer.ElapsedMilliseconds);
                    Write(wire,"OK "+String.Join(",",result));
                }
            }
            finally
            {
                try { table.Release(WindowsNetwork.Read(device,false)); } catch { }
            }
            return 0;
        }

        internal static int Run(string[] args)
        {
            try
            {
                if(!ValidRequest(args) || !Environment.Is64BitProcess ||
                   !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))return 4;
                int pid=Int32.Parse(args[1]);
                using(var parent=Process.GetProcessById(pid))
                {
                    RemoteFault.Require(parent.SessionId==Process.GetCurrentProcess().SessionId &&
                        String.Equals(parent.MainModule.FileName,Assembly.GetExecutingAssembly().Location,
                            StringComparison.OrdinalIgnoreCase),Lost);
                    using(var wire=VergeClient.ConnectLocal(Name+args[2],pid))return Serve(wire,parent);
                }
            }
            catch { return 4; }
        }
    }
}

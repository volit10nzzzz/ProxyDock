using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace ProxyDock
{
    using Map = Dictionary<string,object>;

    // 本地管道使用 HTTP 帧。只有完整、大小可控、状态正确的响应可作为证据。
    internal static class VergeReply
    {
        const string Invalid="Clash Verge 返回了不完整或不支持的响应。";
        const int Limit=1048576;
        static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);

        internal static bool Decode(byte[] data,int expected,out string body)
        {
            body=null;
            RemoteFault.Require(data.Length<=Limit,Invalid);
            string wire=Encoding.ASCII.GetString(data);
            int split=wire.IndexOf("\r\n\r\n",StringComparison.Ordinal);
            if(split<0) { RemoteFault.Require(data.Length<16384,Invalid); return false; }
            RemoteFault.Require(split<16384,Invalid);
            string[] lines=wire.Substring(0,split).Split(new[]{"\r\n"},StringSplitOptions.None);
            RemoteFault.Require(lines[0].StartsWith("HTTP/1.1 "+expected+" ",StringComparison.Ordinal),
                "内核拒绝了请求，或返回了意外状态。请检查 Clash Verge。");
            int size=-1;
            bool chunked=false;
            foreach(string line in lines.Skip(1))
            {
                int colon=line.IndexOf(':');
                RemoteFault.Require(colon>0,Invalid);
                string field=line.Substring(0,colon).Trim().ToLowerInvariant();
                string v=line.Substring(colon+1).Trim();
                if(field=="content-length")
                    RemoteFault.Require(!chunked && size==-1 &&
                        Int32.TryParse(v,NumberStyles.None,CultureInfo.InvariantCulture,out size) && size>=0 && size<=Limit,Invalid);
                if(field=="transfer-encoding")
                {
                    RemoteFault.Require(!chunked && size==-1 && v.Equals("chunked",StringComparison.OrdinalIgnoreCase),Invalid);
                    chunked=true;
                }
                if(field=="content-encoding") RemoteFault.Require(v=="identity",Invalid);
            }
            int pos=split+4;
            if(expected==204)
            {
                RemoteFault.Require(!chunked && size<=0 && data.Length==pos,Invalid);
                body="";
                return true;
            }
            if(!chunked)
            {
                RemoteFault.Require(size>0 && data.Length<=pos+size,Invalid);
                if(data.Length<pos+size) return false;
                body=Utf8.GetString(data,pos,size);
                return true;
            }
            using(var output=new MemoryStream())
            {
                for(int count=0;count<4096;count++)
                {
                    int end=wire.IndexOf("\r\n",pos,StringComparison.Ordinal);
                    if(end<0) { RemoteFault.Require(data.Length-pos<10,Invalid); return false; }
                    RemoteFault.Require(end-pos<=8 &&
                        Int32.TryParse(wire.Substring(pos,end-pos),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out size)
                        && size>=0 && size<=Limit,Invalid);
                    pos=end+2;
                    if(data.Length<pos+size+2) return false;
                    RemoteFault.Require(data[pos+size]==13 && data[pos+size+1]==10,Invalid);
                    if(size==0)
                    {
                        RemoteFault.Require(pos+2==data.Length,Invalid);
                        body=Utf8.GetString(output.ToArray());
                        return true;
                    }
                    output.Write(data,pos,size);
                    pos+=size+2;
                }
            }
            throw new RemoteFault(Invalid);
        }
    }

    // 在父进程、恢复进程和同一会话内的其他实例之间串行化核对与写入。
    internal static class RemoteWrite
    {
        internal static void Exclusive(Action action)
        {
            using(var gate=new Mutex(false,@"Local\ProxyDock-Verge-Write-v1"))
            {
                bool acquired=false;
                try
                {
                    try { acquired=gate.WaitOne(4000); }
                    catch(AbandonedMutexException) { acquired=true; }
                    RemoteFault.Require(acquired,"增强模式有其他操作未完成，请稍后检查。");
                    action();
                }
                finally { if(acquired)gate.ReleaseMutex(); }
            }
        }
    }

    // 只接受本机 Clash Verge 的生产管道。端口、进程和管道标识不能从界面或命令行传入。
    internal sealed class VergeClient
    {
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint pid);

        readonly string name;
        readonly int pid,port;
        const string Changed="Clash Verge 实例或代理入口发生变化，请重新检查。";
        const string Timeout="Clash Verge 服务没有及时响应，请确认当前网卡状态。";
        internal readonly string Identity;

        VergeClient(string pipe,int process,int mixedPort)
        {
            name=pipe;
            pid=process;
            port=mixedPort;
            Identity=JsonData.Fingerprint(new[]{pipe,process.ToString(),mixedPort.ToString(),RemotePlan.CoreVersion});
        }

        internal static bool PipeAllowed(string name)
        {
            return Regex.IsMatch(name??"",@"\Averge-mihomo-production-[0-9a-fA-F]{64}\z");
        }

        internal static string[] FindPipeNames(string pattern)
        {
            const string prefix=@"\\.\pipe\";
            return Directory.GetFiles(prefix,pattern).Where(n=>n.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                .Select(n=>n.Substring(prefix.Length)).ToArray();
        }

        internal static VergeClient Discover()
        {
            using(var service=new ServiceController("clash_verge_service"))
                RemoteFault.Require(service.Status==ServiceControllerStatus.Running,"请先在 Clash Verge 中确认服务模式已运行。");
            var names=FindPipeNames("verge-mihomo-production-*").Where(PipeAllowed).ToArray();
            var snap=Discovery.Find(new Settings());
            var current=snap.Recommended;
            var processes=Process.GetProcessesByName("verge-mihomo");
            try
            {
                RemoteFault.Require(names.Length==1 && processes.Length==1 && current!=null &&
                    current.Pid==processes[0].Id && current.Endpoint.Host=="127.0.0.1" &&
                    snap.Rows.Any(r=>r.Pid==current.Pid && r.Listen && r.LocalPort==current.Endpoint.Port &&
                    r.Local.Equals(System.Net.IPAddress.Loopback)),
                    "需要唯一且可识别的本地 Clash Verge 服务和回环代理入口。");
                var result=new VergeClient(names[0],current.Pid,current.Endpoint.Port);
                var meta=JsonData.Read(result.Exchange(true,null,null));
                RemoteFault.Require(JsonData.Is(meta,"version",RemotePlan.CoreVersion),
                    "当前增强仅适配 mihomo "+RemotePlan.CoreVersion+"。普通分配仍可使用。");
                return result;
            }
            finally { foreach(var p in processes) p.Dispose(); }
        }

        internal int VerifiedPort()
        {
            RemoteFault.Require(Ports.Owner(pid).Equals("verge-mihomo",StringComparison.OrdinalIgnoreCase) &&
                Ports.Read().Any(row=>row.Pid==pid && row.Listen && row.LocalPort==port &&
                    row.Local.Equals(System.Net.IPAddress.Loopback)),Changed);
            return port;
        }

        internal static Map Tun(Map config,int port,bool preflight)
        {
            if(preflight) RemoteFault.Require(
                String.Equals(JsonData.Get(config,"mode") as string,"rule",StringComparison.OrdinalIgnoreCase) &&
                JsonData.Is(config,"mixed-port",port) && JsonData.Is(config,"allow-lan",false) &&
                (!config.ContainsKey("sniffing") || JsonData.Is(config,"sniffing",false)),
                "请先检查规则模式、本地混合端口、局域网共享和流量嗅探设置。");
            var tun=JsonData.Get(config,"tun") as Map;
            RemoteFault.Require(tun!=null,"内核没有返回虚拟网卡配置。");
            return tun;
        }

        internal static string Body(RemotePlan plan,bool enable)
        {
            return JsonData.Write(new Map{{"tun",plan.Patch(enable)}});
        }

        internal Map Read(bool preflight)
        {
            return Tun(JsonData.Read(Exchange(false,null,null)),port,preflight);
        }

        internal void Apply(RemotePlan plan,bool enable,Action beforeSend)
        {
            // 内核不支持事务式条件更新。尽量靠近写入时重新核对本次标记，拒绝覆盖外部变化。
            RemoteFault.Require(!enable || beforeSend!=null,"开启前需要确认恢复进程。");
            RemoteWrite.Exclusive(delegate {
                var live=Read(enable);
                if(!enable && plan.Matches(live,false))return;
                RemoteFault.Require(enable ? plan.Matches(live,false) : plan.Owns(live),
                    "网卡设置已变化。为保留其他调整，未覆盖当前配置。");
                Exchange(false,Body(plan,enable),beforeSend);
            });
        }

        static int Remaining(Stopwatch clock)
        {
            long ms=3500-clock.ElapsedMilliseconds;
            RemoteFault.Require(ms>0,Timeout);
            return (int)ms;
        }

        internal static NamedPipeClientStream ConnectLocal(string pipeName,int serverPid)
        {
            var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification);
            try
            {
                pipe.Connect(1200);
                uint server;
                RemoteFault.Require(GetNamedPipeServerProcessId(pipe.SafePipeHandle,out server) &&
                    serverPid>0 && server==serverPid,Changed);
                return pipe;
            }
            catch { pipe.Dispose(); throw; }
        }

        string Exchange(bool version,string payload,Action beforeSend)
        {
            var clock=Stopwatch.StartNew();
            using(var pipe=ConnectLocal(name,pid))
            {
                RemoteFault.Require(Ports.Owner(pid).Equals("verge-mihomo",StringComparison.OrdinalIgnoreCase),Changed);
                return Transfer(pipe,version,payload,beforeSend,clock);
            }
        }

        internal static string Transfer(NamedPipeClientStream pipe,bool version,string payload,Action beforeSend,Stopwatch clock)
        {
            byte[] body=Encoding.UTF8.GetBytes(payload??"");
            string action=payload!=null?"PATCH /configs":(version?"GET /version":"GET /configs");
            byte[] header=Encoding.ASCII.GetBytes(action+" HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n"+
                "Accept: application/json\r\nContent-Type: application/json\r\nContent-Length: "+body.Length+"\r\n\r\n");
            var data=header.Concat(body).ToArray();
            using(var stream=new MemoryStream())
            {
                int writeTimeout=Remaining(clock);
                if(beforeSend!=null) beforeSend();
                RemoteFault.Require(pipe.WriteAsync(data,0,data.Length).Wait(writeTimeout),Timeout);
                var block=new byte[16384];
                while(true)
                {
                    var task=pipe.ReadAsync(block,0,block.Length);
                    RemoteFault.Require(task.Wait(Remaining(clock)) && task.Result>0,Timeout);
                    stream.Write(block,0,task.Result);
                    string answer;
                    if(VergeReply.Decode(stream.ToArray(),payload==null?200:204,out answer)) return answer;
                }
            }
        }
    }
}

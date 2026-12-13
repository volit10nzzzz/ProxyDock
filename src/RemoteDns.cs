using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace ProxyDock
{
    // 系统解析决定客户端实际拨号的地址。只借现有代理做一次独立的 TLS 握手。
    // 不请求用户页面、不接收重定向、不修改解析器，也不替客户端保存证书。
    internal static class RemoteDns
    {
        // Windows 自带编译器生成的独立进程可能继承旧框架默认值，和加载同一程序集的宿主不同。
        // 仅对本次探测设置协议，保留系统对证书链和域名的校验，不更改整机或其他请求。
        internal const System.Security.Authentication.SslProtocols Protocol=System.Security.Authentication.SslProtocols.Tls12;
        const string NoV4="没有可验证的公网 IPv4 地址。未改变系统 DNS，请稍后重新检查。";
        const string Unverified="经 Clash 校验 chatgpt.com 失败，未启用新地址。请检查节点后重试。";

        internal static string[] Candidates(IEnumerable<string> answers)
        {
            var set=new SortedSet<string>(StringComparer.Ordinal);
            foreach(string value in answers)
            {
                IPAddress ip;
                // 某些网络同时给出保留 IPv6 地址。只排除确实能解析的 IPv6，绝不探测它们。
                try { set.Add(RemotePlan.PublicAddress(value).ToString()); }
                catch(RemoteFault)
                {
                    if(String.IsNullOrEmpty(value) || value.Length>48 || value.Contains("%") ||
                        !IPAddress.TryParse(value,out ip) || ip.AddressFamily!=AddressFamily.InterNetworkV6 ||
                        ip.IsIPv4MappedToIPv6) throw;
                }
                RemoteFault.Require(set.Count<=12,"解析出的公网地址过多，不能安全启用。");
            }
            RemoteFault.Require(set.Any(x=>x.Contains(".")),NoV4);
            return set.ToArray();
        }

        internal static string[] Select(IEnumerable<string> answers,Func<string,bool> verify)
        {
            var candidates=Candidates(answers);
            RemoteFault.Require(candidates.Length<=6,"待验证地址过多，已取消本次检查。");
            var tasks=candidates.Select(ip=>Task.Run(()=>verify(ip))).ToArray();
            RemoteFault.Require(Task.WaitAll(tasks,13600),Unverified);
            bool both=true;
            for(int i=0;i<candidates.Length;i++)
                if(!tasks[i].Result)
                {
                    RemoteFault.Require(candidates[i].Contains(":"),Unverified);
                    both=false;
                }
            return candidates.Where(ip=>both || ip.Contains(".")).ToArray();
        }

        // 拨号和核验证书可能用掉数秒。网络切换时丢弃旧证明，至多重新只读验证一轮。
        internal static string[] Stable(string[] first,Func<string[],string[]> prove,Func<string[]> resolve)
        {
            var current=Candidates(first);
            for(int pass=0;pass<2;pass++)
            {
                var verified=prove(current);
                var latest=Candidates(resolve());
                if(current.SequenceEqual(latest))return verified;
                current=latest;
            }
            throw new RemoteFault("检查期间地址多次变化，未修改网络。请稍后重试。");
        }

        internal static string Request(string literal)
        {
            var ip=RemotePlan.PublicAddress(literal);
            string endpoint=ip.AddressFamily==AddressFamily.InterNetwork?ip.ToString():"["+ip+"]";
            return "CONNECT "+endpoint+":443 HTTP/1.1\r\nHost: "+endpoint+":443\r\n\r\n";
        }

        internal static bool AcceptProxy(Stream wire)
        {
            var buffer=new byte[8192];
            for(int i=0;i<buffer.Length;i++)
            {
                int c=wire.ReadByte();
                if(c<=0 || c>127)return false;
                buffer[i]=(byte)c;
                if(i>=3 && c==10 && buffer[i-1]==13 && buffer[i-2]==10 && buffer[i-3]==13)
                {
                    var line=Encoding.ASCII.GetString(buffer,0,i+1).Split('\r')[0];
                    return new[]{"HTTP/1.1 200","HTTP/1.0 200"}.Any(s=>line==s || line.StartsWith(s+" ",StringComparison.Ordinal));
                }
            }
            return false;
        }

        // 动态补充相互独立。已有 IPv4 不轮换时，新 IPv6 仍须单独校验，不强制重测旧地址。
        internal static string[] Additional(IEnumerable<string> targets,Func<string,bool> verify)
        {
            string[] verified=RouteBinding.ParseTargets(String.Join(",",targets));
            var tasks=verified.Select(ip=>Task.Run(()=>verify(ip))).ToArray();
            Task.WaitAll(tasks,9200);
            return verified.Where((ip,index)=>tasks[index].Status==TaskStatus.RanToCompletion && tasks[index].Result).ToArray();
        }

        internal static string[] VerifyAdditional(VergeClient service,string[] targets)
        {
            int port=service.VerifiedPort();
            return Additional(targets,ip=>Verify(port,ip));
        }

        static bool Verify(int port,string literal)
        {
            var request=Encoding.ASCII.GetBytes(Request(literal));
            try
            {
                using(var tcp=new TcpClient(AddressFamily.InterNetwork))
                {
                    // 整次握手共用硬超时，避免慢响应无限占用线程。
                    using(var stop=new System.Threading.Timer(s=>tcp.Close(),null,12000,System.Threading.Timeout.Infinite))
                    {
                        tcp.ReceiveTimeout=11000;
                        tcp.SendTimeout=1500;
                        tcp.Connect(IPAddress.Loopback,port);
                        using(var wire=tcp.GetStream())
                        {
                            wire.Write(request,0,request.Length);
                            if(!AcceptProxy(wire))return false;
                            using(var tls=new SslStream(wire,false))
                            {
                                tls.AuthenticateAsClient(RemotePlan.Domain,null,Protocol,false);
                                return tls.IsAuthenticated && tls.IsEncrypted && tls.RemoteCertificate!=null;
                            }
                        }
                    }
                }
            }
            catch(Exception) { return false; }
        }

        internal static string[] Verified(VergeClient service,string[] source)
        {
            int port=service.VerifiedPort();
            return Select(source,ip=>Verify(port,ip));
        }
    }
}

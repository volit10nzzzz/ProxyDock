using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ProxyDock
{
    // 只将官方桌面应用与同一安装目录下的后台计入。不能把某个同名进程、监听端口
    // 或另一台设备的初始化，当成本机 Codex 完成了一项工作。
    internal sealed class CodexLink
    {
        internal int App,Work;
        internal bool Running,HasWorker;
        internal static bool Quick(string[] args)
        {
            return args!=null && args.Length==1 && args[0]=="--codex";
        }
        internal static bool CanStart(bool busy,bool active,bool pending)
        {
            return !busy && !active && !pending;
        }
        internal static bool CanLaunch(int known,int desktop)
        {
            return known==0 && desktop==0;
        }
        const string Family="OpenAI.Codex_2p2nqsd0c76g0";
        static readonly string Local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        static readonly string Programs=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        internal static bool PackagePath(string path,string programs,string file)
        {
            if(String.IsNullOrEmpty(path) || String.IsNullOrEmpty(programs))return false;
            var root=Path.Combine(programs,"WindowsApps")+@"\";
            if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase))return false;
            var rest=path.Substring(root.Length);
            int split=rest.IndexOf('\\');
            return split>0 && Regex.IsMatch(rest.Substring(0,split),
                @"\AOpenAI\.Codex_[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+_(?:x64|arm64|x86)__2p2nqsd0c76g0\z",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) &&
                String.Equals(rest.Substring(split+1),@"app\"+file,StringComparison.OrdinalIgnoreCase);
        }

        internal static HashSet<int> Processes(bool worker,out int all)
        {
            var result=new HashSet<int>();
            all=0;
            string file=worker?@"resources\codex.exe":"ChatGPT.exe";
            string local=Path.Combine(Local,@"Programs\ChatGPT",file);
            var ps=Process.GetProcessesByName(worker?"codex":"ChatGPT");
            int session;
            using(var current=Process.GetCurrentProcess())session=current.SessionId;
            try
            {
                foreach(var p in ps)
                {
                    try { if(p.SessionId!=session)continue; }
                    catch(InvalidOperationException) { continue; }
                    catch(Win32Exception) { all++;continue; }
                    all++;
                    try
                    {
                        string path=p.MainModule.FileName;
                        if(path.Equals(local,StringComparison.OrdinalIgnoreCase) || PackagePath(path,Programs,file))
                            result.Add(p.Id);
                    }
                    catch(InvalidOperationException) { }
                    catch(Win32Exception) { }
                }
            }
            finally { foreach(var p in ps)p.Dispose(); }
            return result;
        }

        internal static CodexLink Measure(IEnumerable<PortRow> rows,IEnumerable<int> app,IEnumerable<int> worker,Endpoint ep)
        {
            var sample=new CodexLink { Running=app.Any(),HasWorker=worker.Any() };
            if(ep==null || !ep.Local)return sample;
            foreach(var row in rows)
            {
                if(row.Listen || row.Connecting || !row.Targets(ep))continue;
                if(app.Contains(row.Pid))sample.App++;
                if(worker.Contains(row.Pid))sample.Work++;
            }
            return sample;
        }

        internal static CodexLink Read(Snapshot s)
        {
            int ignored;
            return Measure(s.Rows,Processes(false,out ignored),Processes(true,out ignored),
                s.Recommended==null?null:s.Recommended.Endpoint);
        }

        // 只接受此用户注册的精确包名和安装路径。先查询指针数与字符数，
        // 版本更新期间如解析出多个包，宁可请用户从官方入口打开。
        [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
        static extern int GetPackagesByPackageFamily(string family,ref uint count,[Out] IntPtr[] names,
            ref uint length,IntPtr buffer);
        [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
        static extern int GetPackagePathByFullName(string name,ref uint size,StringBuilder path);

        internal static string Installed()
        {
            uint n=0,size=0;
            if(GetPackagesByPackageFamily(Family,ref n,null,ref size,IntPtr.Zero)!=122 || n==0 || n>16 ||
                size==0 || size>16384)return null;
            var names=new IntPtr[n];
            var found=new List<string>();
            var memory=Marshal.AllocHGlobal(checked((int)size*2));
            try
            {
                if(GetPackagesByPackageFamily(Family,ref n,names,ref size,memory)!=0)return null;
                for(int i=0;i<n;i++)
                {
                    string name=Marshal.PtrToStringUni(names[i]);
                    uint len=0;
                    if(GetPackagePathByFullName(name,ref len,null)!=122 || len==0 || len>1024)continue;
                    var path=new StringBuilder((int)len);
                    if(GetPackagePathByFullName(name,ref len,path)!=0)continue;
                    var app=Path.Combine(path.ToString(),@"app\ChatGPT.exe");
                    if(PackagePath(app,Programs,"ChatGPT.exe") && File.Exists(app) &&
                        File.Exists(Path.Combine(path.ToString(),@"app\resources\codex.exe")))found.Add(app);
                }
            }
            finally { Marshal.FreeHGlobal(memory); }
            return found.Count==1?found[0]:null;
        }

        // 包专用别名比一般 PATH 更可信。用重解析记录核对包族、应用标识与实际程序。
        [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path,uint access,uint share,
            IntPtr security,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
        static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle file,uint code,
            IntPtr input,int inputLength,[Out] byte[] output,int length,out int used,IntPtr overlapped);
        internal static bool MatchAlias(byte[] data,int read,string app)
        {
            if(data==null || read<16 || read>data.Length || read%2!=0 || BitConverter.ToUInt32(data,0)!=0x8000001b ||
                BitConverter.ToUInt16(data,4)+8!=read || String.IsNullOrEmpty(app))return false;
            var fields=Encoding.Unicode.GetString(data,12,read-12).Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries);
            return fields.Length==4 && fields[0]==Family && fields[1]==Family+"!App" &&
                String.Equals(fields[2],app,StringComparison.OrdinalIgnoreCase);
        }
        internal static string Alias(string app)
        {
            if(app==null)return null;
            var alias=Path.Combine(Local,@"Microsoft\WindowsApps",Family,"chatgpt-desktop.exe");
            using(var h=CreateFileW(alias,0,7,IntPtr.Zero,3,0x00200000,IntPtr.Zero))
            {
                int size;
                var data=new byte[4096];
                if(h.IsInvalid || !DeviceIoControl(h,0x900a8,IntPtr.Zero,0,data,data.Length,out size,IntPtr.Zero))return null;
                return MatchAlias(data,size,app)?alias:null;
            }
        }

        static bool IsActive()
        {
            int n;
            var ids=Processes(false,out n);
            if(ids.Count!=0)return true;
            RemoteFault.Require(CanLaunch(ids.Count,n),"同名应用正在运行，尚未确认来源。未启动第二个实例。");
            return false;
        }

        internal static void RequireIdle()
        {
            RemoteFault.Require(!WindowsNetwork.ProtectedActivity(),
                "检测到游戏、演示或受保护状态，已跳过此次启动和增强。请在对局外重试。");
            using(var identity=System.Security.Principal.WindowsIdentity.GetCurrent())
                RemoteFault.Require(!new System.Security.Principal.WindowsPrincipal(identity).IsInRole(
                    System.Security.Principal.WindowsBuiltInRole.Administrator),
                    "请以普通用户打开 ProxyDock，仅在换址时确认单独的 Windows 提示。");
        }

        static void Start(string file,Endpoint endpoint)
        {
            var request=Launcher.Prepare(AppItem.Create("ChatGPT",file,true),endpoint);
            using(var process=Process.Start(request))
                RemoteFault.Require(process!=null,"没有收到桌面应用的启动回执。");
        }

        internal static bool Ensure(CancellationToken token)
        {
            RequireIdle();
            token.ThrowIfCancellationRequested();
            if(IsActive())return false;
            var app=Installed();
            RemoteFault.Require(app!=null,"未找到唯一的商店版 ChatGPT，请先手动打开应用。");
            var first=Discovery.Find(new Settings()).Recommended;
            RemoteFault.Require(first!=null && first.Endpoint.Host=="127.0.0.1" && first.Owner=="verge-mihomo" &&
                first.Listening && first.Pid>0,"请先打开 Clash Verge 并核对本机代理。");
            var alias=Alias(app);
            var now=Discovery.Find(new Settings());
            var ep=now.Recommended;
            RemoteFault.Require(ep!=null && ep.Pid==first.Pid && ep.Owner==first.Owner &&
                ep.Endpoint.Url==first.Endpoint.Url && now.Rows.Any(r=>r.Pid==ep.Pid && r.Listen &&
                    r.LocalPort==ep.Endpoint.Port && r.Local.Equals(IPAddress.Loopback)),
                "Clash 入口在检查期间变动，已暂停启动。");
            RequireIdle();
            token.ThrowIfCancellationRequested();
            if(IsActive())return false;
            try { Start(alias??app,ep.Endpoint); }
            catch(Win32Exception ex)
            {
                // 只有明确未创建进程时才允许尝试已核对过的商店路径一次。
                if(alias==null || (ex.NativeErrorCode!=2 && ex.NativeErrorCode!=5))throw;
                token.ThrowIfCancellationRequested();
                RequireIdle();
                if(IsActive())return false;
                Start(app,ep.Endpoint);
            }
            var watch=Stopwatch.StartNew();
            while(watch.ElapsedMilliseconds<25000)
            {
                if(token.WaitHandle.WaitOne(450))token.ThrowIfCancellationRequested();
                int all;
                if(Processes(false,out all).Count>0)return true;
            }
            throw new RemoteFault("仍在等待 ChatGPT 启动，已跳过远程增强。不会再次启动应用。");
        }
    }
}

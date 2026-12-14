using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ProxyDock
{
    // 可选的本地状态显示。仅识别本次启动后的固定状态字段，不参与授权或路由决策。
    internal sealed class RemoteHealth
    {
        const string Unknown="等待本次远程握手记录，请在 ChatGPT 选择 Mac。";
        const string Failed="最近一次连接失败";
        readonly DateTime since;
        readonly Dictionary<string,long> offsets=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> seen=new HashSet<string>();
        static readonly Regex Id=new Regex(@"\bhostId=remote-control:([A-Za-z0-9_-]{5,120})(?:\s|$)");
        DateTime latest,listed,lastTransition,timeoutAt;
        string phase,timeout;
        bool refreshed;

        internal RemoteHealth(DateTime start) { since=start; }

        internal void Accept(string line,DateTime now)
        {
            if(line.Length<42 || line.Length>4096 || line.IndexOf("hostId=remote-control:",StringComparison.Ordinal)<0)return;
            int split=line.IndexOf(' ');
            DateTime at;
            if(split<20 || split>32 || !DateTime.TryParseExact(line.Substring(0,split),
                new[]{"yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'","yyyy-MM-dd'T'HH:mm:ss'Z'"},
                CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out at) ||
                at<since || at>now)return;
            var match=Id.Match(line);
            if(!match.Success)return;
            var words=new HashSet<string>(line.Split(' ','\t','\r','\n'));
            string status=null;
            bool transport=words.Contains("app_server_connection.transport_connect_failed") && words.Contains("transport=websocket");
            bool failure=words.Contains("next=error") || words.Contains("nextState=error");
            bool cleanup=(words.Contains("next=disconnected") && words.Contains("previous=error")) ||
                (words.Contains("nextState=disconnected") && words.Contains("previousState=error"));
            if(words.Contains("hasConnection=true") && words.Contains("initialized=true") && words.Contains("next=connected"))
                status="远端初始化成功";
            else if(failure || transport || cleanup)status=Failed;
            else if(words.Contains("next=disconnected") || words.Contains("nextState=disconnected"))status="远端连接已断开";
            else if(words.Contains("next=connecting") || words.Contains("nextState=connecting") ||
                words.Contains("nextState=reconnecting"))status="远端正在连接";
            bool list=words.Contains("refreshRecentConversationsFailed=false") || words.Contains("refreshRecentConversationsFailed=true");
            if(!list && status==null)return;
            if(seen.Count<2)seen.Add(JsonData.Fingerprint(new[]{match.Groups[1].Value}));
            // 同一失败可从两个文件乱序到达。只认当前错误的固定标记，忽略 previousError 和日志正文。
            if(status!=null && status!=Failed && at>lastTransition)lastTransition=at;
            if(at>=timeoutAt && (transport || failure))
            {
                string reason=null;
                if((transport && line.Contains(" errorMessage=\"Opening handshake has timed out\"")) ||
                    (failure && line.Contains(" nextError={\"code\":\"connection-failed\",\"message\":\"Opening handshake has timed out\"}")))
                    reason="远端握手超时";
                else if(transport && words.Contains("errorCode=ETIMEDOUT"))reason="远端连接超时";
                if(reason!=null){ timeout=reason;timeoutAt=at; }
            }
            if(list && at>=listed)
            {
                listed=at;
                refreshed=words.Contains("refreshRecentConversationsFailed=false");
            }
            if(status==null || at<latest)return;
            if(at==latest && status=="远端初始化成功" && phase!="远端初始化成功")return;
            phase=status;
            latest=at;
        }

        internal string Result
        {
            get
            {
                if(seen.Count>1)return "检测到多个远端，请在 ChatGPT 核对当前设备。";
                if(phase==null)return Unknown;
                string extra="";
                if(phase=="远端初始化成功" && listed>=latest)
                    extra=refreshed?"，会话列表已刷新":"，会话刷新失败";
                // 错误后紧跟的 stop_process 不代表一次新的正常断开。新尝试开始后不沿用旧原因。
                bool sameFailure=phase==Failed && timeout!=null && timeoutAt>=lastTransition &&
                    timeoutAt<=latest && latest-timeoutAt<=TimeSpan.FromSeconds(1);
                return latest.ToLocalTime().ToString("HH:mm:ss")+"  "+(sameFailure?timeout:phase)+extra+"。";
            }
        }

        void Inspect(FileInfo file,DateTime now)
        {
            if((file.Attributes & FileAttributes.ReparsePoint)!=0)return;
            long offset;
            offsets.TryGetValue(file.FullName,out offset);
            using(var input=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            {
                long end=input.Length;
                if(offset==end)return;
                if(offset>end)offset=0;
                long start=Math.Max(offset,end-131072);
                if(end<=start)return;
                input.Position=start;
                byte[] data=new byte[(int)(end-start)];
                int count=input.Read(data,0,data.Length);
                int first=start==offset?0:Array.IndexOf(data,(byte)10,0,count)+1;
                for(int i=first;i<count;i++)
                {
                    if(data[i]!=10)continue;
                    if(i-first<=4096)Accept(Encoding.UTF8.GetString(data,first,i-first),now);
                    first=i+1;
                }
                if(offsets.Count<64 || offsets.ContainsKey(file.FullName))offsets[file.FullName]=start+first;
            }
        }

        internal void PollFolder(DirectoryInfo folder,DateTime now)
        {
            if(!folder.Exists || (folder.Attributes & FileAttributes.ReparsePoint)!=0)return;
            // 目录枚举值可能落后于仍在写入的文件。只用文件时间排序，按每行的时间判定观测窗口。
            foreach(var file in folder.EnumerateFiles("*.log").OrderByDescending(f=>f.LastWriteTimeUtc).Take(6))
                try { Inspect(file,now); } catch(IOException) { }
        }

        internal string Poll()
        {
            try
            {
                var now=DateTime.UtcNow;
                string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"Packages\OpenAI.Codex_2p2nqsd0c76g0\LocalCache\Local\Codex\Logs");
                foreach(string day in new[]{now,now.ToLocalTime(),now.AddMinutes(-15),now.AddMinutes(-15).ToLocalTime()}
                    .Select(d=>d.ToString(@"yyyy\\MM\\dd",CultureInfo.InvariantCulture)).Distinct())
                {
                    var folder=new DirectoryInfo(Path.Combine(root,day));
                    PollFolder(folder,now);
                }
                return Result;
            }
            catch { return "未读到远程状态，请直接在 ChatGPT 核对。"; }
        }
    }
}

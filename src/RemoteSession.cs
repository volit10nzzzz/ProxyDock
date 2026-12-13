using System;
using System.Linq;
using System.Threading;

namespace ProxyDock
{
    // 生命周期由用户确认开启，一条连接可以跨越很多次 DNS 轮换。
    // 动态模式只给已验证的新目标临时补路由。兼容模式没有写路由的权限，沿用保守的断线重建。
    internal sealed class RemoteSession
    {
        const int SettleMs=7000;
        const int ReadDnsMs=12000;
        const int MinSwitchMs=90000;
        const int AttemptWindowMs=18000;

        readonly IRemoteIO io;
        readonly Action<int> tick;
        readonly Action<string> detail;
        readonly RemotePlan plan;
        readonly long earliest;
        readonly Func<bool> responsive;
        long pulse, until, nextCheck, nextDns, noClient=-1;
        long stableAt,attemptAt=-1,quietAt=-1,retryAt;
        string[] current;
        string[] attempted=new string[0];
        string last="";
        IRouteWriter writer;
        RouteBinding binding;
        string[] extras=new string[0];
        long nextSync,proveAfter;
        readonly System.Collections.Generic.Dictionary<string,long> proved=
            new System.Collections.Generic.Dictionary<string,long>();
        internal void UseLeases(IRouteWriter lease,NetworkView installed)
        {
            writer=lease;
            binding=new RouteBinding(installed,plan.Targets,plan.Device);
            plan.BindDynamic(binding);
        }
        bool Allowed(NetworkPath row)
        {
            return binding!=null && binding.Allowed(row,extras);
        }

        internal string[] Replacement { get; private set; }

        internal RemoteSession(IRemoteIO source,RemotePlan selected,long started,long nextSwap,
            Action<int> onTick,Action<string> onStatus,Func<bool> available)
        {
            io=source;
            responsive=available;
            plan=selected;
            tick=onTick;
            detail=onStatus;
            until=started+RemoteGuard.LeaseMs;
            pulse=started+RemoteGuard.RenewalMs;
            earliest=nextSwap;
        }

        void Display(string message)
        {
            if(last==message)return;
            last=message;
            if(detail!=null)detail(message);
        }

        void InspectDns(long now)
        {
            if(now<nextDns)return;
            nextDns=now+(writer==null?ReadDnsMs:4000);
            string[] answers=null;
            try { answers=RemoteDns.Candidates(io.Resolve()); }
            catch(RemoteFault) { }
            if(answers==null || current==null || !answers.SequenceEqual(current))
            {
                stableAt=io.Milliseconds;
                attemptAt=-1;
                current=answers;
                proveAfter=0;
                if(writer!=null)nextSync=0;
            }
        }

        static bool MayChange(NetworkView view,RemotePlan selected,string[] candidates)
        {
            return view.ClientRunning && !view.Busy && !view.Hold && !view.Accelerator && !selected.HasConnection(view) &&
                !view.Connected.Any(ip=>candidates.Contains(ip.ToString()) ||
                    selected.Targets.Contains(ip+(ip.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork?"/32":"/128")));
        }

        void Extend(NetworkView view,CancellationToken token)
        {
            long now=io.Milliseconds;
            var supported=(current??new string[0]).Where(ip=>!plan.V4Only || ip.Contains(".")).ToArray();
            foreach(var key in proved.Keys.Where(k=>!supported.Contains(k) || proved[k]<=now).ToArray())proved.Remove(key);
            var missing=supported.Where(ip=>!plan.Targets.Contains(RouteBinding.Prefix(System.Net.IPAddress.Parse(ip))) &&
                !extras.Contains(ip)).ToArray();
            bool prove=missing.Length>0 && supported.Length<=6 && !view.Busy && now>=proveAfter &&
                missing.Any(ip=>!proved.ContainsKey(ip) && binding.Free(view,ip));
            if(prove)
            {
                proveAfter=now+14000;
                Display("地址已轮换，正通过 Clash 核对新目标的证书。原连接保持不变。");
                try
                {
                    // 只核对新目标，不向其他程序已占用的地址发送探测。
                    var available=missing.Where(ip=>binding.Free(view,ip) && !proved.ContainsKey(ip)).ToArray();
                    var verified=io.ProveAdditional(available);
                    if(!verified.All(available.Contains))throw new RemoteFault(RouteBinding.Invalid);
                    foreach(var ip in verified)proved[ip]=io.Milliseconds+90000;
                }
                catch(RemoteFault) { }
                nextSync=0;
                now=io.Milliseconds;
            }
            if(now>=nextSync)
            {
                token.ThrowIfCancellationRequested();
                RemoteRun.CheckUi(responsive);
                RemoteFault.Require(now<until,"换址期间保护已到期。");
                var grant=supported.Where(ip=>extras.Contains(ip) || proved.ContainsKey(ip)).ToArray();
                if(grant.Length>6)grant=new string[0];
                var permitted=grant.Concat(extras).Distinct().ToArray();
                var confirmed=writer.Sync(grant);
                RemoteFault.Require(confirmed.Length<=LeasedRoutes.Capacity && confirmed.All(permitted.Contains),
                    "换址回执与本轮授权的目标不一致。");
                extras=confirmed;
                nextSync=io.Milliseconds+5100;
            }
            var ready=plan.Targets.Select(x=>x.Split('/')[0]).Concat(extras).ToArray();
            bool linked=view.ClientConnections.Any(a=>ready.Contains(a.ToString()));
            string state=current==null?"解析暂时不可用，保留活动连接。":
                supported.All(ready.Contains)?"当前地址已覆盖。":
                view.Busy?"游戏或演示中，暂停添加地址。":"部分新地址待证书或路由核对。";
            Display(state+" 动态地址 "+extras.Length+" 个。"+(linked?"桌面或后台已连目标。":"等待桌面或后台连接。")+
                (view.Accelerator?"检测到 UU 进程。":""));
        }

        void Decide(NetworkView view,CancellationToken token)
        {
            long now=io.Milliseconds;
            bool link=plan.HasConnection(view);
            bool avoid=view.Accelerator || view.Busy || view.Hold;
            if(!view.ClientRunning)
            {
                if(noClient<0)noClient=now;
                RemoteFault.Require(now-noClient<12000,"ChatGPT 已退出，正在停止增强。");
                Display("暂未发现 ChatGPT，等待应用恢复。");
                quietAt=attemptAt=-1;
                return;
            }
            noClient=-1;
            if(writer!=null) { Extend(view,token);return; }
            if(link || avoid)
            {
                quietAt=attemptAt=-1;
                string state=link?"ChatGPT 已建立目标连接。":"等待 ChatGPT 建立目标连接。";
                if(current==null)state+="解析暂时不可用。";
                else if(current!=null && !plan.CoversCurrent(current))state+=link?"DNS 已轮换，保留原连接。":"DNS 已轮换。";
                if(avoid)state+="检测到 UU 或全屏活动，暂不自动切换地址。";
                Display(state);
                return;
            }
            if(quietAt<0)quietAt=now;
            if(current==null)
            {
                Display("暂时无法确认解析结果，保持路由并稍后重查。");
                return;
            }
            if(plan.CoversCurrent(current))
            {
                Display("地址未变，正在等待 ChatGPT 连接目标。");
                return;
            }
            if(plan.ReconnectsTo(view,current))
            {
                attemptAt=now;
                attempted=view.ClientAttempts.Select(ip=>ip.ToString()).Intersect(current)
                    .Except(plan.Targets.Select(p=>p.Split('/')[0])).ToArray();
            }
            if(attemptAt<0 || now-attemptAt>AttemptWindowMs || now-quietAt<SettleMs ||
                now-stableAt<SettleMs || now<earliest || now<retryAt || !MayChange(view,plan,current))
            {
                Display("地址已轮换。等待 ChatGPT 重试和网络空闲，保留现有路由。");
                return;
            }
            // 验证新目标时仍保留旧网卡，验证失败不触发反复重建。
            retryAt=now+MinSwitchMs;
            Display("检测到重新连接，正在通过 Clash 校验新地址。");
            string[] proposed;
            try
            {
                var fresh=RemoteDns.Candidates(io.Resolve());
                if(!current.SequenceEqual(fresh))return;
                proposed=io.Prove(fresh);
                if(plan.CoversCurrent(proposed) || !attempted.Intersect(proposed).Any())return;
            }
            catch(RemoteFault)
            {
                Display("新地址尚未通过校验，保留原路由。");
                return;
            }
            token.ThrowIfCancellationRequested();
            var check=io.State(plan.Device,true);
            plan.CheckNetwork(check);
            if(!MayChange(check,plan,current) || !plan.Matches(io.Read(true),true))return;
            try { if(!RemoteDns.Candidates(io.Resolve()).SequenceEqual(current))return; }
            catch(RemoteFault) { return; }
            RemoteRun.CheckUi(responsive);
            Replacement=proposed;
            Display("旧连接已断，正在恢复后重新核对新地址。");
        }

        internal void Watch(IRemoteGuard guard,CancellationToken token)
        {
            tick(RemotePlan.Continuous);
            while(true)
            {
                token.ThrowIfCancellationRequested();
                RemoteFault.Require(guard.Alive,"独立恢复进程已退出。");
                long now=io.Milliseconds;
                RemoteFault.Require(now<until,"持续运行的保护期限已到，停止并检查恢复结果。");
                if(now>=nextCheck || now>=pulse)
                {
                    InspectDns(now);
                    var view=RemoteRun.Verify(io,plan,guard,token,false,Allowed);
                    if(binding!=null)
                    {
                        binding.Verify(view);
                        foreach(var row in view.Routes.Where(Allowed))binding.CheckOverlap(view,row);
                    }
                    if(io.Milliseconds>=pulse)
                    {
                        RemoteRun.CheckUi(responsive);
                        long sent=io.Milliseconds;
                        RemoteFault.Require(sent<until && guard.Renew(sent+RemoteGuard.LeaseMs) &&
                            io.Milliseconds<until,"恢复进程未及时确认续约，已请求停止。");
                        until=sent+RemoteGuard.LeaseMs;
                        pulse=sent+RemoteGuard.RenewalMs;
                    }
                    Decide(view,token);
                    if(Replacement!=null)
                    {
                        RemoteFault.Require(guard.Alive && io.Milliseconds<until,"保护期限已到，已中止切换。");
                        return;
                    }
                    nextCheck=io.Milliseconds+2000;
                }
                io.Pause(300,token);
            }
        }
    }
}

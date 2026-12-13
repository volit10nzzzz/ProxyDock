using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace ProxyDock
{
    using Map = Dictionary<string,object>;

    internal interface IRemoteGuard : IDisposable
    {
        bool Alive { get; }
        bool Renew(long until);
    }

    internal interface IRemoteIO
    {
        long Milliseconds { get; }
        bool ProtectedActivity();
        RemotePreview Check(int duration,string device);
        Map Read(bool strict);
        NetworkView State(string device,bool includeTcp);
        string[] Resolve();
        string[] Prove(string[] fresh);
        string[] ProveAdditional(string[] fresh);
        IRemoteGuard Arm(RemotePreview preview);
        void Apply(RemotePlan plan,bool on,Action send);
        void Pause(int ms,CancellationToken token);
    }

    internal sealed class RemotePreview
    {
        internal const int Lifetime=120000;
        internal readonly string Identity,Signature;
        internal readonly RemotePlan Plan;
        internal readonly long Time;
        internal RemotePreview(string identity,RemotePlan plan,long time)
        {
            Identity=identity;
            Plan=plan;
            Time=time;
            Signature=JsonData.Fingerprint(new[]{identity,plan.Device,plan.Duration.ToString(),
                plan.NetworkKey,plan.BaseKey,plan.Accelerator.ToString(),String.Join(",",plan.Targets)});
        }
        internal void RequireFresh(long now)
        {
            RemoteFault.Require(now>=Time && now-Time<Lifetime,"预览已过期。请再次只读检查。");
        }
    }

    internal sealed class RemoteResult
    {
        internal bool Attempted,Verified,Restored;
        internal string Reason;
        internal RemotePlan LastPlan;
    }

    internal static class RemoteRun
    {
        const string Changed="检查后网络或 Clash 设置发生变化，请重新检查。";
        const string NoGuard="独立恢复进程没有就绪或已退出。";
        const string Stop="已请求停止。";
        const string Limit="本次时长已到。";

        // 仅在能确认标记和配置都归本次会话时撤销。请求超时也要重读，不能推断执行结果。
        internal static bool Restore(IRemoteIO io,RemotePlan plan,bool uncertain)
        {
            long start=io.Milliseconds;
            int attempts=0;
            for(int i=0;i<28 && io.Milliseconds-start<9500;i++)
            {
                try
                {
                    var live=io.Read(false);
                    if(plan.Matches(live,false))
                    {
                        // 发起写入的进程可能在请求途中退出。给仍在处理的内核一段完成时间。
                        if((!uncertain || io.Milliseconds-start>=4200) && plan.Restored(io.State(plan.Device,false)))
                            return true;
                    }
                    else
                    {
                        if(!plan.Owns(live)) return false;
                        if(attempts++>=3) return false;
                        io.Apply(plan,false,null);
                    }
                }
                catch(Exception) { }
                io.Pause(i<5?180:400,CancellationToken.None);
            }
            return false;
        }

        static void Guarded(IRemoteGuard guard,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            RemoteFault.Require(guard!=null && guard.Alive,NoGuard);
        }

        internal static NetworkView Verify(IRemoteIO io,RemotePlan plan,IRemoteGuard guard,CancellationToken token,bool settling,
            Func<NetworkPath,bool> allowed=null)
        {
            Guarded(guard,token);
            RemoteFault.Require(plan.Matches(io.Read(true),true),"未能证实内核只启用了本次临时配置。");
            for(int i=0;;i++)
            {
                Guarded(guard,token);
                var view=io.State(plan.Device,plan.Persistent);
                RemoteFault.Require(plan.Persistent || view.Accelerator==plan.Accelerator,"检测到 UU 运行状态变化。");
                // 空网卡或尚未添加的路由可短暂等待。默认路由或 DNS 变化则立即退出。
                if(settling && i<9 && view.Key==plan.NetworkKey && !view.OtherEnhancement && !view.UnexpectedDns &&
                    (view.DeviceIndex==0 || !plan.Targets.All(t=>view.Routes.Any(r=>r.Index==view.DeviceIndex && r.Prefix==t))))
                {
                    io.Pause(170,token);
                    continue;
                }
                plan.CheckNetwork(view,allowed);
                return view;
            }
        }

        internal static void CheckUi(Func<bool> responsive)
        {
            RemoteFault.Require(responsive==null || responsive(),"增强窗口长时间未响应，已停止本次操作。");
        }

        internal static RemoteResult Execute(IRemoteIO io,RemotePreview preview,bool confirmed,CancellationToken token,
            Action<int> tick,Action<string> detail=null,Func<bool> responsive=null,IRouteWriter leases=null)
        {
            var report=new RemoteResult { Reason=Stop };
            try
            {
                RemoteFault.Require(confirmed && preview!=null,"请检查后确认游戏已结束，并确认网络影响。");
                RemoteFault.Require(leases==null || preview.Plan.Persistent,"只有持续模式支持同网卡自动换址。");
                var first=preview;
                long nextSwap=0;
                bool replacing=false;
                while(true)
                {
                    var plan=preview.Plan;
                    token.ThrowIfCancellationRequested();
                    CheckUi(responsive);
                    preview.RequireFresh(io.Milliseconds);
                    var next=io.Check(plan.Duration,plan.Device);
                    if(leases!=null && next.Signature!=preview.Signature)
                    {
                        // 授权窗口出现期间记录常常已更新。仅允许同一内核、原出口和协议族内重新验过证书的地址。
                        RemoteFault.Require(next.Identity==preview.Identity && plan.BaseKey==next.Plan.BaseKey &&
                            plan.Device==next.Plan.Device && plan.Duration==next.Plan.Duration &&
                            plan.NetworkKey==next.Plan.NetworkKey && plan.Accelerator==next.Plan.Accelerator &&
                            plan.V4Only==next.Plan.V4Only,Changed);
                        plan=next.Plan;
                    }
                    else RemoteFault.Require(next.Signature==preview.Signature,Changed);
                    token.ThrowIfCancellationRequested();
                    string[] replacement=null;
                    long armedAt=io.Milliseconds;
                    bool sent=false,acknowledged=false;
                    using(var guard=io.Arm(next))
                    {
                        try
                        {
                            Guarded(guard,token);
                            long readyAt=io.Milliseconds;
                            long end=armedAt+RemoteGuard.Span(plan.Duration);
                            RemoteFault.Require(readyAt-armedAt<15000,"独立恢复进程准备时间过长，请重试。");
                            var selected=plan.Selection(io.Resolve());
                            var finalView=io.State(plan.Device,true);
                            RemoteFault.Require(!plan.Persistent || finalView.ClientRunning,"ChatGPT 已退出。");
                            RemoteFault.Require(!replacing || (!finalView.Accelerator && !finalView.Hold),"检测到 UU 或全屏活动，已取消自动切换。");
                            var fresh=RemotePlan.Create(io.Read(true),selected,finalView,plan.Duration,plan.Device);
                            RemoteFault.Require(plan.SameProposal(fresh),Changed);
                            io.Apply(plan,true,delegate {
                                // 等待本机管道期间也可能进入对局。在发出启用请求前做最后一次只读判断。
                                RemoteFault.Require(!io.ProtectedActivity(),
                                    "检测到游戏、演示或全屏活动，本次未开启。请在对局外重试。");
                                Guarded(guard,token);
                                CheckUi(responsive);
                                preview.RequireFresh(io.Milliseconds);
                                RemoteFault.Require(io.Milliseconds-readyAt<=4000 && io.Milliseconds<end,
                                    "确认耗时过长，未发送开启请求。");
                                report.LastPlan=plan;
                                report.Attempted=sent=true;
                                report.Verified=report.Restored=false;
                            });
                            acknowledged=true;
                            var installed=Verify(io,plan,guard,token,true);
                            if(leases!=null)leases.Bind(plan,installed,next.Identity,io.Read(true));
                            report.Verified=true;
                            if(plan.Persistent)
                            {
                                var watch=new RemoteSession(io,plan,armedAt,nextSwap,tick,detail,responsive);
                                if(leases!=null)watch.UseLeases(leases,installed);
                                watch.Watch(guard,token);
                                replacement=watch.Replacement;
                            }
                            else
                            {
                                Timed(io,plan,guard,token,end,tick);
                                report.Reason=Limit;
                            }
                        }
                        finally
                        {
                            try { if(leases!=null)leases.Dispose(); }
                            finally { if(sent)report.Restored=Restore(io,plan,!acknowledged); }
                        }
                    }
                    if(replacement==null || !report.Restored)break;
                    // 已核对撤销并结束旧守护之后才允许重建。恢复失败、用户停止、切换了内核
                    // 或默认网络、开启 UU 都不能沿用之前的自动切换授权。
                    token.ThrowIfCancellationRequested();
                    replacing=true;
                    nextSwap=io.Milliseconds+90000;
                    string device="PD-"+Guid.NewGuid().ToString("N").Substring(0,12);
                    preview=io.Check(RemotePlan.Continuous,device);
                    RemoteFault.Require(preview.Identity==first.Identity && preview.Plan.NetworkKey==first.Plan.NetworkKey &&
                        preview.Plan.BaseKey==first.Plan.BaseKey && !preview.Plan.Accelerator &&
                        replacement.SequenceEqual(preview.Plan.Targets.Select(t=>t.Split('/')[0])),
                        "切换期间网络环境或地址又有变化，已停止，请重新检查。");
                }
            }
            catch(OperationCanceledException) { report.Reason=Stop; }
            catch(Exception ex) { report.Reason=RemoteFault.Safe(ex); }
            return report;
        }

        static void Timed(IRemoteIO io,RemotePlan plan,IRemoteGuard guard,CancellationToken token,long end,Action<int> tick)
        {
            long checkAt=io.Milliseconds+2000,resolveAt=io.Milliseconds+15000;
            int displayed=-1;
            while(true)
            {
                Guarded(guard,token);
                long now=io.Milliseconds;
                if(now>=end)return;
                if(now>=checkAt)
                {
                    Verify(io,plan,guard,token,false);
                    checkAt=io.Milliseconds+2000;
                }
                if(now>=resolveAt)
                {
                    RemoteFault.Require(plan.CoversCurrent(io.Resolve()),"目标地址已变化。已停止本次增强，未扩展范围。");
                    resolveAt=io.Milliseconds+15000;
                }
                int seconds=(int)((end-io.Milliseconds+999)/1000);
                if(seconds<=0)return;
                if(seconds!=displayed) { tick(seconds);displayed=seconds; }
                io.Pause(200,token);
            }
        }
    }
}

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
    }

    internal interface IRemoteIO
    {
        long Milliseconds { get; }
        RemotePreview Check(int duration,string device);
        Map Read(bool strict);
        NetworkView State(string device,bool includeTcp);
        string[] Resolve();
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

        static void Verify(IRemoteIO io,RemotePlan plan,IRemoteGuard guard,CancellationToken token,bool settling)
        {
            Guarded(guard,token);
            RemoteFault.Require(plan.Matches(io.Read(true),true),"未能证实内核只启用了本次临时配置。");
            for(int i=0;;i++)
            {
                Guarded(guard,token);
                var view=io.State(plan.Device,false);
                RemoteFault.Require(view.Accelerator==plan.Accelerator,"检测到 UU 运行状态变化。");
                // 空网卡或尚未添加的路由可短暂等待。默认路由或 DNS 变化则立即退出。
                if(settling && i<9 && view.Key==plan.NetworkKey && !view.OtherEnhancement && !view.UnexpectedDns &&
                    (view.DeviceIndex==0 || !plan.Targets.All(t=>view.Routes.Any(r=>r.Index==view.DeviceIndex && r.Prefix==t))))
                {
                    io.Pause(170,token);
                    continue;
                }
                plan.CheckNetwork(view);
                return;
            }
        }

        internal static RemoteResult Execute(IRemoteIO io,RemotePreview preview,bool confirmed,CancellationToken token,Action<int> tick)
        {
            var report=new RemoteResult { Reason=Stop };
            IRemoteGuard guard=null;
            bool acknowledged=false;
            try
            {
                RemoteFault.Require(confirmed && preview!=null,"请检查后确认游戏已结束，并确认网络影响。");
                var plan=preview.Plan;
                token.ThrowIfCancellationRequested();
                preview.RequireFresh(io.Milliseconds);
                var next=io.Check(plan.Duration,plan.Device);
                RemoteFault.Require(next.Signature==preview.Signature,Changed);
                token.ThrowIfCancellationRequested();
                long armedAt=io.Milliseconds;
                guard=io.Arm(next);
                Guarded(guard,token);
                long readyAt=io.Milliseconds;
                long end=armedAt+plan.Duration*1000L;
                RemoteFault.Require(readyAt-armedAt<15000,"独立恢复进程准备时间过长，请重试。");
                var finalView=io.State(plan.Device,true);
                var fresh=RemotePlan.Create(io.Read(true),io.Resolve(),finalView,plan.Duration,plan.Device);
                RemoteFault.Require(plan.SameProposal(fresh),Changed);
                io.Apply(plan,true,delegate {
                    Guarded(guard,token);
                    preview.RequireFresh(io.Milliseconds);
                    RemoteFault.Require(io.Milliseconds-readyAt<=4000 && io.Milliseconds<end,
                        "确认耗时过长，未发送开启请求。");
                    report.Attempted=true;
                });
                acknowledged=true;
                Verify(io,plan,guard,token,true);
                report.Verified=true;
                long checkAt=io.Milliseconds+2000,resolveAt=io.Milliseconds+15000;
                int displayed=-1;
                while(true)
                {
                    Guarded(guard,token);
                    long now=io.Milliseconds;
                    if(now>=end) { report.Reason=Limit; break; }
                    if(now>=checkAt)
                    {
                        Verify(io,plan,guard,token,false);
                        checkAt=io.Milliseconds+2000;
                    }
                    if(now>=resolveAt)
                    {
                        string[] current=RemotePlan.Addresses(io.Resolve());
                        RemoteFault.Require(current.SequenceEqual(plan.Targets.Select(x=>x.Split('/')[0])),
                            "目标地址已变化。已停止本次增强，未扩展范围。");
                        resolveAt=io.Milliseconds+15000;
                    }
                    int seconds=(int)((end-io.Milliseconds+999)/1000);
                    if(seconds<=0) { report.Reason=Limit; break; }
                    if(seconds!=displayed) { tick(seconds); displayed=seconds; }
                    io.Pause(200,token);
                }
            }
            catch(OperationCanceledException) { report.Reason=Stop; }
            catch(Exception ex) { report.Reason=RemoteFault.Safe(ex); }
            finally
            {
                try
                {
                    if(report.Attempted)
                        report.Restored=Restore(io,preview.Plan,!acknowledged);
                }
                finally
                {
                    // 正常路径由主进程自行检查恢复。异常退出时，守护进程收到 EOF 后接管恢复。
                    if(guard!=null)guard.Dispose();
                }
            }
            return report;
        }
    }
}

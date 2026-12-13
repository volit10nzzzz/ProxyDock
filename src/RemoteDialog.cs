using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ProxyDock
{
    internal partial class Dashboard
    {
        // 恢复未核实时只保留本进程内的检查依据。再次打开面板只能核对或撤销原标记。
        IRemoteIO pendingIO;
        RemotePlan pendingPlan;

        internal Window RemotePanel() { return RemotePanel(sample ? null : new WindowsRemote()); }

        internal Window RemotePanel(IRemoteIO source)
        {
            var f=Dialog("ChatGPT 远程连接增强",
                "能正常聊天，却一直卡在远程连接初始化时，可以短时尝试。", "开启 90 秒");
            var panel=f.Window;
            panel.Width=522;
            NameScope.SetNameScope(panel,new NameScope());
            var content=(ScrollViewer)panel.Content;
            content.Background=Ink("FFFFFF");
            var close=(Button)f.Actions.Children[0];
            close.Content="关闭";
            close.IsCancel=false;
            close.Click+=delegate{ panel.Close(); };
            var start=f.Submit;
            start.IsDefault=false;
            start.IsEnabled=false;
            var check=ActionButton("只读检查","Button",null);
            check.Margin=Space(10,0,0,0);
            f.Actions.Children.Insert(1,check);
            panel.RegisterName("RemoteCheck",check);
            panel.RegisterName("RemoteStart",start);

            var box=new StackPanel();
            var row=Columns(-1,0);
            var title=Text("等待检查",15,"17534D",true);
            var badge=Text("尚未启用",12,"217066",true);
            Place(row,title,0);
            Place(row,badge,1);
            box.Children.Add(row);
            var detail=Paragraph("",13,"455F67");
            detail.Margin=Space(0,8,0,0);
            box.Children.Add(detail);
            var card=Tile(box,"EFF8F6",11);
            card.Padding=Space(15,13,15,14);
            card.Margin=Space(0,17,0,0);
            f.Fields.Children.Add(card);
            Action<string,string,string,bool> show=(heading,label,hint,warn)=>{
                title.Text=heading;
                title.Foreground=Ink(warn?"94431A":"17534D");
                badge.Text=label;
                badge.Foreground=Ink(warn?"9C501E":"217066");
                card.Background=Ink(warn?"FFF4E5":"EFF8F6");
                detail.Text=hint;
            };
            Action reset=()=>show("等待检查","默认关闭",
                "只读检查会查询本机 Clash Verge、网卡和 chatgpt.com 的当前地址。检查不会开启增强，也不会连接远程设备。",false);
            reset();

            f.Title("本次时长");
            var durations=Columns(-1,-1,-1);
            var choices=new RadioButton[3];
            string[] labels={"90 秒","10 分钟","30 分钟"};
            for(int i=0;i<choices.Length;i++)
            {
                var option=new RadioButton { Content=i==0?"90 秒 · 推荐":labels[i], IsChecked=i==0,
                    VerticalContentAlignment=VerticalAlignment.Center, FontSize=13, Foreground=Ink("304B62"),
                    Margin=Space(0,4,0,4), Padding=Space(5,0,0,0) };
                choices[i]=option;
                Place(durations,option,i);
            }
            f.Fields.Children.Add(durations);
            f.Title("开启后会影响什么");
            f.Fields.Children.Add(Paragraph("Clash 会临时创建虚拟网卡，只为 chatgpt.com 添加单地址路由。其他应用若共用这些地址，也可能短暂重连。请避开游戏、通话和下载。"));
            f.Note("可随时停止。到期或关闭窗口时会尝试恢复并核对结果。请保持 Clash 运行，不要中途切换配置。");
            var ack=new CheckBox { IsEnabled=false, IsChecked=false, Padding=Space(6,0,0,0), Margin=Space(0,18,0,0),
                VerticalContentAlignment=VerticalAlignment.Center, Foreground=Ink("273F53"),
                Content=Paragraph("我已结束游戏，允许本次临时调整网络路由。",13,"273F53") };
            f.Fields.Children.Add(ack);
            panel.RegisterName("RemoteConfirm",ack);
            panel.RegisterName("RemoteDefault",choices[0]);
            panel.RegisterName("RemoteLonger",choices[1]);
            panel.RegisterName("RemoteStatus",title);

            var expiry=new DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
            var io=pendingIO??source;
            RemotePreview preview=null;
            CancellationTokenSource active=null;
            bool working=false,closing=false;
            int index=0;
            Action invalidate=()=>{
                expiry.Stop();
                preview=null;
                ack.IsChecked=false;
                ack.IsEnabled=false;
                start.IsEnabled=false;
            };
            Action<bool> lockControls=locked=>{
                working=locked;
                bool blocked=pendingPlan!=null;
                close.IsEnabled=!locked;
                check.IsEnabled=!locked;
                check.Content=blocked ? "核对并尝试恢复" : "只读检查";
                durations.IsEnabled=!locked && !blocked;
                start.Visibility=blocked?Visibility.Collapsed:Visibility.Visible;
                start.IsEnabled=false;
                start.Content="开启 "+labels[index];
                start.Background=Ink("087B70");
                start.BorderBrush=Ink("087B70");
            };
            Action alarm=()=>{
                show("无法确认已恢复","需要核对",
                    "请保留 Clash 和本窗口，先点「核对并尝试恢复」。若其他人已修改设置，将保留修改。继续游戏前请检查 Clash 虚拟网卡及系统网络。",true);
                Status("远程增强恢复结果待核对，请重新打开「远程增强」。",true);
                Get<Button>("Enhance").Background=Ink("FFF0DF");
                Get<Button>("Enhance").ToolTip="上一次恢复结果待核对，点击查看";
            };
            lockControls(false);
            if(pendingPlan!=null) alarm();
            foreach(var choice in choices)
                choice.Checked+=delegate{
                    if(working)return;
                    index=Array.IndexOf(choices,choice);
                    invalidate();
                    start.Content="开启 "+labels[index];
                    reset();
                };
            ack.Checked+=delegate{ start.IsEnabled=!working && preview!=null && ack.IsEnabled && pendingPlan==null; };
            ack.Unchecked+=delegate{ if(active==null)start.IsEnabled=false; };
            expiry.Tick+=delegate{
                if(!working && preview!=null && io.Milliseconds-preview.Time>=RemotePreview.Lifetime)
                {
                    invalidate();
                    show("检查已过期","未开启","请重新检查当前网络，再确认本次影响。",true);
                }
            };
            check.Click+=async delegate{
                if(working || io==null)return;
                invalidate();
                lockControls(true);
                var prior=pendingPlan;
                try
                {
                    if(prior!=null)
                    {
                        show("正在核对恢复结果","请稍候","只会尝试撤销与上次标记完全相符的临时配置。",false);
                        if(await Task.Run(()=>RemoteRun.Restore(io,prior,false)))
                        {
                            pendingPlan=null;
                            pendingIO=null;
                            Get<Button>("Enhance").Background=Ink("EFFAF7");
                            Get<Button>("Enhance").ToolTip="ChatGPT 远程连接增强 · 先只读检查，默认不开启";
                            show("已恢复","已核对","原配置、默认路由和 DNS 已核对，临时网卡和目标路由已撤下。",false);
                            Status("远程增强已停止并核对恢复结果。",false);
                        }
                        else alarm();
                        return;
                    }
                    show("只读检查中","未开启","正在核对内核、Windows 路由、DNS 和目标地址。",false);
                    int seconds=RemotePlan.Durations[index];
                    preview=await Task.Run(()=>io.Check(seconds,"PD-"+Guid.NewGuid().ToString("N").Substring(0,12)));
                    int v4=preview.Plan.Targets.Count(a=>a.EndsWith("/32",StringComparison.Ordinal));
                    bool uu=preview.Plan.Accelerator;
                    show("检查通过","2 分钟内有效",
                        String.Format("chatgpt.com  ·  IPv4 共 {0} 个，IPv6 共 {1} 个。",v4,preview.Plan.Targets.Length-v4)+
                        (uu?"检测到 UU 进程，无法判断是否正在加速。请先结束游戏。":"开启前会再检查一次，地址变化时停止。"),uu);
                    ack.IsEnabled=true;
                    expiry.Start();
                }
                catch(Exception ex)
                {
                    invalidate();
                    if(prior!=null) alarm();
                    else show("未通过检查","未开启",RemoteFault.Safe(ex),true);
                }
                finally { lockControls(false); }
            };

            Action requestStop=()=>{
                if(active==null || active.IsCancellationRequested)return;
                active.Cancel();
                start.IsEnabled=false;
                start.Content="停止中…";
                show("正在停止","请稍候","正在核对临时网卡、默认路由、目标地址和 DNS。",false);
            };
            panel.Closing+=(s,e)=>{
                if(active!=null) { e.Cancel=true;closing=true;requestStop(); }
                else if(working) e.Cancel=true;
            };
            panel.Closed+=delegate{expiry.Stop();};
            start.Click+=async delegate {
                if(active!=null) {requestStop();return;}
                if(working || io==null || pendingPlan!=null || preview==null || !ack.IsEnabled || ack.IsChecked!=true)return;
                var chosen=preview;
                invalidate();
                lockControls(true);
                active=new CancellationTokenSource();
                var cancel=active;
                start.Content="立即停止";
                start.Background=Ink("A84C21");
                start.BorderBrush=Ink("A84C21");
                start.IsEnabled=true;
                show("正在复核","准备中","正在准备独立恢复进程。本次检查通过后才会临时启用网卡。",false);
                try
                {
                    Action<int> tick=seconds=>panel.Dispatcher.BeginInvoke(new Action(()=>{
                        if(active!=cancel || cancel.IsCancellationRequested)return;
                        show("Windows 路由已核对",String.Format("剩余 {0:00}:{1:00}",seconds/60,seconds%60),
                            "请在 ChatGPT 里连接 Mac，执行一次新的只读操作。此处不能判定远程连接是否成功。",false);
                    }));
                    var result=await Task.Run(()=>RemoteRun.Execute(io,chosen,true,cancel.Token,tick));
                    if(!result.Attempted)show("未发送开启请求","未开启",result.Reason,true);
                    else if(result.Restored)
                    {
                        show(result.Verified?"增强已停止":"未完成网络验证","已恢复",
                            result.Reason+" 已核对原配置、默认路由和 DNS，临时网卡与目标路由已撤下。",!result.Verified);
                        Status("远程增强已停止并核对恢复结果。",false);
                    }
                    else { pendingIO=io;pendingPlan=chosen.Plan;alarm(); }
                }
                catch { pendingIO=io;pendingPlan=chosen.Plan;alarm(); }
                finally
                {
                    active=null;
                    cancel.Dispose();
                    lockControls(false);
                    if(closing && pendingPlan==null)panel.Close();
                    closing=false;
                }
            };
            return panel;
        }
    }
}

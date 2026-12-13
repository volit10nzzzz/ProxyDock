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

        Window remote;
        internal void OpenRemote()
        {
            if(remote==null)RemotePanel();
            if(!remote.IsVisible)remote.Show();
            remote.Activate();
        }
        internal Window RemotePanel() { return RemotePanel(sample ? null : new WindowsRemote()); }

        internal Window RemotePanel(IRemoteIO source)
        {
            if(remote!=null)return remote;
            var f=Dialog("ChatGPT 远程连接增强",
                "在这台电脑上连接 Mac。开启前先检查，用完可随时停止。","开启持续增强");
            var panel=f.Window;
            remote=panel;
            panel.Width=540;
            var entry=Get<Button>("Enhance");
            var entryTitle=Get<TextBlock>("EnhanceLabel");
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
            var hide=ActionButton("后台运行","Button",null);
            hide.Visibility=Visibility.Collapsed;
            hide.IsEnabled=false;
            hide.Click+=delegate{ if(hide.IsEnabled && panel.IsVisible)panel.Hide(); };
            f.Actions.Children.Insert(0,hide);
            panel.RegisterName("RemoteMinimize",hide);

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
            var remoteInfo=Paragraph("",12,"20645C");
            remoteInfo.Visibility=Visibility.Collapsed;
            remoteInfo.Margin=Space(0,7,0,0);
            box.Children.Add(remoteInfo);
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
            int index=0;
            Action reset=()=>{
                remoteInfo.Visibility=Visibility.Collapsed;
                show("等待检查","默认关闭",index==0?
                    "只读检查将核对 Clash、系统解析和网卡，经 Clash 验证 chatgpt.com 的证书。不会开启增强。":
                    "只读检查将核对 Clash、网卡及 chatgpt.com 地址。限时模式需要双栈地址，地址轮换时停止。",false);
            };
            reset();

            f.Title("运行方式");
            var durations=Columns(-1.34,-1,-1,-1);
            var choices=new RadioButton[4];
            string[] labels={"按需持续","90 秒","10 分钟","30 分钟"};
            Func<string> action=()=>index==0?"开启持续增强":"开启 "+labels[index];
            for(int i=0;i<choices.Length;i++)
            {
                var option=new RadioButton { Content=labels[i], IsChecked=i==0,
                    VerticalContentAlignment=VerticalAlignment.Center, FontSize=13, Foreground=Ink("304B62"),
                    Margin=Space(0,4,0,4), Padding=Space(5,0,0,0) };
                choices[i]=option;
                Place(durations,option,i);
            }
            f.Fields.Children.Add(durations);
            var auto=new CheckBox { IsChecked=true, Padding=Space(6,0,0,0), Margin=Space(0,13,0,0),
                Content=Paragraph("自动跟随 DNS 变化 · 适合同时使用 UU（需 Windows 授权）",13,"214C4D") };
            panel.RegisterName("AutoAddresses",auto);
            f.Fields.Children.Add(auto);
            var guide=Paragraph("",12);
            guide.Margin=Space(0,10,0,0);
            f.Fields.Children.Add(guide);
            Action explain=()=>guide.Text=index==0?
                (auto.IsChecked==true?
                "只给通过证书校验的新地址添加临时路由，不重启网卡。已识别的对局期间保留已有连接，暂停新增。":
                "兼容模式无需管理员权限。UU 运行、全屏或已有连接时不自动重建网卡，地址轮换后新连接可能超时。"):
                "到期、解析变化或检测到 UU 进程状态变化时，停止本次增强并核对恢复。";
            explain();
            f.Title("开始之前");
            f.Fields.Children.Add(Paragraph("仅为 chatgpt.com 的目标地址添加临时路由，不改系统 DNS。共用地址的程序可能重连，请避开对局、通话和重要下载。"));
            var indicator=new CheckBox { IsChecked=true, Padding=Space(6,0,0,0), Margin=Space(0,14,0,0),
                Content=Paragraph("显示本次远程握手状态。仅读取本地状态标记，不上传。",12,"435E70") };
            f.Fields.Children.Add(indicator);
            panel.RegisterName("RemoteIndicator",indicator);
            var ack=new CheckBox { IsEnabled=false, IsChecked=false, Padding=Space(6,0,0,0), Margin=Space(0,18,0,0),
                VerticalContentAlignment=VerticalAlignment.Center, Foreground=Ink("273F53"),
                Content=Paragraph("我已结束游戏，同意本次临时调整路由和所选换址方式。",13,"273F53") };
            f.Fields.Children.Add(ack);
            panel.RegisterName("RemoteConfirm",ack);
            panel.RegisterName("RemoteDefault",choices[0]);
            panel.RegisterName("RemoteLonger",choices[2]);
            panel.RegisterName("RemoteStatus",title);

            var expiry=new DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
            var io=pendingIO??source;
            RemotePreview preview=null;
            CancellationTokenSource active=null;
            bool working=false,closing=false,exitRequested=false;
            var observe=new DispatcherTimer { Interval=TimeSpan.FromSeconds(4) };
            RemoteHealth health=null;
            bool scanningStatus=false;
            observe.Tick+=async delegate{
                if(health==null || scanningStatus || active==null || active.IsCancellationRequested)return;
                var pending=health;
                scanningStatus=true;
                try
                {
                    string value=await Task.Run(()=>pending.Poll());
                    if(pending==health && active!=null && !active.IsCancellationRequested)remoteInfo.Text=value;
                }
                finally { scanningStatus=false; }
            };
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
                hide.Visibility=Visibility.Collapsed;
                hide.IsEnabled=false;
                close.Visibility=locked?Visibility.Collapsed:Visibility.Visible;
                close.IsEnabled=!locked;
                indicator.IsEnabled=!locked && !blocked;
                if(locked)remoteInfo.Visibility=Visibility.Collapsed;
                check.IsEnabled=!locked;
                check.Content=blocked ? "核对并尝试恢复" : "只读检查";
                durations.IsEnabled=!locked && !blocked;
                auto.IsEnabled=!locked && !blocked && index==0;
                start.Visibility=blocked?Visibility.Collapsed:Visibility.Visible;
                start.IsEnabled=false;
                start.Content=action();
                start.Background=Ink("087B70");
                start.BorderBrush=Ink("087B70");
            };
            Action alarm=()=>{
                entryTitle.Text="待核对";
                show("无法确认已恢复","需要核对",
                    "请保留 Clash 和本窗口，先点「核对并尝试恢复」。若其他人已修改设置，将保留修改。继续游戏前请检查 Clash 虚拟网卡及系统网络。",true);
                Status("远程增强恢复结果待核对，请重新打开「远程增强」。",true);
                Get<Button>("Enhance").Background=Ink("FFF0DF");
                Get<Button>("Enhance").ToolTip="上一次恢复结果待核对，点击查看";
            };
            lockControls(false);
            if(pendingPlan!=null) alarm();
            RoutedEventHandler changeMode=delegate{
                if(working || pendingPlan!=null)return;
                invalidate();
                explain();
                reset();
            };
            auto.Checked+=changeMode;
            auto.Unchecked+=changeMode;
            foreach(var choice in choices)
                choice.Checked+=delegate{
                    if(working)return;
                    index=Array.IndexOf(choices,choice);
                    auto.IsEnabled=index==0;
                    auto.Visibility=index==0?Visibility.Visible:Visibility.Collapsed;
                    invalidate();
                    start.Content=action();
                    explain();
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
                            entryTitle.Text="远程增强";
                            Get<Button>("Enhance").Background=Ink("EFFAF7");
                            Get<Button>("Enhance").ToolTip="ChatGPT 远程连接增强 · 先只读检查，默认不开启";
                            show("已恢复","已核对","原配置、默认路由和 DNS 已核对，临时网卡和目标路由已撤下。",false);
                            Status("远程增强已停止并核对恢复结果。",false);
                        }
                        else alarm();
                        return;
                    }
                    remoteInfo.Visibility=Visibility.Collapsed;
                    show("只读检查中","未开启","正在检查 Windows 路由、DNS 与目标地址，请稍候。",false);
                    int seconds=RemotePlan.Durations[index];
                    preview=await Task.Run(()=>io.Check(seconds,"PD-"+Guid.NewGuid().ToString("N").Substring(0,12)));
                    int v4=preview.Plan.Targets.Count(a=>a.EndsWith("/32",StringComparison.Ordinal));
                    bool uu=preview.Plan.Accelerator;
                    show("检查通过","2 分钟内有效",
                        String.Format("chatgpt.com  ·  IPv4 共 {0} 个，IPv6 共 {1} 个。",v4,preview.Plan.Targets.Length-v4)+
                        (preview.Plan.V4Only?"仅增强 IPv4，原有 IPv6 出口保持不变。":"")+
                        (uu?"检测到 UU，确认不在对局中再开启。":"开启前将再次核对。"),uu);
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
                hide.IsEnabled=false;
                start.IsEnabled=false;
                start.Content="停止中…";
                show("正在停止","请稍候","正在核对临时网卡、默认路由、目标地址和 DNS。",false);
            };
            panel.Closing+=(s,e)=>{
                if(active!=null) { e.Cancel=true;closing=true;requestStop(); }
                else if(working) e.Cancel=true;
            };
            System.ComponentModel.CancelEventHandler closeOwner=(s,e)=>{
                if(active!=null)
                {
                    e.Cancel=true;
                    closing=exitRequested=true;
                    requestStop();
                }
                else if(working)e.Cancel=true;
                else if(!panel.IsVisible && pendingPlan!=null)
                {
                    e.Cancel=true;
                    if(window.IsVisible)OpenRemote();
                }
            };
            window.Closing+=closeOwner;
            panel.Closed+=delegate{
                window.Closing-=closeOwner;
                remote=null;
                expiry.Stop();
                observe.Stop();
            };
            start.Click+=async delegate {
                if(active!=null) {requestStop();return;}
                if(working || io==null || pendingPlan!=null || preview==null || !ack.IsEnabled || ack.IsChecked!=true)return;
                var chosen=preview;
                invalidate();
                lockControls(true);
                active=new CancellationTokenSource();
                var cancel=active;
                entryTitle.Text="正在复核";
                remoteInfo.Visibility=Visibility.Collapsed;
                bool readIndicator=indicator.IsChecked==true && io is WindowsRemote;
                bool dynamic=chosen.Plan.Persistent && auto.IsChecked==true && io is WindowsRemote;
                // 收起面板后仍由 WPF 消息循环确认用户能操作停止按钮。后台网络线程不能自证界面正常。
                long lastUi=io.Milliseconds;
                var pulse=new DispatcherTimer { Interval=TimeSpan.FromSeconds(2) };
                pulse.Tick+=delegate { Interlocked.Exchange(ref lastUi,io.Milliseconds); };
                pulse.Start();
                Func<bool> responsive=()=>io.Milliseconds-Interlocked.Read(ref lastUi)<24000;
                DateTime started=DateTime.UtcNow;
                entry.ToolTip="点击查看运行状态或停止";
                start.Content="立即停止";
                start.Background=Ink("A84C21");
                start.BorderBrush=Ink("A84C21");
                start.IsEnabled=true;
                show("正在复核","准备中",dynamic?
                    "请在 Windows 确认本次换址。仅换址助手申请管理员权限，取消后不会开启网卡。":
                    "正在准备独立恢复进程。本次检查通过后才会临时启用网卡。",false);
                try
                {
                    Action<int> tick=seconds=>panel.Dispatcher.BeginInvoke(new Action(()=>{
                        if(active!=cancel || cancel.IsCancellationRequested)return;
                        if(readIndicator)
                        {
                            health=new RemoteHealth(started);
                            remoteInfo.Text="等待本次远程握手记录。";
                            remoteInfo.Visibility=Visibility.Visible;
                            observe.Start();
                        }
                        entryTitle.Text="增强运行中";
                        hide.Visibility=Visibility.Visible;
                        hide.IsEnabled=true;
                        entry.Background=Ink("C7F0E8");
                        show("Windows 路由已核对",seconds==RemotePlan.Continuous?"持续运行":
                            String.Format("剩余 {0:00}:{1:00}",seconds/60,seconds%60),
                            "请在 ChatGPT 选择 Mac，执行新的只读操作。可收起面板，点主窗口的「增强运行中」返回。",false);
                    }));
                    Action<string> update=hint=>panel.Dispatcher.BeginInvoke(new Action(()=>{
                        if(active!=cancel || cancel.IsCancellationRequested)return;
                        detail.Text=hint+" 请在 Mac 项目对话中验证新的操作。";
                    }));
                    var result=await Task.Run(()=>{
                        if(!dynamic)return RemoteRun.Execute(io,chosen,true,cancel.Token,tick,update,responsive);
                        // 在网卡启用前完成权限确认。超时、拒绝和检查失败均不降级为其他模式。
                        RouteBridge assistant;
                        try { assistant=RouteBridge.Start(cancel.Token); }
                        catch(OperationCanceledException) { return new RemoteResult {Reason="已取消。"}; }
                        catch(Exception e) { return new RemoteResult { Reason=RemoteFault.Safe(e) }; }
                        using(assistant)
                        {
                            update("助手就绪，正在复核本次地址和恢复条件。");
                            return RemoteRun.Execute(io,chosen,true,cancel.Token,tick,update,responsive,assistant);
                        }
                    });
                    if(!result.Attempted)show("未发送开启请求","未开启",result.Reason,true);
                    else if(result.Restored)
                    {
                        show(result.Verified?"增强已停止":"未完成网络验证","已恢复",
                            result.Reason+" 已核对原配置、默认路由和 DNS，临时网卡与目标路由已撤下。",!result.Verified);
                        Status("远程增强已停止并核对恢复结果。",false);
                    }
                    else { pendingIO=io;pendingPlan=result.LastPlan??chosen.Plan;alarm(); }
                }
                catch { pendingIO=io;pendingPlan=chosen.Plan;alarm(); }
                finally
                {
                    active=null;
                    pulse.Stop();
                    observe.Stop();
                    health=null;
                    remoteInfo.Visibility=Visibility.Collapsed;
                    if(pendingPlan==null)
                    {
                        entryTitle.Text="远程增强";
                        entry.Background=Ink("EFFAF7");
                        entry.ToolTip="ChatGPT 远程连接增强 · 先只读检查，默认不开启";
                    }
                    else if(!panel.IsVisible && window.IsVisible)panel.Show();
                    cancel.Dispose();
                    lockControls(false);
                    if(closing && pendingPlan==null)
                    {
                        panel.Close();
                        if(exitRequested)window.Close();
                    }
                    closing=exitRequested=false;
                }
            };
            return panel;
        }
    }
}

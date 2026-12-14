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
        CancellationTokenSource connecting;
        bool inSession;
        Action beginQuick;
        Func<bool> canReleasePanel;
        internal bool ReleaseFinishedPanel()
        {
            if(remote==null)return true;
            if(inSession || pendingPlan!=null || canReleasePanel==null || !canReleasePanel())return false;
            remote.Close();
            return remote==null;
        }
        void RouteStatus(string text,bool warning=false)
        {
            var status=Get<TextBlock>("RouteState");
            status.Text=text;
            status.ToolTip=text;
            status.Foreground=Ink(warning?"A44219":inSession?"087B70":"425970");
        }
        void LastRemote(string text)
        {
            var label=Get<TextBlock>("MacState");
            label.Text=text;
            label.ToolTip=text;
            label.Foreground=Ink(text.Contains("初始化成功")?"087B70":"425970");
        }
        // 历史查询只在用户点按时运行一次，不参与增强、授权或本轮成功判定。
        async void ReadRecentRemote()
        {
            var button=Get<Button>("RecentRemote");
            if(!button.IsEnabled || closed)return;
            if(inSession || connecting!=null || pendingPlan!=null)
            {
                Status("请在连接面板查看本次状态，历史记录不会替代本次握手。",false);
                return;
            }
            button.IsEnabled=false;
            try
            {
                var recent=new RemoteHealth(DateTime.UtcNow.AddMinutes(-15));
                string result=sample?recent.Result:await Task.Run(()=>recent.Poll());
                if(closed || inSession || connecting!=null || pendingPlan!=null)return;
                bool missing=result.StartsWith("等待");
                string text=missing?"近 15 分钟未见远端握手记录。":"近 15 分钟 · "+result;
                Status(text+"  仅读取本机记录，未发起连接。",result.Contains("超时") || result.Contains("失败"));
            }
            finally { button.IsEnabled=true; }
        }
        void ShowWorkLink(Snapshot s)
        {
            var label=Get<TextBlock>("WorkState");
            var live=s.Codex;
            var title=Get<TextBlock>("WorkLabel");
            bool extra=!s.PortsUnavailable && live!=null && (live.OtherTls>0 || live.PendingTls>0);
            title.Text=extra?"代理连接 · 另有外连":"本机代理连接";
            title.Foreground=Ink(extra?"A44219":"66798D");
            label.Text=s.PortsUnavailable?"无法读取连接":s.Recommended==null?"未找到 Clash":
                live==null?"未观测":!live.Running && !live.HasWorker?"未运行":
                (live.Running?"桌面 "+live.App:"桌面未运行")+"   ·   后台 "+live.Work;
            label.Foreground=Ink(live!=null && live.Work>0?"087B70":"425970");
            title.ToolTip=label.ToolTip=label.Text+"。仅统计桌面及随附后台进程连向推荐入口的 TCP 连接。"+
                (extra?String.Format("另有非回环 443 连接，已建立 {0}，尝试中 {1}。仅凭端口不能确认其是否由虚拟网卡代理。",
                    live.OtherTls,live.PendingTls):"空闲时可能为零，须用实际任务确认。");
        }

        internal async void OpenQuick(bool proxyOnly)
        {
            if(sample || closed || connecting!=null)return;
            if(!CodexLink.CanStart(false,inSession,pendingPlan!=null) || !ReleaseFinishedPanel())
            {
                // 已有面板中的预览、恢复或审批都归原操作，快捷启动绝不代为确认。
                OpenRemote();
                return;
            }
            if(!CodexLink.CanStart(WindowsNetwork.ProtectedActivity(),inSession,pendingPlan!=null))
            {
                Status("检测到游戏、演示或受保护状态，本次没有启动应用或调整路由。",true);
                return;
            }
            var stop=new CancellationTokenSource();
            connecting=stop;
            var button=Get<Button>("CodexStart");
            button.IsEnabled=false;
            Get<Button>("Enhance").IsEnabled=false;
            RouteStatus(proxyOnly?"等待 Clash":"核对启动条件");
            try
            {
                bool launched=await Task.Run(()=>CodexLink.Ensure(stop.Token,proxyOnly));
                if(closed || stop.IsCancellationRequested)return;
                bool scoped=await Task.Run(()=>WindowsNetwork.DomainAdapter());
                if(closed || stop.IsCancellationRequested)return;
                if(proxyOnly || scoped)
                {
                    RouteStatus(scoped?"已发现网卡":"未开启");
                    Status(scoped?"已发现 Clash 域名专用网卡。请直接在 ChatGPT 里选择远端设备，无需开启临时路由。":
                        launched?"已为 ChatGPT 指定本机 Clash。连接数仅反映当前流量，不代表所有连接均已代理。":
                        "Clash 已就绪。ChatGPT 沿用原启动设置。完全退出后再点「代理启动」，新参数才会生效。",!launched && !scoped);
                    Scan(false);
                    return;
                }
                Status(launched?"已启动 ChatGPT。正在核对远程增强。":"已复用 ChatGPT，保留现有任务与原启动参数。",false);
                Scan(false);
                CodexLink.RequireIdle();
                RemotePanel();
                OpenRemote();
                beginQuick();
            }
            catch(Exception e)
            {
                if(closed)return;
                var message=e is RemoteFault?e.Message:"未能安全启动。请核对本机 Clash 和 ChatGPT，或手动打开后重试。";
                RouteStatus("未开启",true);
                Status(message,true);
            }
            finally
            {
                connecting=null;
                stop.Dispose();
                button.IsEnabled=true;
                Get<Button>("Enhance").IsEnabled=true;
            }
        }

        Window remote;
        internal void OpenRemote()
        {
            if(remote==null && pendingPlan==null && !inSession && snapshot!=null && snapshot.DomainAdapter)
            {
                Status("已发现 Clash 域名专用网卡。请在 ChatGPT 中选择远端，再用「查记录」核对握手。",false);
                return;
            }
            if(remote==null)RemotePanel();
            if(!remote.IsVisible)remote.Show();
            remote.Activate();
        }
        internal Window RemotePanel() { return RemotePanel(sample ? null : new WindowsRemote()); }

        internal Window RemotePanel(IRemoteIO source)
        {
            if(remote!=null)return remote;
            var f=Dialog("Codex 远程增强",
                "在 ChatGPT 中选择远端设备。这里负责 Windows 到代理的连接。","开启持续增强");
            var panel=f.Window;
            remote=panel;
            panel.Width=550;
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
            var abandon=ActionButton("放弃核对并退出","Button",null);
            abandon.Visibility=Visibility.Collapsed;
            abandon.Margin=Space(0,0,10,0);
            f.Actions.Children.Insert(0,abandon);
            panel.RegisterName("RemoteAbandon",abandon);

            var box=new StackPanel();
            var row=Columns(-1,0);
            var title=Text("等待检查",16,"17534D",true);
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

            f.Title("01    运行方式");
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
                Content=Paragraph("自动跟随 DNS 变化   ·   需要 Windows 授权",13,"214C4D") };
            panel.RegisterName("AutoAddresses",auto);
            f.Fields.Children.Add(auto);
            var guide=Paragraph("",12);
            guide.Margin=Space(0,10,0,0);
            f.Fields.Children.Add(guide);
            Action explain=()=>guide.Text=index==0?
                (auto.IsChecked==true?
                "只为核验过的新地址添加临时路由。检测到对局时保留现有连接，暂停新增。持续运行时，点 × 只收起窗口。":
                "兼容模式无需管理员权限。UU 运行、全屏或已有连接时不自动重建网卡，地址轮换后新连接可能超时。"):
                "到期、解析变化或检测到 UU 进程状态变化时，停止本次增强并核对恢复。";
            explain();
            f.Title("02    连接与权限");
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
            panel.RegisterName("RemoteDetail",detail);

            var expiry=new DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
            var io=pendingIO??source;
            RemotePreview preview=null;
            CancellationTokenSource active=null;
            bool working=false,closing=false,exitRequested=false,continuousReady=false;
            bool preparingQuick=false,cancelQuick=false;
            bool finished=false;
            // 仅回收终态。旧预览、正在进行的检查和未核实的恢复始终留给原操作。
            canReleasePanel=()=>finished && !working && !preparingQuick && !closing &&
                active==null && preview==null;
            var quickButton=Get<Button>("CodexStart");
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
                    if(pending==health && active!=null && !active.IsCancellationRequested)
                    {
                        remoteInfo.Text=value;
                        LastRemote(value.StartsWith("等待")?"等待握手":value);
                    }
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
                abandon.Visibility=blocked && !locked?Visibility.Visible:Visibility.Collapsed;
                close.Content=blocked?"收起":"关闭";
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
                RouteStatus("恢复待核对",true);
                LastRemote("观测已结束");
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
            Func<bool,Task> previewRun=async oneClick=>{
                if(working || io==null)return;
                finished=false;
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
                            finished=true;
                            pendingPlan=null;
                            pendingIO=null;
                            entryTitle.Text="远程增强";
                            RouteStatus("已恢复");
                            Get<Button>("Enhance").Background=Ink("EFFAF7");
                            Get<Button>("Enhance").ToolTip="ChatGPT 远程连接增强 · 先只读检查，默认不开启";
                            show("已恢复","已核对","原配置、默认路由和 DNS 已核对，临时网卡和目标路由已撤下。",false);
                            Status("远程增强已停止并核对恢复结果。",false);
                        }
                        else alarm();
                        return;
                    }
                    remoteInfo.Visibility=Visibility.Collapsed;
                    show("只读检查中","未开启",oneClick?
                        "本次将申请临时路由。Windows 确认前不会启用，可点 × 取消。":
                        "正在检查 Windows 路由、DNS 与目标地址，请稍候。",false);
                    int seconds=RemotePlan.Durations[index];
                    preview=await Task.Run(()=>io.Check(seconds,"PD-"+Guid.NewGuid().ToString("N").Substring(0,12)));
                    if(oneClick && cancelQuick){invalidate();return;}
                    int v4=preview.Plan.Targets.Count(a=>a.EndsWith("/32",StringComparison.Ordinal));
                    bool uu=preview.Plan.Accelerator;
                    show("检查通过","2 分钟内有效",
                        String.Format("chatgpt.com  ·  IPv4 共 {0} 个，IPv6 共 {1} 个。",v4,preview.Plan.Targets.Length-v4)+
                        (preview.Plan.V4Only?"仅增强 IPv4，原有 IPv6 出口保持不变。":"")+
                        (uu?"检测到 UU，请确认已离开对局。":"请确认游戏和重要通话已结束。"),uu);
                    ack.IsEnabled=true;
                    expiry.Start();
                }
                catch(Exception ex)
                {
                    invalidate();
                    finished=oneClick;
                    if(prior!=null) alarm();
                    else show("未通过检查","未开启",RemoteFault.Safe(ex),true);
                }
                finally { lockControls(false); }
            };
            check.Click+=async delegate{await previewRun(false);};

            Action requestStop=()=>{
                if(active==null || active.IsCancellationRequested)return;
                active.Cancel();
                RouteStatus("正在停止");
                hide.IsEnabled=false;
                start.IsEnabled=false;
                start.Content="停止中…";
                show("正在停止","请稍候","正在核对临时网卡、默认路由、目标地址和 DNS。",false);
            };
            abandon.Click+=delegate{
                if(sample || working || active!=null || pendingPlan==null)return;
                if(!Ask("确认放弃本次恢复核对？",
                    "临时网卡或路由可能仍在。退出将丢失本次恢复依据，之后只能手动检查 Clash 和系统网络。取消可返回继续核对。",
                    "仍然退出"))return;
                if(working || active!=null || pendingPlan==null)return;
                pendingPlan=null;
                pendingIO=null;
                panel.Close();
                window.Close();
            };
            panel.Closing+=(s,e)=>{
                if(pendingPlan!=null && active==null && !working)
                {
                    // 恢复标记只在内存中。隐藏窗口仍保留主窗口退出保护和重试入口。
                    e.Cancel=true;
                    if(panel.IsVisible)panel.Hide();
                    Status("上次恢复仍待核对。请打开「待核对」查看详情。",true);
                    return;
                }
                if(preparingQuick && active==null && working) {e.Cancel=true;cancelQuick=true;return;}
                if(continuousReady && !closing && active!=null && !active.IsCancellationRequested)
                {
                    e.Cancel=true;
                    panel.Hide();
                    Status("已收起增强面板。用「查看连接 → 立即停止」恢复网络。",false);
                    return;
                }
                if(active!=null) { e.Cancel=true;closing=true;requestStop(); }
                else if(working) e.Cancel=true;
            };
            System.ComponentModel.CancelEventHandler closeOwner=(s,e)=>{
                if(preparingQuick && active==null && working) {e.Cancel=true;cancelQuick=true;return;}
                if(continuousReady && !closing && active!=null && !active.IsCancellationRequested)
                {
                    e.Cancel=true;
                    panel.Hide();
                    window.WindowState=WindowState.Minimized;
                    Status("增强仍在运行。请先点「查看连接 → 立即停止」再退出。",false);
                    return;
                }
                if(active!=null)
                {
                    e.Cancel=true;
                    closing=exitRequested=true;
                    requestStop();
                }
                else if(working)e.Cancel=true;
                else if(pendingPlan!=null)
                {
                    e.Cancel=true;
                    if(window.IsVisible)OpenRemote();
                }
            };
            window.Closing+=closeOwner;
            panel.Closed+=delegate{
                window.Closing-=closeOwner;
                remote=null;
                beginQuick=null;
                canReleasePanel=null;
                expiry.Stop();
                observe.Stop();
            };
            Func<bool,Task> startRun=async oneClick=>{
                if(active!=null) {requestStop();return;}
                if(working || io==null || pendingPlan!=null || preview==null || !ack.IsEnabled)return;
                if(oneClick)
                {
                    if(!preparingQuick || cancelQuick || sample || !(io is WindowsRemote) ||
                        !preview.Plan.Persistent || auto.IsChecked!=true || WindowsNetwork.ProtectedActivity())
                    {
                        invalidate();
                        finished=true;
                        RouteStatus("未开启",true);
                        show("已跳过增强","未开启","检测到活动或检查条件变化。在对局外重新检查即可。",true);
                        return;
                    }
                }
                else if(ack.IsChecked!=true)return;
                preparingQuick=false;
                var chosen=preview;
                invalidate();
                lockControls(true);
                active=new CancellationTokenSource();
                var cancel=active;
                inSession=true;
                quickButton.Content="查看连接";
                quickButton.ToolTip="查看本次远程增强状态，或点击立即停止并恢复网络";
                RouteStatus("正在复核");
                LastRemote("等待握手");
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
                        if(readIndicator && health==null)
                        {
                            health=new RemoteHealth(started);
                            remoteInfo.Text="等待本次远程握手记录。";
                            remoteInfo.Visibility=Visibility.Visible;
                            observe.Start();
                        }
                        if(indicator.IsChecked!=true)LastRemote("已关闭观测");
                        continuousReady=seconds==RemotePlan.Continuous;
                        RouteStatus(continuousReady?(dynamic?"运行中 · 自动换址":"运行中 · 兼容"):"限时运行中");
                        window.Title=continuousReady?"ProxyDock   ·   增强运行中，× 最小化":"ProxyDock   ·   限时增强";
                        panel.Title=continuousReady?"增强运行中   ·   × 收起到后台":"限时增强   ·   × 停止";
                        entryTitle.Text="增强运行中";
                        hide.Visibility=Visibility.Visible;
                        hide.IsEnabled=true;
                        entry.Background=Ink("C7F0E8");
                        show("Windows 路由已核对",seconds==RemotePlan.Continuous?"持续运行":
                            String.Format("剩余 {0:00}:{1:00}",seconds/60,seconds%60),
                            "请在 ChatGPT 中选择远端设备，执行新的只读操作。",false);
                        if(oneClick && continuousReady && panel.IsVisible)panel.Hide();
                    }));
                    Action<string> update=hint=>panel.Dispatcher.BeginInvoke(new Action(()=>{
                        if(active!=cancel || cancel.IsCancellationRequested)return;
                        detail.Text=hint;
                        if(continuousReady && dynamic)
                            RouteStatus(hint.Contains("暂停添加")?"运行中 · 对局保护":
                                hint.Contains("部分新地址") || hint.Contains("解析暂时")?"运行中 · 待核对":
                                hint.Contains("正通过 Clash")?"运行中 · 核验中":"运行中 · 自动换址");
                        Get<TextBlock>("RouteState").ToolTip=hint;
                    }));
                    var result=await Task.Run(()=>{
                        if(!dynamic)return RemoteRun.Execute(io,chosen,true,cancel.Token,tick,update,responsive);
                        // 在网卡启用前完成权限确认。超时、拒绝和检查失败均不降级为其他模式。
                        RouteBridge assistant;
                        try
                        {
                            CodexLink.RequireIdle();
                            assistant=RouteBridge.Start(cancel.Token);
                        }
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
                    inSession=continuousReady=false;
                    quickButton.Content="代理启动";
                    quickButton.ToolTip="先等待 Clash 就绪，再启动或复用 ChatGPT。临时路由请点「远程增强」。";
                    window.Title="ProxyDock";
                    panel.Title="Codex 远程增强   ·   ProxyDock";
                    LastRemote("观测已结束");
                    if(pendingPlan==null)
                    {
                        RouteStatus(badge.Text=="已恢复"?"已恢复":"未开启");
                        Get<TextBlock>("RouteState").ToolTip=detail.Text;
                        if(!panel.IsVisible)Status(detail.Text,true);
                    }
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
                    else if(!panel.IsVisible && window.IsVisible && !WindowsNetwork.ProtectedActivity())panel.Show();
                    cancel.Dispose();
                    lockControls(false);
                    finished=pendingPlan==null;
                    if(closing && pendingPlan==null)
                    {
                        panel.Close();
                        if(exitRequested)window.Close();
                    }
                    closing=exitRequested=false;
                }
            };
            start.Click+=async delegate{await startRun(false);};
            beginQuick=async ()=>{
                if(sample || pendingPlan!=null || working || preparingQuick || active!=null)return;
                preparingQuick=true;
                ack.Visibility=Visibility.Collapsed;
                try
                {
                    RouteStatus("正在检查");
                    await previewRun(true);
                    if(cancelQuick || preview==null)
                    {
                        RouteStatus("未开启",!cancelQuick);
                        if(cancelQuick){preparingQuick=false;panel.Close();}
                        return;
                    }
                    await startRun(true);
                }
                finally {preparingQuick=false;ack.Visibility=Visibility.Visible;}
            };
            return panel;
        }
    }
}

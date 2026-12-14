using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Controls.Primitives;

namespace ProxyDock
{
    internal static class DesktopTests
    {
        static void Assert(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            Console.WriteLine("OK  " + label);
        }
        static Entry Item(Snapshot s, string url, string name, string source, bool active, bool manual)
        {
            var entry = Discovery.Merge(s.Entries,Endpoint.Parse(url),source,name,manual);
            entry.Listening = active;
            if (active)
            {
                entry.Owner = "verge-mihomo";
                entry.Pid = 1024;
            }
            return entry;
        }

        static void Render(Dashboard dashboard, int width, int height, string name)
        {
            var surface = (Grid)dashboard.Window.FindName("Surface");
            surface.Measure(new Size(width,height));
            surface.Arrange(new Rect(0,0,width,height));
            surface.UpdateLayout();
            var image = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            image.Render(surface);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(image));
            using (var file = File.Create(name)) enc.Save(file);
            Console.WriteLine("RENDER  " + Path.GetFileName(name) + "  " + width + "x" + height);
        }

        static void RemotePanel(Dashboard dashboard)
        {
            Assert(dashboard.Window.FindName("Enhance") is Button,"主页面有独立的远程增强入口");
            var panel=dashboard.RemotePanel();
            var root=(FrameworkElement)panel.Content;
            int width=496;
            root.Measure(new Size(width,900));
            int height=(int)Math.Ceiling(root.DesiredSize.Height);
            root.Arrange(new Rect(0,0,width,height));
            root.UpdateLayout();
            var check=(Button)panel.FindName("RemoteCheck");
            var start=(Button)panel.FindName("RemoteStart");
            var ack=(CheckBox)panel.FindName("RemoteConfirm");
            Assert(check!=null && check.IsEnabled && !check.IsDefault &&
                !start.IsEnabled && !start.IsDefault && !ack.IsEnabled && ack.IsChecked==false,"打开菜单不能触发网络，默认禁止开启");
            Assert(start.Content.ToString().Contains("持续") && ((RadioButton)panel.FindName("RemoteDefault")).IsChecked==true,
                "远程面板默认按需持续，但需要主动确认");
            Assert(!((Button)panel.FindName("RemoteMinimize")).IsEnabled &&
                ((CheckBox)panel.FindName("RemoteIndicator")).IsChecked==true,"检查前不可后台运行，连接记录可自行关闭");
            var routes=(CheckBox)panel.FindName("AutoAddresses");
            Assert(routes!=null && routes.IsChecked==true && routes.IsEnabled,"持续模式显示自动换址选项，打开面板不申请系统权限");
            var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            image.Render(root);
            var enc=new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(image));
            using(var file=File.Create("out/remote.png"))enc.Save(file);
            Console.WriteLine("RENDER  remote.png  "+width+"x"+height);
            check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(!start.IsEnabled && !ack.IsEnabled,"演示模式无法接触真实网卡");
            panel.Close();
        }

        static void WaitUI(Func<bool> done)
        {
            var frame=new DispatcherFrame();
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var t=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(15) };
            t.Tick+=delegate{ if(done() || watch.ElapsedMilliseconds>5500) frame.Continue=false; };
            t.Start();
            Dispatcher.PushFrame(frame);
            t.Stop();
            if(!done())throw new Exception("模拟界面超时");
        }

        static void RemoteFlow(bool close,bool fail)
        {
            var original=System.Threading.SynchronizationContext.Current;
            System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            try
            {
                var dashboard=new Dashboard(null,new Settings(),true);
                var io=new RemoteTests.StandIn { Interactive=true, FailStop=fail };
                var panel=dashboard.RemotePanel(io);
                var check=(Button)panel.FindName("RemoteCheck");
                var start=(Button)panel.FindName("RemoteStart");
                var ack=(CheckBox)panel.FindName("RemoteConfirm");
                var status=(TextBlock)panel.FindName("RemoteStatus");
                var longer=(RadioButton)panel.FindName("RemoteLonger");
                bool closed=false;
                panel.Closed+=delegate{closed=true;};
                Click(check);
                WaitUI(()=>check.IsEnabled);
                Assert(ack.IsEnabled && !start.IsEnabled && io.Started==0,"面板只读预览不启动增强");
                ack.IsChecked=true;
                Assert(start.IsEnabled,"面板勾选后才允许限时开启");
                var routes=(CheckBox)panel.FindName("AutoAddresses");
                routes.IsChecked=false;
                Assert(!start.IsEnabled && !ack.IsEnabled && ack.IsChecked==false,"换址方式变化必须重新预览和确认");
                Click(check);
                WaitUI(()=>check.IsEnabled);
                ack.IsChecked=true;
                longer.IsChecked=true;
                Assert(!routes.IsEnabled && routes.Visibility==Visibility.Collapsed,"限时模式不请求自动换址权限");
                Assert(!start.IsEnabled && ack.IsChecked==false && !ack.IsEnabled &&
                    start.Content.ToString().Contains("10 分钟"),"面板调整时长使旧授权失效");
                Click(check);
                WaitUI(()=>check.IsEnabled);
                ack.IsChecked=true;
                Click(start);
                WaitUI(()=>status.Text.Contains("Windows"));
                Assert(io.Started==1 && io.Plan.Duration==600 && !check.IsEnabled && start.IsEnabled &&
                    !ack.IsEnabled && !longer.IsEnabled,"面板运行期间只允许停止");
                if(close)panel.Close();else Click(start);
                WaitUI(()=>check.IsEnabled || closed);
                if(fail)
                {
                    Assert(!closed && start.Visibility==Visibility.Collapsed && status.Text.Contains("无法确认"),
                        "面板恢复失败时显示明确警告并禁止再次开启");
                    bool ownerClosed=false;
                    dashboard.Window.Closed+=delegate{ownerClosed=true;};
                    panel.Close();
                    dashboard.Window.Close();
                    Assert(!closed && !ownerClosed && !dashboard.ReleaseFinishedPanel() &&
                        dashboard.RemotePanel(io)==panel && status.Text.Contains("无法确认"),
                        "待恢复时子窗和主窗都不能误销毁唯一的核对依据");
                    io.FailStop=false;
                    Click(check);
                    WaitUI(()=>check.IsEnabled);
                    Assert(status.Text.Contains("已恢复") && !start.IsEnabled && io.Started==1,
                        "面板仅针对原标记重试恢复");
                    Assert(dashboard.ReleaseFinishedPanel() && closed,
                        "恢复核实后允许正常退出，下一次启动需要新检查");
                    dashboard.Window.Close();
                    Assert(ownerClosed,"恢复核实后解除主窗口退出保护");
                }
                else Assert(closed==close && io.Stopped==1 && !start.IsEnabled && !ack.IsEnabled,
                    close ? "面板关窗先停止再退出" : "面板立即停止后需要重新预览");
                if(!closed)panel.Close();
            }
            finally { System.Threading.SynchronizationContext.SetSynchronizationContext(original); }
        }

        static void OngoingPanel()
        {
            var original=System.Threading.SynchronizationContext.Current;
            System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            try
            {
                var d=new Dashboard(null,new Settings(),true);
                var io=new RemoteTests.StandIn { Interactive=true,StopAt=100000 };
                var panel=d.RemotePanel(io);
                var check=(Button)panel.FindName("RemoteCheck");
                var start=(Button)panel.FindName("RemoteStart");
                var hide=(Button)panel.FindName("RemoteMinimize");
                var status=(TextBlock)panel.FindName("RemoteStatus");
                var ack=(CheckBox)panel.FindName("RemoteConfirm");
                ((CheckBox)panel.FindName("RemoteIndicator")).IsChecked=false;
                Click(check);
                WaitUI(()=>check.IsEnabled);
                Assert(!start.IsEnabled && ack.IsEnabled,"持续模式预检不隐式授权");
                Assert(!d.ReleaseFinishedPanel() && d.RemotePanel(io)==panel,
                    "快捷重入保留手工预览，不能把它转成授权");
                ack.IsChecked=true;
                Click(start);
                WaitUI(()=>hide.IsEnabled);
                Assert(io.Plan.Persistent && io.Started==1 && io.Stopped==0 && start.Content.ToString()=="立即停止",
                    "持续模式可收起，运行时有明确停止入口");
                bool closed=false,disposed=false;
                d.Window.Closed+=delegate{closed=true;};
                panel.Closed+=delegate{disposed=true;};
                Assert(((TextBlock)d.Window.FindName("RouteState")).Text.Contains("运行") &&
                    ((TextBlock)d.Window.FindName("MacState")).Text.Contains("关闭"),
                    "持续模式状态独立显示，关闭握手显示后不沿用旧结果");
                panel.Opacity=0;
                panel.ShowActivated=false;
                panel.Show();
                panel.Close();
                WaitUI(()=>!panel.IsVisible);
                Assert(!disposed && io.Stopped==0 && io.Signalled==0 && hide.IsEnabled &&
                    start.Content.ToString()=="立即停止","持续模式关面板保留同一会话和停止入口");
                Assert(!d.ReleaseFinishedPanel() && d.RemotePanel(io)==panel && io.Started==1 && !check.IsEnabled,
                    "重复进入复用同一面板，不重复授权、重建或开启第二次");
                d.Window.Close();
                Assert(!closed && io.Stopped==0 && d.Window.WindowState==WindowState.Minimized,
                    "持续模式主窗口关闭仅最小化，防止误断开");
                Click(start);
                WaitUI(()=>check.IsEnabled);
                Assert(io.Stopped==1 && io.Signalled==1 && status.Text.Contains("停止"),
                    "明确停止只恢复一次");
                Assert(((TextBlock)d.Window.FindName("RouteState")).Text.Contains("恢复") &&
                    ((TextBlock)d.Window.FindName("MacState")).Text.Contains("结束"),
                    "核实撤销后主界面不再显示开启或远端成功");
                Assert(d.ReleaseFinishedPanel() && disposed,"停止核实后再次双击可释放旧面板");
                var nextIo=new RemoteTests.StandIn { Interactive=true,StopAt=100000 };
                var next=d.RemotePanel(nextIo);
                Assert(next!=panel && !((CheckBox)next.FindName("RemoteConfirm")).IsChecked.Value &&
                    !((Button)next.FindName("RemoteStart")).IsEnabled,"再次启动创建全新面板，不沿用旧预览、勾选或许可");
                Click((Button)next.FindName("RemoteCheck"));
                WaitUI(()=>((Button)next.FindName("RemoteCheck")).IsEnabled);
                ((CheckBox)next.FindName("RemoteConfirm")).IsChecked=true;
                Click((Button)next.FindName("RemoteStart"));
                WaitUI(()=>((Button)next.FindName("RemoteMinimize")).IsEnabled);
                Assert(io.Started==1 && io.Stopped==1 && nextIo.Started==1,
                    "一次明确的再次开启只建立一次新会话");
                Click((Button)next.FindName("RemoteStart"));
                WaitUI(()=>((Button)next.FindName("RemoteCheck")).IsEnabled);
                next.Close();
                d.Window.Close();
                Assert(disposed && closed,"停止后窗口正常退出");
            }
            finally { System.Threading.SynchronizationContext.SetSynchronizationContext(original); }
        }

        static void Demo()
        {
            var s = new Snapshot { SystemProxy = true, Time = DateTime.Today.AddHours(10).AddMinutes(25) };
            s.Codex=new CodexLink { App=3,Running=true,Work=2,HasWorker=true };
            var entry = Item(s, "http://127.0.0.1:7890", "Clash Verge","Clash 配置",true,false);
            entry.ConfiguredPort = true;
            entry.Sources.Add("Windows");
            Item(s,"socks5://127.0.0.1:7891","本地 SOCKS5","手动",false,true);
            Item(s,"https://proxy.example.org:8443","开发环境","手动",false,true);
            var cfg = new Settings();
            var installed = new List<AppItem>();
            foreach (string label in new[] {"ChatGPT","Visual Studio Code","Google Chrome","Microsoft Edge","PowerShell 7","Git Bash"})
            {
                var app = AppItem.Create(label,@"C:\Demo\" + label + ".exe",installed.Count < 4);
                if (label=="Visual Studio Code") app.Route = "https://proxy.example.org:8443";
                if (installed.Count < 2) cfg.Apps.Add(app);
                installed.Add(app);
            }
            var view = new Dashboard(null,cfg,true);
            view.Preview(s,installed);
            var w = view.Window;
            Assert(((StackPanel)w.FindName("Entries")).Children.Count==3,"多入口列表");
            Assert(((StackPanel)w.FindName("Apps")).Children.Count==6,"自动应用和已保存分配合并");
            Assert(((TextBlock)w.FindName("BestAddress")).Text==entry.Endpoint.Url,"推荐地址");
            RemotePanel(view);
            RemoteFlow(false,false);
            RemoteFlow(true,false);
            RemoteFlow(false,true);
            OngoingPanel();
            Assert(w.FindName("WorkState") is TextBlock && w.FindName("MacState") is TextBlock &&
                w.FindName("RouteState") is TextBlock && w.FindName("CodexStart") is Button,
                "首页将后台代理、远端握手和路由状态分开");
            Assert(((TextBlock)w.FindName("MacState")).Text.Contains("未观测") &&
                !((TextBlock)w.FindName("RouteState")).Text.Contains("运行"),
                "首次打开无访问、无远端成功推断");
            Assert((string)((Button)w.FindName("CodexStart")).Content=="代理启动","日常入口与需要单独确认的增强分开");
            s.Codex.PendingTls=1;
            view.Preview(s,installed);
            Assert(((TextBlock)w.FindName("WorkLabel")).Text.Contains("另有外连") &&
                ((string)((TextBlock)w.FindName("WorkState")).ToolTip).Contains("尝试中 1"),
                "有代理连接的同时提示其他非回环连接");
            s.Codex.PendingTls=0;
            s.Codex.Scoped=2;
            s.DomainAdapter=true;
            view.Preview(s,installed);
            Assert(((TextBlock)w.FindName("RouteLabel")).Text.Contains("域名代理") &&
                ((TextBlock)w.FindName("RouteState")).Text.Contains("2") &&
                !((TextBlock)w.FindName("WorkLabel")).Text.Contains("另有外连"),
                "域名网卡只显示实际连接，不冒充远端已握手");
            Render(view,970,592,"out/scoped.png");
            s.Codex.Scoped=0;
            s.DomainAdapter=false;
            view.Preview(s,installed);
            var recent=w.FindName("RecentRemote") as Button;
            Assert(recent!=null && recent.IsEnabled && !recent.IsDefault,"无需开启增强即可主动查看本地连接记录");
            Click(recent);
            Assert(((TextBlock)w.FindName("Notice")).Text.Contains("未见") &&
                ((TextBlock)w.FindName("RouteState")).Text.Contains("未开启") && w.OwnedWindows.Count==0,
                "查看历史无记录时不启动增强、不打开授权窗口、不推断远端在线");
            Render(view,1152,813,"out/demo.png");
            Render(view,970,592,"out/compact.png");
            Assert(((ScrollViewer)w.FindName("AppScroll")).ViewportHeight>=130 &&
                ((ScrollViewer)w.FindName("EntryScroll")).ViewportHeight>=95,
                "最小窗口的入口和应用有足够的可滚动高度");
            Render(view,1152,813,"out/expanded.png");
            Assert(((Border)w.FindName("AssignHint")).IsVisible || ((Border)w.FindName("AssignHint")).Visibility==Visibility.Visible,
                "恢复正常窗口后重新显示提示");
            ((TextBox)w.FindName("Search")).Text = "ChatGPT";
            Assert(((StackPanel)w.FindName("Apps")).Children.Count==1,"应用筛选");
            ((TextBox)w.FindName("Search")).Clear();
            ((Button)w.FindName("Saved")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(((StackPanel)w.FindName("Apps")).Children.Count==2,"仅显示已保存");
            var blank = new Dashboard(null,new Settings(),true);
            blank.Preview(new Snapshot { Time=s.Time },new List<AppItem>());
            Assert(!((Button)blank.Window.FindName("Test")).IsEnabled,"无入口时不可发请求");
            Render(blank,970,592,"out/empty.png");
            var targets = new List<AppItem>();
            var test = new Settings();
            for (int i=0; i<40; i++)
            {
                var custom = AppItem.Create("测试应用 " + i, @"C:\Demo\F" + i + ".exe", i%2==0);
                targets.Add(custom);
            }
            var longList = new Dashboard(null,test,true);
            longList.Preview(s,targets);
            Render(longList,970,592,"out/list.png");
            var scroll=(ScrollViewer)longList.Window.FindName("AppScroll");
            scroll.ScrollToBottom();
            scroll.UpdateLayout();
            Assert(scroll.VerticalOffset>0 && scroll.VerticalOffset==scroll.ScrollableHeight,"长列表可滚动到最后一行");
            var waiting = new Snapshot { Time=s.Time };
            var after = new Dashboard(null,cfg,true);
            after.Preview(waiting,installed);
            var missingApps = (StackPanel)after.Window.FindName("Apps");
            Assert(Controls<Button>(missingApps).Where(b=>Object.Equals(b.Content,"启动")).All(b=>!b.IsEnabled),
                "代理不可用时禁用启动");
            after.Preview(s,installed);
            Assert(Controls<Button>(missingApps).Any(b=>Object.Equals(b.Content,"启动") && b.IsEnabled),
                "Clash 启动后刷新可重新启动应用");
            GameStatus(installed,s.Time);
        }

        static void GameStatus(List<AppItem> installed,DateTime now)
        {
            var play=new Dashboard(null,new Settings(),true);
            var state=new Snapshot {Time=now};
            var active=Item(state,"http://127.0.0.1:7897","Clash Verge","Clash 配置",true,false);
            active.ConfiguredPort=true;
            var steam=new PortRow { Pid=12,Remote=System.Net.IPAddress.Loopback,RemotePort=7897 };
            state.Rows.Add(steam);
            state.Rows.Add(new PortRow { Pid=9,Remote=System.Net.IPAddress.Loopback,RemotePort=6123 });
            var label=(TextBlock)play.Window.FindName("RouteLabel");
            var line=(TextBlock)play.Window.FindName("Notice");
            Func<int,string> identify=id=>id==12?"Steam":"uu";
            state.ObserveGame(n=>n=="r5apex_dx12" || n=="uu",identify);
            play.Preview(state,installed);
            Assert(label.Text.Contains("游戏保护") && line.Text.Contains("Steam") && line.Text.Contains("Clash") &&
                ((TextBlock)play.Window.FindName("RouteState")).Text.Contains("未开启"),
                "游戏保护与 Steam 实际使用 Clash 分开提示，不把运行中的加速器当作已开启增强");
            Render(play,970,592,"out/playing.png");
            steam.Connecting=true;
            state.ObserveGame(n=>n=="uu",identify);
            play.Preview(state,installed);
            Assert(!label.Text.Contains("游戏保护") && !line.Text.Contains("Steam"),
                "退出游戏但保留 UU 时清除保护提示，连接尝试不当作 Steam 已连代理");
            steam.Connecting=false;
            steam.RemotePort=6123;
            state.ObserveGame(n=>n=="League of Legends",identify);
            play.Preview(state,installed);
            Assert(label.Text.Contains("游戏保护") && !line.Text.Contains("Steam"),
                "其他端口的 Steam 连接不触发代理警告");
            steam.RemotePort=7897;
            state.ObserveGame(n=>false,id=>"uu");
            play.Preview(state,installed);
            Assert(!line.Text.Contains("Steam"),"不把其他应用的代理连接当成 Steam");
            state.ObserveGame(n=>false,identify);
            play.Preview(state,installed);
            Assert(!label.Text.Contains("游戏保护") && line.Text.Contains("Steam"),
                "即使未启动游戏，Steam 仍连到代理时继续提示");
            active.Listening=false;
            state.ObserveGame(n=>false,identify);
            play.Preview(state,installed);
            Assert(!line.Text.Contains("Steam") && label.Text.Contains("等待 Clash"),
                "Clash 退出后不再显示旧连接，提示先恢复代理入口");
        }

        static IEnumerable<T> Controls<T>(DependencyObject parent) where T:DependencyObject
        {
            if (parent is T) yield return (T)parent;
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
                foreach (var nested in Controls<T>(child)) yield return nested;
        }

        static void Click(Button button)
        {
            if (button==null || !button.IsEnabled) throw new Exception("Inactive button");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        static void ButtonNamed(Window w, string name)
        {
            Click(Controls<Button>(w).Single(b=>Object.Equals(b.Content,name)));
        }

        static void CaptureForm(Window w, string target)
        {
            var root=(FrameworkElement)w.Content;
            if (root is ScrollViewer) ((ScrollViewer)root).Background=Brushes.White;
            root.UpdateLayout();
            if (root.ActualWidth<1 || root.ActualHeight<1) return;
            var image=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(root);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var stream=File.Create(target)) encoder.Save(stream);
        }

        static void Forms()
        {
            string temp=Path.Combine(Path.GetTempPath(),"ProxyDock-Forms-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                var store=new SettingsFile(Path.Combine(temp,"settings.json"));
                var cfg=store.Read();
                var view=new Dashboard(store,cfg,true);
                var main=view.Window;
                main.ShowActivated=false;
                main.ShowInTaskbar=false;
                main.Opacity=0;
                main.Show();
                try
                {
                    var snap=new Snapshot { SystemProxy=true,Time=DateTime.Today.AddHours(9) };
                    var demo=Item(snap,"http://127.0.0.1:7890","Clash Verge","Clash 配置",true,false);
                    demo.ConfiguredPort=true;
                    var app=AppItem.Create("ChatGPT",@"C:\Demo\chatgpt-desktop.exe",true);
                    var all=new List<AppItem> {app};
                    view.Preview(snap, all);
                    var steps=new Queue<Action<Window>>();
                    Exception failure=null;
                    var service=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(75) };
                    DateTime timeout=DateTime.UtcNow.AddSeconds(12);
                    service.Tick+=(sender,e)=>{
                        var owned=main.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.IsVisible);
                        if (owned==null) return;
                        try
                        {
                            if (DateTime.UtcNow>timeout || steps.Count==0) throw new Exception("Unexpected form " + owned.Title);
                            steps.Dequeue()(owned);
                        }
                        catch (Exception ex) { failure=ex; owned.Close(); }
                    };
                    service.Start();
                    steps.Enqueue(w=>{
                        var fields=Controls<TextBox>(w).ToArray();
                        fields[0].Text="开发代理";
                        fields[1].Text="http://bad:pass@localhost:8000";
                        ButtonNamed(w,"保存入口");
                        Assert(!File.Exists(store.FileName) && w.IsVisible,"拒绝带凭据地址且不落盘");
                        fields[1].Text="socks5://127.0.0.1:1080";
                        CaptureForm(w,"out/add.png");
                        ButtonNamed(w,"保存入口");
                    });
                    Click((Button)main.FindName("AddProxy"));
                    if (failure!=null) throw failure;
                    var disk = new SettingsFile(store.FileName).Read();
                    Assert(disk.Manual.Single().Url=="socks5://127.0.0.1:1080","新增代理后独立读回");
                    Item(snap,disk.Manual.First().Url,"开发代理","手动",false,true);
                    view.Preview(snap,all);
                    steps.Enqueue(w=>{
                        Assert(Controls<ListBox>(w).Single().Items.Count==1,"按入口选择应用");
                        CaptureForm(w,"out/pick.png");
                        ButtonNamed(w,"下一步");
                    });
                    steps.Enqueue(w=>{
                        var choice=Controls<ComboBox>(w).Single();
                        Assert((string)((ComboBoxItem)choice.SelectedItem).Tag==disk.Manual[0].Url,"选中固定地址带入分配窗口");
                        CaptureForm(w,"out/assign.png");
                        ButtonNamed(w,"保存分配");
                    });
                    Click((Button)main.FindName("AssignEntry"));
                    if (failure!=null) throw failure;
                    disk=new SettingsFile(store.FileName).Read();
                    Assert(disk.Apps.Single().Route==disk.Manual.First().Url,"分配落盘与重新载入");
                    var old=disk.Apps.Single().Id;
                    view.Preview(snap,all);
                    steps.Enqueue(w=>{
                        var choice=Controls<ComboBox>(w).Single();
                        choice.SelectedIndex=0;
                        Controls<RadioButton>(w).Last().IsChecked=true;
                        ButtonNamed(w,"保存分配");
                    });
                    Click(Controls<Button>((StackPanel)main.FindName("Apps")).First());
                    if (failure!=null) throw failure;
                    disk=new SettingsFile(store.FileName).Read();
                    Assert(disk.Apps.Single().Route==Routes.Auto && !disk.Apps.Single().Chromium &&
                        disk.Apps.Single().Id==old,"改回自动跟随且快捷方式编号不变");
                    steps.Enqueue(w=>ButtonNamed(w,"知道了"));
                    Click((Button)main.FindName("Help"));
                    if (failure!=null) throw failure;
                    Assert(steps.Count==0,"使用说明关闭");
                    service.Stop();
                }
                finally { main.Close(); }
            }
            finally { Directory.Delete(temp,true); }
        }

        static void ReadLocal(bool check, bool forward)
        {
            var items = Catalog.Installed();
            var state = Discovery.Find(new Settings());
            Console.WriteLine("LOCAL  candidates={0}  apps={1}  system={2}  partial={3}  table_error={4}",
                state.Entries.Count, items.Count,state.SystemProxy,state.Partial,state.PortsUnavailable);
            Console.WriteLine("LOCAL  ChatGPT={0} running={1}  Edge={2}  PowerShell7={3}",
                items.Any(i=>i.Name=="ChatGPT"),items.Any(i=>i.Name=="ChatGPT" && Catalog.Running(i).Any()),
                items.Any(i=>i.Name=="Microsoft Edge"),items.Any(i=>i.Name=="PowerShell 7"));
            foreach (var row in state.Entries)
                Console.WriteLine("ENTRY  protocol={0} local={1} listening={2} knownCore={3} configured={4} from={5}",
                    row.Endpoint.Scheme,row.Endpoint.Local,row.Listening,Discovery.Clash(row.Owner),
                    row.ConfiguredPort,String.Join(",", row.Sources));
            var selected = state.Recommended;
            Console.WriteLine("LOCAL  recommended={0}  active={1}  sources={2}",
                selected!=null,selected!=null && selected.Listening,selected==null ? 0 : selected.Sources.Count);
            if (check && selected != null && selected.Endpoint.Local && Discovery.Clash(selected.Owner))
            {
                if (items.Any(i=>i.Name=="ChatGPT" && Catalog.Running(i).Any()))
                {
                    var configured = Launcher.Prepare(items.First(a=>a.Name=="ChatGPT"),selected.Endpoint);
                    Assert(configured.Arguments.Contains("--proxy-server="+selected.Endpoint.Url),"识别 ChatGPT 并生成预期启动配置，未启动该应用");
                }
                var reply = Probe.Check(selected.Endpoint);
                Console.WriteLine("LOOPBACK  " + reply.Message);
                if (forward)
                {
                    foreach (string website in new[]{"github.com","chatgpt.com"})
                    {
                        var forwarded = ForwardCheck.Check(selected.Endpoint,website);
                        Console.WriteLine("REQUEST " + website + "  " + forwarded.Message);
                    }
                }
            }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            try
            {
                if (args.Length > 0 && (args[0]=="--local" || args[0]=="--local-probe" || args[0]=="--check-sites"))
                {
                    ReadLocal(args[0]!="--local",args[0]=="--check-sites");
                    return 0;
                }
                Demo();
                if (args.Length==1 && args[0]=="--forms") Forms();
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace ProxyDock
{
    internal partial class Dashboard
    {
        sealed class Form
        {
            public Window Window;
            public StackPanel Fields;
            public TextBlock Error;
            public Button Submit;
            public StackPanel Actions;
            public void Title(string text)
            {
                var label = Text(text,13,"29435A",true);
                label.Margin = Space(0,18,0,7);
                Fields.Children.Add(label);
            }
            public void Note(string text)
            {
                var note = Paragraph(text,12);
                note.Margin = Space(0,7,0,0);
                Fields.Children.Add(note);
            }
            public void SetError(string text)
            {
                Error.Text = text;
                Error.Visibility = Visibility.Visible;
            }
        }

        Form Dialog(string title, string detail, string commit)
        {
            var form = new Form();
            var root = new StackPanel { Margin = Space(25,21,25,22) };
            root.Children.Add(Text(title,21,"192F45",true));
            if (detail.Length > 0)
            {
                var subtitle = Paragraph(detail);
                subtitle.Margin = Space(0,7,0,0);
                root.Children.Add(subtitle);
            }
            form.Fields = new StackPanel();
            root.Children.Add(form.Fields);
            form.Error = Paragraph("",12,"9F451B");
            form.Error.Visibility = Visibility.Collapsed;
            form.Error.Margin = Space(0,14,0,0);
            root.Children.Add(form.Error);
            form.Actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = Space(0,24,0,0) };
            var cancel = ActionButton("取消","Button",null);
            cancel.IsCancel = true;
            cancel.MinWidth = 76;
            form.Actions.Children.Add(cancel);
            form.Submit = ActionButton(commit,"Primary",null);
            form.Submit.IsDefault = true;
            form.Submit.Margin = Space(10,0,0,0);
            form.Submit.MinWidth = 92;
            form.Actions.Children.Add(form.Submit);
            root.Children.Add(form.Actions);
            form.Window = new Window {
                Icon = window.Icon, Title = title + "   ·   ProxyDock", Width = 494, SizeToContent = SizeToContent.Height,
                MaxHeight = Math.Max(360, SystemParameters.WorkArea.Height - 42),
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = window.IsLoaded ? window : null, ResizeMode = ResizeMode.NoResize,
                Background = Brushes.White, Foreground = window.Foreground, FontFamily = window.FontFamily, FontSize = 13,
                ShowInTaskbar = false, UseLayoutRounding = true, Opacity = window.Opacity, ShowActivated = window.Opacity > 0,
                Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
            };
            TextOptions.SetTextFormattingMode(form.Window,TextFormattingMode.Display);
            return form;
        }

        void CommitOnClick(Form f, Action commit)
        {
            f.Submit.Click += delegate
            {
                try { commit(); f.Window.DialogResult = true; }
                catch (Exception ex) { f.SetError(Explain(ex)); }
            };
        }

        TextBox Field(string value, int limit)
        {
            return new TextBox { Style = (Style)window.FindResource("Field"), Text = value, MaxLength = limit,
                HorizontalContentAlignment = HorizontalAlignment.Left };
        }

        static RadioButton Choice(string label, string hint, string group, bool selected)
        {
            var content = new StackPanel { Margin = Space(6,-2,0,0) };
            content.Children.Add(Text(label,13,"253D53",true));
            if (!String.IsNullOrEmpty(hint))
            {
                var detail = Paragraph(hint,12);
                detail.Margin = Space(0,4,0,0);
                content.Children.Add(detail);
            }
            var row = new RadioButton { GroupName = group, Content = content, IsChecked = selected,
                Cursor = Cursors.Hand, Margin = Space(3,9,0,6), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            System.Windows.Automation.AutomationProperties.SetName(row, label);
            return row;
        }

        void Assign(AppItem original, bool fresh, bool shortcut)
        {
            if (snapshot == null) return;
            var app = original.Copy();
            var f = Dialog("为 " + app.Name + " 分配代理", "保存后从 ProxyDock 或它的快捷方式启动。原图标和运行中的进程保持不变。",
                shortcut ? "保存并创建快捷方式" : "保存分配");
            var location = Paragraph(app.Path,12);
            location.Margin = Space(0,7,0,0);
            location.ToolTip = app.Path;
            f.Fields.Children.Add(location);
            f.Title("代理入口");
            var choice = new ComboBox { MinHeight = 38, Padding = Space(10,6,9,6), VerticalContentAlignment = VerticalAlignment.Center,
                Background = Brushes.White, BorderBrush = Ink("D6E2EA"), MaxDropDownHeight = 260 };
            Action<string,string> add = (route,text) =>
            {
                var item = new ComboBoxItem { Tag = route, Content = Text(text,13), ToolTip = text, Padding = Space(8,7,10,7) };
                choice.Items.Add(item);
                if (app.Route == route) choice.SelectedItem = item;
            };
            add(Routes.Auto, "自动跟随 Clash（推荐）");
            foreach (var entry in snapshot.Entries)
                add(entry.Endpoint.Url, entry.Name + "   ·   " + entry.Endpoint.Url);
            if (!Routes.Valid(app.Route)) throw new InvalidDataException("无法读取当前分配。");
            if (app.Route != Routes.Auto && app.Route != Routes.Inherit && choice.SelectedIndex < 0)
                add(app.Route,"上次指定   ·   " + app.Route);
            add(Routes.Inherit,"沿用原设置");
            f.Fields.Children.Add(choice);
            var hint = Paragraph("",12);
            hint.Margin = Space(0,6,0,0);
            f.Fields.Children.Add(hint);
            f.Title("传递方式");
            var browser = Choice("浏览器参数 + 环境变量","适合 Chrome、Edge 和支持此参数的 Electron 应用。","mode",app.Chromium);
            var environment = Choice("仅环境变量","适合命令行工具和部分桌面应用。软件可能忽略这些变量。","mode",!app.Chromium);
            f.Fields.Children.Add(browser);
            f.Fields.Children.Add(environment);
            Action preview = () =>
            {
                var selected = choice.SelectedItem as ComboBoxItem;
                if (selected == null) return;
                var route = (string)selected.Tag;
                browser.IsEnabled = environment.IsEnabled = route != Routes.Inherit;
                var resolved = snapshot.Resolve(route);
                hint.Text = route == Routes.Auto ?
                    "每次启动时重新查找。" + (resolved == null ? "当前没有可推荐的入口，将暂停启动。" : "当前为 " + resolved.Endpoint.Url) :
                    route == Routes.Inherit ? "不增加代理参数。应用仍可能使用系统或自身的代理。" :
                    "固定使用此地址，端口变化后需重新选择。" +
                     (resolved != null && !resolved.Endpoint.Local ? "请确认外部代理可信。" : "");
            };
            choice.SelectionChanged += (s,e) => preview();
            preview();
            if (Catalog.ProcessName(app).Equals("ChatGPT", StringComparison.OrdinalIgnoreCase))
                f.Note("ChatGPT 的远程控制、后台服务可能另行联网。此选项不能保证 Mac 的安全连接成功。");
            CommitOnClick(f, () =>
            {
                app.Chromium = browser.IsChecked == true;
                app.Route = (string)((ComboBoxItem)choice.SelectedItem).Tag;
                var changed = settings.Copy();
                changed.Apps.RemoveAll(a => IdMatch(a,app));
                changed.Apps.Insert(0,app);
                Save(changed);
            });
            if (f.Window.ShowDialog() == true)
            {
                if (fresh) { Get<TextBox>("Search").Clear(); Get<ScrollViewer>("AppScroll").ScrollToTop(); }
                Status("已保存  ·  " + app.Name + "  ·  下次从这里或专属快捷方式启动时生效。",false);
                if (shortcut) MakeShortcut(app);
            }
        }

        void PickApplication(Entry entry)
        {
            if (snapshot == null) return;
            string route = entry == null ? null : entry.Endpoint.Url;
            var form = Dialog("选择应用",entry == null ? "选择常用应用或运行中的窗口，也可以浏览本机 .exe 文件。这里只保存下次启动的分配。" :
                "将选中应用固定到 " + route + "。下一步可改为自动跟随 Clash。","下一步");
            var common = Catalog.Combine(settings.Apps, installed);
            var list = new ListBox { Height = 230, BorderBrush = Ink("DAE3ED"), Margin = Space(0,8,0,0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            var tabs = new StackPanel { Orientation=Orientation.Horizontal, Margin=Space(0,15,0,6) };
            var favorites = ActionButton("常用应用","Button",null);
            var running = ActionButton("运行中的窗口","Button",null);
            running.Margin = Space(8,0,0,0);
            tabs.Children.Add(favorites);
            tabs.Children.Add(running);
            form.Fields.Children.Add(tabs);
            var search = Field("",64);
            search.ToolTip = "输入应用名称筛选";
            var line = Columns(66,-1);
            Place(line,Text("搜索应用",12),0);
            Place(line,search,1);
            form.Fields.Children.Add(line);
            form.Fields.Children.Add(list);
            form.Note("运行中的应用仅列出能读取本地文件位置的窗口。不会读取窗口内容，也不会结束进程。");
            bool browse = false;
            var chooseFile = ActionButton("浏览 .exe…","Button",()=>{ browse = true; form.Window.DialogResult=true; });
            chooseFile.Margin = Space(0,0,10,0);
            form.Actions.Children.Insert(0,chooseFile);
            bool showRunning = false;
            List<AppItem> open = null;
            Action show = () => {
                list.Items.Clear();
                favorites.Background = Ink(showRunning ? "FFFFFF" : "E3F4F0");
                running.Background = Ink(!showRunning ? "FFFFFF" : "E3F4F0");
                var rows = showRunning ? open : common;
                foreach (var app in rows.Where(a=>a.Name.IndexOf(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0))
                {
                    var label = new StackPanel();
                    label.Children.Add(Text(app.Name,13,"203448",true));
                    var location = Text(app.Path,11.5,"62758C");
                    location.Margin = Space(0,3,0,0);
                    label.Children.Add(location);
                    list.Items.Add(new ListBoxItem { Content = label, Padding=Space(9,7,9,7), Tag=app, ToolTip=app.Path });
                }
                if (list.Items.Count == 0) list.Items.Add(new ListBoxItem { Content="未找到匹配的应用，请浏览本地文件。",IsEnabled=false });
                else list.SelectedIndex = 0;
                form.Submit.IsEnabled = list.SelectedIndex >= 0;
            };
            favorites.Click += (s,e) => { showRunning=false; show(); };
            running.Click += (s,e) => Guard(()=> {
                open = Catalog.OpenApps(common);
                showRunning = true;
                show();
            });
            search.TextChanged += (s,e) => show();
            list.SelectionChanged += (s,e) => form.Submit.IsEnabled = list.SelectedIndex >= 0;
            show();
            CommitOnClick(form,()=>{});
            if (form.Window.ShowDialog()!=true) return;
            if (browse) { AddApplication(route); return; }
            var selected = list.SelectedItem as ListBoxItem;
            if (selected == null || selected.Tag == null) return;
            var chosen = ((AppItem)selected.Tag).Copy();
            if (route != null) chosen.Route = route;
            Assign(chosen,true,false);
        }

        void AddApplication(string route)
        {
            var dialog = new OpenFileDialog {
                Title = "选择你信任的本地应用", Filter = "Windows 应用程序 (*.exe)|*.exe", CheckFileExists = true,
                CheckPathExists = true, Multiselect = false, DereferenceLinks = false,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
            };
            if (dialog.ShowDialog(window) != true) return;
            string path = dialog.FileName;
            if (!AppItem.SafePath(path) || String.Equals(path, System.Reflection.Assembly.GetExecutingAssembly().Location,
                StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("请选择其他受信任的本地 .exe 文件。");
            string name = Path.GetFileNameWithoutExtension(path);
            if (name.Length > 48) name = name.Substring(0,48);
            var app = settings.Apps.Concat(installed).FirstOrDefault(a => String.Equals(a.Path,path,StringComparison.OrdinalIgnoreCase))
                ?? AppItem.Create(name,path,Catalog.KnownChromium(path));
            app = app.Copy();
            if (route != null) app.Route=route;
            Assign(app,true,false);
        }

        void EditProxy(ManualItem original)
        {
            var f = Dialog(original == null ? "添加代理入口" : "编辑代理入口",
                "填写代理软件显示的监听地址。支持 HTTP、HTTPS 与 SOCKS5。", "保存入口");
            f.Title("名称");
            var name = Field(original == null ? "" : original.Label,48);
            f.Fields.Children.Add(name);
            if (original == null && snapshot != null)
            {
                var hints = Discovery.Suggestions(snapshot.Rows, Ports.Owner);
                if (hints.Count > 0)
                {
                    var optional = new Expander { Header = "查看本机代理软件的监听端口（" + hints.Count + "）",
                        Margin = Space(0,15,0,0), Foreground = Ink("13796D") };
                    var content = new StackPanel { Margin = Space(8,5,8,0) };
                    content.Children.Add(Paragraph("这些端口可能包含管理接口。请与软件中的代理端口核对，再在下方填写协议和地址。",12,"925219"));
                    var available = new ListBox { ItemsSource = hints, MaxHeight = 98, Margin = Space(0,7,0,0),
                        FontFamily = new FontFamily("Consolas"), BorderBrush = Ink("D3DDE6") };
                    content.Children.Add(available);
                    optional.Content = content;
                    f.Fields.Children.Add(optional);
                }
            }
            f.Title("代理地址");
            var address = Field(original == null ? "" : original.Url,330);
            address.FontFamily = new FontFamily("Consolas");
            address.FontSize = 14;
            f.Fields.Children.Add(address);
            f.Note("例如 http://127.0.0.1:7890  或  socks5://127.0.0.1:1080");
            f.Note("不填写账号、密码、订阅或节点链接。外部代理可接触你的连接信息，请只使用可信入口。");
            int used = original == null ? 0 : settings.Apps.Count(a => a.Route == original.Url);
            if (used != 0) f.Note("有 " + used + " 个应用固定使用此地址。修改地址会同时更新这些分配。");
            f.Window.Loaded += (s,e) => name.Focus();
            CommitOnClick(f, () =>
            {
                var endpoint = Endpoint.Parse(address.Text);
                if (endpoint == null) throw new InvalidOperationException("请输入协议、主机和端口。不要包含凭据、参数或路径。");
                if (!Settings.GoodLabel(name.Text.Trim())) throw new InvalidOperationException("请为入口填写 1 至 48 个字符的名称。");
                var changed = settings.Copy();
                if (original != null)
                {
                    changed.Manual.RemoveAll(item => item.Url == original.Url);
                    foreach (var app in changed.Apps.Where(a => a.Route == original.Url)) app.Route = endpoint.Url;
                }
                if (changed.Manual.Any(m => m.Url == endpoint.Url)) throw new InvalidOperationException("此地址已手动添加，可在左侧选中后编辑。");
                changed.Manual.Add(new ManualItem { Label = name.Text.Trim(), Url = endpoint.Url });
                Save(changed);
                selectedUrl = endpoint.Url;
                Status("已保存入口  ·  " + endpoint.Url + "  ·  在右侧为应用选择它。", false);
            });
            f.Window.ShowDialog();
        }

        bool Ask(string title, string message, string button)
        {
            var f = Dialog(title,message,button);
            f.Submit.IsDefault = false;
            CommitOnClick(f,()=>{});
            return f.Window.ShowDialog() == true;
        }

        void RemoveProxy(ManualItem original)
        {
            if (settings.Apps.Any(a => a.Route == original.Url))
                throw new InvalidOperationException("有应用固定使用该地址，请先更改它们的分配。");
            if (!Ask("移除手动记录", original.Label + " 将从手动列表移除。如果 Windows 或 Clash 仍在提供该入口，它会继续显示。","移除记录")) return;
            var changed = settings.Copy();
            changed.Manual.RemoveAll(item => item.Url == original.Url);
            Save(changed);
            Status("已移除手动记录。其他来源不受影响。", false);
        }

        void RemoveApp(AppItem app)
        {
            if (!Ask("移除已保存的分配", "仅删除 " + app.Name + " 的分配，不卸载应用。对应的桌面快捷方式将失效。自动发现的应用仍会出现在列表里。","移除分配")) return;
            var changed = settings.Copy();
            changed.Apps.RemoveAll(a => IdMatch(a,app));
            Save(changed);
            Status("已移除分配  ·  " + app.Name, false);
        }

        void ShowHelp()
        {
            var f = Dialog("使用 ProxyDock","日常开发选「启动并连接」。只给某个应用分配代理，可直接在应用列表点击「启动」。","知道了");
            f.Title("01    Codex 与远程设备");
            f.Note("先开 Clash Verge。加速器可以保持运行，等游戏或重要通话结束，再点「启动并连接」。已有 ChatGPT 会沿用原进程。未启动时，会为商店版桌面及其子进程指定当前代理。");
            f.Note("快速入口会自动检查并申请临时路由。核实 Windows 提示中的程序后由你确认。检测到对局会跳过，取消授权也不会更改路由。要改时长或关闭握手观测，请先用右上角「远程增强」手动检查。");
            f.Note("英雄联盟对局或训练场、Apex 对局进程即使切到后台也会触发保护。仅运行大厅或 UU 可以检查。其他游戏请先退出全屏与对局。跳过后不会定时弹窗，结束游戏后重新打开即可。");
            f.Note("首页分别显示桌面和后台连到推荐入口的 TCP 数量、远程增强状态、近期握手。请在 ChatGPT 选择目标设备，再执行一次新任务确认。");
            f.Title("02    持续运行与退出");
            f.Note("持续运行时，面板 × 收起，主窗口 × 最小化。要退出先选「查看连接 → 立即停止」，确认「已恢复」再关闭。限时模式关窗仍然停止。退出 ChatGPT 或基础网络改变时可能提前停止。");
            f.Title("03    确认代理入口");
            f.Note("自动发现已支持的 Windows 手动代理、环境变量和 Clash 配置。系统代理开关和本机端口相互独立。只有内核正监听的本机 HTTP 入口才可能被推荐。");
            f.Note("手动添加其他地址时，请使用代理端口。PAC、订阅链接、管理端口和游戏加速器均不作为代理入口。");
            f.Title("04    为应用分配");
            f.Note("点击应用旁的代理选项，可以自动跟随 Clash，也可固定地址或沿用原设置。点击「•••」创建专属桌面快捷方式。更换地址后继续使用这个快捷方式即可。");
            f.Title("05    从这里重新启动");
            f.Note("单实例应用需手动完全退出，关闭窗口后有时仍会留在托盘。已打开的应用不受影响。UU 和游戏继续从原入口打开。");
            f.Title("06    如何判断是否生效");
            f.Note("「监听中」只证明端口被占用。「连接测试」可选本地协议检查或向指定站点发送一次 HTTPS 请求，后者仅在确认后发起。「已连代理」只统计同名进程当前连到该地址的 TCP 连接，短连接可能错过。");
            f.Note("应用可能忽略代理设置或自行联网。独立服务、远程控制和 UDP 仍需分别验证。");
            f.Note("自动换址只给已验证的 chatgpt.com 地址补临时路由。共用这些地址的应用可能受影响。遇到其他加速器的重叠路由，程序会拒绝接管或停止并核对恢复。");
            f.Title("隐私与还原");
            f.Note("配置保存在 %LOCALAPPDATA%\\ProxyDock\\settings.json。普通分配不改系统代理、节点、DNS、路由和开机启动。退出目标应用，再用原图标打开即可恢复原启动方式。");
            f.Actions.Children[0].Visibility = Visibility.Collapsed;
            CommitOnClick(f,()=>{});
            f.Window.ShowDialog();
        }
    }
}

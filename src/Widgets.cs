using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WPath = System.Windows.Shapes.Path;

namespace ProxyDock
{
    internal partial class Dashboard
    {
        static readonly Dictionary<string, Brush> Palette = new Dictionary<string, Brush>();
        static Brush Ink(string hex)
        {
            Brush value;
            if (!Palette.TryGetValue(hex, out value))
            {
                value = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + hex));
                value.Freeze();
                Palette.Add(hex, value);
            }
            return value;
        }
        static Thickness Space(double l, double t, double r, double b) { return new Thickness(l,t,r,b); }

        static TextBlock Text(string value, double size = 13, string color = "25384E", bool bold = false)
        {
            return new TextBlock { Text = value ?? "", Foreground = Ink(color), FontSize = size,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        }
        static TextBlock Paragraph(string value, double size = 13, string color = "5F7287")
        {
            var t = Text(value, size, color);
            t.TextWrapping = TextWrapping.Wrap;
            t.TextTrimming = TextTrimming.None;
            t.LineHeight = size + 8;
            return t;
        }
        static Grid Columns(params double[] widths)
        {
            var result = new Grid();
            foreach (var width in widths)
                result.ColumnDefinitions.Add(new ColumnDefinition {
                    Width = width == 0 ? GridLength.Auto : (width < 0 ? new GridLength(-width, GridUnitType.Star) : new GridLength(width))
                });
            return result;
        }

        static void Place(Grid grid, UIElement item, int column)
        {
            Grid.SetColumn(item, column);
            grid.Children.Add(item);
        }

        static Border Tile(UIElement child, string color, double radius = 8)
        {
            return new Border { Background = Ink(color), Child = child, CornerRadius = new CornerRadius(radius) };
        }
        static Border Tag(string label, string background, string foreground)
        {
            var badge = Tile(Text(label, 11, foreground, true), background, 5);
            badge.Padding = Space(7,3,7,3);
            badge.VerticalAlignment = VerticalAlignment.Center;
            return badge;
        }
        static WPath Stroke(string data, double size, string color, double weight = 1.5)
        {
            return new WPath { Data = Geometry.Parse(data), Margin = new Thickness(0), Width = size, Height = size,
                Stretch = Stretch.Uniform, Stroke = Ink(color), StrokeThickness = weight, StrokeLineJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        }

        Button ActionButton(object label, string style, Action handler)
        {
            var b = new Button { Content = label, Style = (Style)window.FindResource(style),
                VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (handler != null) b.Click += (sender, args) => Guard(handler);
            return b;
        }

        static void RaiseMenu(Button button, params Tuple<string,Action>[] actions)
        {
            var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                Padding = new Thickness(4), FontSize = 13 };
            foreach (var item in actions)
            {
                var option = new MenuItem { Header = item.Item1, Padding = Space(7,7,16,7) };
                option.Click += (s, e) => item.Item2();
                menu.Items.Add(option);
            }
            menu.IsOpen = true;
        }

        Tuple<string,Action> Option(string title, Action action)
        {
            return Tuple.Create<string,Action>(title, () => Guard(action));
        }

        readonly Dictionary<string, ImageSource> iconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        UIElement AppIcon(AppItem app)
        {
            ImageSource source;
            if (!iconCache.TryGetValue(app.Path, out source) && !sample)
            {
                try
                {
                    if (File.Exists(app.Path))
                    {
                        using (var extracted = System.Drawing.Icon.ExtractAssociatedIcon(app.Path))
                        {
                            if (extracted != null)
                            {
                                source = Imaging.CreateBitmapSourceFromHIcon(extracted.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                                source.Freeze();
                            }
                        }
                    }
                }
                catch { }
                iconCache[app.Path] = source;
            }
            var badge = Text(app.Name.Substring(0,1).ToUpperInvariant(), 17, "29657E", true);
            badge.HorizontalAlignment = HorizontalAlignment.Center;
            UIElement item = source == null ? (UIElement)badge :
                new Image { Source = source, Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
            if (source != null) RenderOptions.SetBitmapScalingMode(item, BitmapScalingMode.HighQuality);
            var icon = Tile(item, "F0F5FA", 10);
            icon.Width = icon.Height = 37;
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            return icon;
        }

        UIElement Empty(string title, string description, string action, Action clicked)
        {
            var panel = new StackPanel { Margin = Space(11,5,11,5) };
            var icon = Tile(Stroke("M2,4 L18,4 L18,10 L2,10 Z M2,14 L18,14 L18,20 L2,20 Z M6,7 L7,7 M6,17 L7,17", 19,"278678"),"E9F6F3",11);
            icon.Width = icon.Height = 34;
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Children.Add(icon);
            var first = Text(title, 15, "30475A", true);
            first.HorizontalAlignment = HorizontalAlignment.Center;
            first.Margin = Space(0,6,0,4);
            panel.Children.Add(first);
            var body = Paragraph(description,12);
            body.TextAlignment = TextAlignment.Center;
            body.MaxWidth = 270;
            panel.Children.Add(body);
            if (action != null)
            {
                var btn = ActionButton(action,"Button",clicked);
                btn.HorizontalAlignment = HorizontalAlignment.Center;
                btn.Margin = Space(0,7,0,1);
                panel.Children.Add(btn);
            }
            return panel;
        }

        UIElement EntryRow(Entry entry)
        {
            bool selected = selectedUrl == entry.Endpoint.Url;
            bool best = snapshot.Recommended == entry;
            var ep = entry.Endpoint;
            string label = ep.Local ? (snapshot.PortsUnavailable ? "未核实" : entry.Listening ? "监听中" : "未监听") : "外部地址";
            string fg = entry.Listening ? "087469" : ep.Local ? "955918" : "576E87";
            string bg = entry.Listening ? "DDF5ED" : ep.Local ? "FFF0D9" : "EAF0F7";
            var holder = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var line = Columns(-1,0);
            var title = new DockPanel();
            if (best)
            {
                var tag = Text("推荐",11,"137C70",true);
                DockPanel.SetDock(tag, Dock.Right);
                tag.Margin = Space(9,0,10,0);
                title.Children.Add(tag);
            }
            var name = Text(entry.Name, 15, "16334A", true);
            title.Children.Add(name);
            Place(line, title, 0);
            Place(line, Tag(label,bg,fg), 1);
            holder.Children.Add(line);
            var address = Text(ep.Url, 14, "27445A");
            address.FontFamily = new FontFamily("Consolas");
            address.Margin = Space(0,8,0,5);
            holder.Children.Add(address);
            var source = String.Join("  ·  ",entry.Sources);
            holder.Children.Add(Text(source, 12, "64798B"));
            var body = ActionButton(holder,"Button",()=> { selectedUrl = ep.Url; DrawEntries(); });
            body.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            body.Foreground = Ink("1A3544");
            body.FontWeight = FontWeights.Normal;
            body.Background = Ink(selected ? "F0FBF8" : "FFFFFF");
            body.BorderBrush = Ink(selected ? "149483" : "E0E7EF");
            body.Padding = Space(14,12,14,13);
            body.Margin = Space(1,0,1,10);
            body.ToolTip = entry.Name + "   " + ep.Url + "\n" + source;
            System.Windows.Automation.AutomationProperties.SetName(body, entry.Name + " " + ep.Url + " " + label);
            return body;
        }

        UIElement AppRow(AppItem app, bool saved)
        {
            var ep = snapshot.Resolve(app.Route);
            bool inherit = app.Route == Routes.Inherit;
            bool auto = app.Route == Routes.Auto;
            bool waiting = !inherit && (ep == null || ep.Endpoint.Local && !ep.Listening || !Launcher.MatchesOwner(ep));
            var grid = Columns(47,-1.16,-1,84,34);
            grid.MinHeight = 75;
            Place(grid, AppIcon(app), 0);
            var identity = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = Space(0,0,7,0) };
            var title = Text(app.Name,14,"1A3047",true);
            title.ToolTip = app.Path;
            identity.Children.Add(title);
            string current = !sample ? Catalog.Observation(app, snapshot) :
                app.Name=="ChatGPT" && snapshot.Codex!=null && snapshot.Codex.Running ?
                    "已连代理 · "+snapshot.Codex.App : "未运行";
            string mode = app.Chromium ? "浏览器参数 + 环境变量" : "环境变量";
            var status = Text((saved ? "已保存" : "未保存") + "  ·  " + current, 11.5,
                current.StartsWith("已连") ? "097566" : "677B91");
            status.Margin = Space(0,5,0,0);
            status.ToolTip = current + "  ·  " + mode + "\n同名进程的 TCP 快照，未看到连接不能证明直连。";
            identity.Children.Add(status);
            Place(grid, identity, 1);
            var box = Columns(-1,15);
            var route = new StackPanel { Margin = Space(0,0,4,0), VerticalAlignment = VerticalAlignment.Center };
            string routeName = auto ? "自动跟随 Clash" : inherit ? "沿用原设置" : ep != null ? ep.Name : "固定代理";
            string detail = inherit ? "不附加参数" :
                (ep == null ? "等待 Clash 启动" : ep.Endpoint.Authority);
            route.Children.Add(Text(routeName,12.5,waiting ? "955819" : inherit ? "65788D" : "106F64",true));
            var sub = Text(detail,11.5,"62788B");
            if (!inherit && ep != null) sub.FontFamily = new FontFamily("Consolas");
            sub.Margin = Space(0,3,0,0);
            route.Children.Add(sub);
            Place(box,route,0);
            Place(box,Stroke("M1,1 L6,6 L11,1",11,"557384",1.6),1);
            var assign = ActionButton(box,"Button",()=>Assign(app,false,false));
            assign.FontWeight = FontWeights.Normal;
            assign.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            assign.Padding = Space(10,7,7,7);
            assign.Background = Ink("F9FBFD");
            assign.BorderBrush = Ink("E0E7EE");
            assign.ToolTip = "分配代理  ·  " + mode + "\n" + (ep == null ? detail : ep.Endpoint.Url);
            System.Windows.Automation.AutomationProperties.SetName(assign,"分配 " + app.Name);
            Place(grid,assign,2);
            var start = ActionButton("启动", saved && !waiting ? "Primary" : "Button", ()=>StartApp(app));
            start.Margin=Space(12,0,5,0);
            start.Padding=Space(9,0,9,0);
            start.IsEnabled = !waiting && !busy;
            start.ToolTip = waiting ? "请先检查代理入口，或点击这一行的代理选项更换地址。" : "使用当前选择启动 " + app.Name;
            ToolTipService.SetShowOnDisabled(start,true);
            System.Windows.Automation.AutomationProperties.SetName(start, "启动 " + app.Name);
            Place(grid,start,3);
            var more = ActionButton("•••","Ghost",null);
            more.Padding = new Thickness(3);
            more.ToolTip = "分配、创建快捷方式或移除记录";
            more.Click += delegate
            {
                var items = new List<Tuple<string,Action>>();
                items.Add(Option("分配与启动方式", () => Assign(app,false,false)));
                items.Add(Option("创建桌面快捷方式", () => {
                    if (saved) MakeShortcut(app); else Assign(app,false,true);
                }));
                if (saved) items.Add(Option("移除已保存的分配", () => RemoveApp(app)));
                RaiseMenu(more, items.ToArray());
            };
            System.Windows.Automation.AutomationProperties.SetName(more,app.Name + " 的更多选项");
            Place(grid,more,4);
            return new Border { BorderBrush = Ink("E8EDF3"), BorderThickness = Space(0,0,0,1), Child = grid };
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace ProxyDock
{
    internal static class Catalog
    {
        static string Dir(Environment.SpecialFolder folder, string suffix)
        {
            var root = Environment.GetFolderPath(folder);
            return root.Length == 0 ? "" : Path.Combine(root, suffix);
        }

        static void Offer(List<AppItem> apps, string name, bool browser, params string[] paths)
        {
            string file = paths.FirstOrDefault(p => AppItem.SafePath(p) && File.Exists(p));
            if (file != null && !apps.Any(a => String.Equals(a.Path, file, StringComparison.OrdinalIgnoreCase)))
                apps.Add(AppItem.Create(name, file, browser));
        }

        public static List<AppItem> Installed()
        {
            var apps = new List<AppItem>();
            var local = Environment.SpecialFolder.LocalApplicationData;
            var pf = Environment.SpecialFolder.ProgramFiles;
            var pf86 = Environment.SpecialFolder.ProgramFilesX86;
            Offer(apps, "ChatGPT", true,
                Dir(local, @"Microsoft\WindowsApps\OpenAI.Codex_2p2nqsd0c76g0\chatgpt-desktop.exe"),
                Dir(local, @"Microsoft\WindowsApps\chatgpt-desktop.exe"),
                Dir(local, @"Programs\ChatGPT\ChatGPT.exe"));
            Offer(apps, "Google Chrome", true, Dir(pf, @"Google\Chrome\Application\chrome.exe"),
                Dir(pf86, @"Google\Chrome\Application\chrome.exe"), Dir(local, @"Google\Chrome\Application\chrome.exe"));
            Offer(apps, "Microsoft Edge", true, Dir(pf86, @"Microsoft\Edge\Application\msedge.exe"),
                Dir(pf, @"Microsoft\Edge\Application\msedge.exe"));
            Offer(apps, "Visual Studio Code", true, Dir(local, @"Programs\Microsoft VS Code\Code.exe"),
                Dir(pf, @"Microsoft VS Code\Code.exe"));
            Offer(apps, "Cursor", true, Dir(local, @"Programs\cursor\Cursor.exe"), Dir(pf, @"Cursor\Cursor.exe"));
            Offer(apps, "PowerShell 7", false, Dir(pf, @"PowerShell\7\pwsh.exe"),
                Dir(local, @"Microsoft\WindowsApps\Microsoft.PowerShell_8wekyb3d8bbwe\pwsh.exe"),
                Dir(local, @"Microsoft\WindowsApps\pwsh.exe"));
            Offer(apps, "Git Bash", false, Dir(pf, @"Git\git-bash.exe"));
            Offer(apps, "Windows PowerShell", false,
                Dir(Environment.SpecialFolder.System, @"WindowsPowerShell\v1.0\powershell.exe"));
            return apps;
        }

        public static List<AppItem> Combine(IEnumerable<AppItem> first, IEnumerable<AppItem> second)
        {
            return first.Concat(second).GroupBy(a => a.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        }

        public static List<AppItem> OpenApps(List<AppItem> known)
        {
            var result = new List<AppItem>();
            string me = Assembly.GetExecutingAssembly().Location;
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    try
                    {
                        if (p.MainWindowHandle == IntPtr.Zero) continue;
                        var name = p.ProcessName;
                        if (name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("explorer",StringComparison.OrdinalIgnoreCase)) continue;
                        var fullName = p.MainModule.FileName;
                        if (!AppItem.SafePath(fullName) || !File.Exists(fullName) ||
                            String.Equals(me,fullName,StringComparison.OrdinalIgnoreCase)) continue;
                        var match = known.FirstOrDefault(a => String.Equals(a.Path,fullName,StringComparison.OrdinalIgnoreCase));
                        // 商店程序只使用已经发现的正式启动别名，不保存随版本变化的安装目录。
                        if (fullName.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            match = known.FirstOrDefault(a=>ProcessName(a).Equals(name,StringComparison.OrdinalIgnoreCase) &&
                                a.Path.IndexOf(@"\Microsoft\WindowsApps\",StringComparison.OrdinalIgnoreCase)>=0);
                            if (match == null) continue;
                        }
                        if (!Settings.GoodLabel(name)) continue;
                        result.Add(match ?? AppItem.Create(name,fullName,KnownChromium(fullName)));
                    }
                    catch (Exception) { } // 已退出或受系统保护的程序不作为可启动项。
                }
            }
            return Combine(new AppItem[0],result).OrderBy(a=>a.Name).ToList();
        }

        public static string ProcessName(AppItem app)
        {
            string file = Path.GetFileNameWithoutExtension(app.Path);
            return file.Equals("chatgpt-desktop", StringComparison.OrdinalIgnoreCase) ? "ChatGPT" : file;
        }

        public static bool KnownChromium(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            return new[] { "chatgpt-desktop", "ChatGPT", "chrome", "msedge", "brave", "Code", "Cursor",
                "vivaldi", "chromium", "opera" }.Contains(name, StringComparer.OrdinalIgnoreCase);
        }

        public static List<int> Running(AppItem app)
        {
            var ids = new List<int>();
            try
            {
                foreach (var p in Process.GetProcessesByName(ProcessName(app)))
                    using (p) { ids.Add(p.Id); }
            }
            catch { }
            return ids;
        }

        public static string Observation(AppItem app, Snapshot s)
        {
            var ids = Running(app);
            if (ids.Count == 0) return "未运行";
            var target = s.Resolve(app.Route);
            if (target == null || s.PortsUnavailable) return "运行中";
            var count = s.Rows.Count(r => !r.Listen && ids.Contains(r.Pid) && r.Targets(target.Endpoint));
            return count > 0 ? "已连代理 · " + count : "运行中 · 未见连接";
        }
    }

    internal static class Launcher
    {
        public static ProcessStartInfo Prepare(AppItem app, Endpoint ep)
        {
            if (!AppItem.SafePath(app.Path) || !File.Exists(app.Path)) throw new InvalidOperationException(
                "未找到本地应用。请移除旧记录后重新选择 .exe 文件。");
            if (!Routes.Valid(app.Route) || (app.Route != Routes.Inherit && ep == null) ||
                (app.Route == Routes.Inherit && ep != null) ||
                (app.Route != Routes.Auto && app.Route != Routes.Inherit && app.Route != ep.Url))
                throw new InvalidOperationException("找不到匹配的代理入口，已停止启动。");
            var start = new ProcessStartInfo {
                UseShellExecute = false, FileName = app.Path,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };
            if (ep == null) return start;
            // 不写用户或系统环境，已有进程与从其他入口启动的程序均不受影响。
            var environment = start.EnvironmentVariables;
            environment["HTTP_PROXY"] = ep.Url;
            environment["HTTPS_PROXY"] = ep.Url;
            environment["ALL_PROXY"] = ep.Url;
            environment["NO_PROXY"] = "localhost,127.0.0.1,::1,[::1],.localhost";
            if (ep.Scheme == "http" || ep.Scheme == "https") environment["NODE_USE_ENV_PROXY"] = "1";
            if (app.Chromium)
                start.Arguments = "--proxy-server=" + ep.Url + " --proxy-bypass-list=\"localhost;127.0.0.1;[::1]\"";
            return start;
        }

        internal static bool MatchesOwner(Entry entry)
        {
            return entry.Manual || !entry.Sources.Contains("Clash 配置") || Discovery.Clash(entry.Owner);
        }

        public static string Run(AppItem app, Snapshot snapshot)
        {
            if (String.Equals(app.Path, Assembly.GetExecutingAssembly().Location, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请在应用列表中选择另一个程序。");
            var entry = snapshot.Resolve(app.Route);
            if (app.Route == Routes.Auto && entry == null)
                throw new InvalidOperationException("没有可推荐的 Clash 入口。请先打开 Clash 或选择固定代理。");
            if (entry != null && entry.Endpoint.Local && !entry.Listening)
                throw new InvalidOperationException("此本机端口没有监听。请先启动代理软件，或核对地址。");
            if (entry != null && !MatchesOwner(entry))
                throw new InvalidOperationException("当前端口的进程与 Clash 配置不符。请核实并重新选择可信的入口。");
            if (app.Route != Routes.Inherit && (app.Chromium || Catalog.KnownChromium(app.Path)) && Catalog.Running(app).Count > 0)
                throw new InvalidOperationException(app.Name + " 已在运行。请先保存工作并从软件菜单或托盘完全退出，再从这里启动。不会强制关闭现有进程。");
            var info = Prepare(app, entry == null ? null : entry.Endpoint);
            using (var process = Process.Start(info))
            {
                if (process == null) throw new InvalidOperationException("系统没有返回启动信息。");
            }
            return "已发起启动  ·  " + app.Name + (entry == null ? "  ·  沿用原设置" : "  →  " + entry.Endpoint.Authority);
        }

        public static string Shortcut(AppItem app)
        {
            return WriteShortcut(app, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        }

        internal static string WriteShortcut(AppItem app, string desktop)
        {
            Guid id;
            if (!Guid.TryParseExact(app.Id, "N", out id)) throw new InvalidOperationException("请先保存分配。");
            string name = new string(app.Name.Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim(' ', '.');
            if (String.IsNullOrEmpty(name)) name = "应用";
            if (String.IsNullOrWhiteSpace(desktop)) throw new InvalidOperationException("找不到桌面。");
            string dest = Path.Combine(desktop, name + " - ProxyDock.lnk");
            for (int i = 2; File.Exists(dest) && i <= 100; i++)
                dest = Path.Combine(desktop, name + " - ProxyDock (" + i + ").lnk");
            if (File.Exists(dest) || Directory.Exists(dest)) throw new IOException("同名快捷方式过多。");
            string exe = Assembly.GetExecutingAssembly().Location;
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            dynamic link = null;
            try
            {
                link = shell.CreateShortcut(dest);
                link.TargetPath = exe;
                link.WorkingDirectory = Path.GetDirectoryName(exe);
                link.Arguments = "--launch " + id.ToString("N");
                link.IconLocation = exe + ",0";
                link.Description = "使用 ProxyDock 中保存的配置启动 " + app.Name;
                link.Save();
            }
            finally
            {
                if (link != null) Marshal.FinalReleaseComObject(link);
                Marshal.FinalReleaseComObject(shell);
            }
            if (!File.Exists(dest)) throw new IOException("桌面快捷方式创建失败。");
            return Path.GetFileName(dest);
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

[assembly: AssemblyTitle("ProxyDock")]
[assembly: AssemblyDescription("为 Windows 应用选择代理并按需启动")]
[assembly: AssemblyProduct("ProxyDock")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]

namespace ProxyDock
{
    internal static class Program
    {
        static int Launch(string id)
        {
            Guid key;
            if (!Guid.TryParseExact(id, "N", out key)) throw new InvalidOperationException("快捷方式参数无效。请在应用分配中重新创建。");
            var settings = new SettingsFile(SettingsFile.DefaultPath).Read();
            var item = settings.Apps.SingleOrDefault(a=>a.Id==key.ToString("N"));
            if (item == null) throw new InvalidOperationException("此快捷方式对应的分配已移除。请从 ProxyDock 重新创建。");
            Launcher.Run(item,Discovery.Find(settings));
            return 0;
        }

        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length>0 && args[0]=="--route-lease")return RouteBridge.Run(args);
            if (args.Length==1 && args[0]=="--remote-guard")
            {
                int result=RemoteGuard.Run(()=>new WindowsRemote(true),null);
                if(result==3) { try { Console.Out.WriteLine("PD-REJECTED"); Console.Out.Flush(); } catch { } }
                return result;
            }
            try
            {
                if (args.Length == 2 && args[0] == "--launch") return Launch(args[1]);
                if (args.Length != 0) throw new InvalidOperationException("请直接打开 ProxyDock，或使用它创建的应用快捷方式。");
                string scope = @"Local\ProxyDock-Desktop-1.3-" + WindowsIdentity.GetCurrent().User.Value;
                bool first;
                using (var gate = new Mutex(true, scope, out first))
                using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, scope + "-focus"))
                {
                    if (!first) { signal.Set(); return 0; }
                    var store = new SettingsFile(SettingsFile.DefaultPath);
                    var value = store.Read();
                    var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    var dashboard = new Dashboard(store,value,false);
                    var main = dashboard.Window;
                    var watcher = ThreadPool.RegisterWaitForSingleObject(signal,(state,timedOut) =>
                    {
                        if (main.Dispatcher.HasShutdownStarted) return;
                        main.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
                            main.Activate();
                        }));
                    }, null, Timeout.Infinite, false);
                    try { return application.Run(main); }
                    finally { watcher.Unregister(null); gate.ReleaseMutex(); }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(Dashboard.Explain(ex),"ProxyDock",MessageBoxButton.OK,MessageBoxImage.Information);
                return 1;
            }
        }
    }
}

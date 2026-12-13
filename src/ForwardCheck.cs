using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ProxyDock
{
    // 显式操作。目标是固定的公开 HTTPS 首页，只取状态，不使用用户的 curl 配置、Cookie 或登录信息。
    internal static class ForwardCheck
    {
        internal static readonly string[] Sites = { "chatgpt.com", "github.com", "www.microsoft.com" };

        internal static string Arguments(Endpoint ep, string host)
        {
            if (ep == null || !Sites.Contains(host)) throw new ArgumentException("请选择内置的测试站点。");
            string url = ep.Scheme == "socks5" ? "socks5h://" + ep.Authority : ep.Url;
            return "--disable --silent --head --proto =https --connect-timeout 5 --max-time 10 " +
                "--noproxy \"\" --proxy \"" + url + "\" --output NUL --write-out \"%{http_code}|%{time_total}\" " +
                "\"https://" + host + "/\"";
        }

        internal static Probe Parse(int code, string output)
        {
            if (code != 0)
            {
                string reason = "未收到可用响应";
                switch (code)
                {
                    case 5: case 6: reason = "域名解析失败"; break;
                    case 7: reason = "连接失败"; break;
                    case 28: reason = "连接超时"; break;
                    case 35: reason = "TLS 握手失败"; break;
                    case 60: case 77: reason = "证书验证失败"; break;
                    case 97: reason = "代理握手失败"; break;
                }
                return new Probe { Ok = false, Message = reason + "（curl " + code + "）" };
            }
            string[] parts = (output ?? "").Trim().Split('|');
            int status;
            double seconds;
            if (parts.Length != 2 || !Int32.TryParse(parts[0],out status) || status < 100 || status > 599 ||
                !Double.TryParse(parts[1],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out seconds) ||
                seconds < 0 || seconds > 60)
                return new Probe { Ok = false, Message = "未获取有效的 HTTPS 响应" };
            string tail = "收到站点响应";
            if (status == 401 || status == 403) tail = "站点拒绝访问";
            else if (status == 407) tail = "需要身份验证";
            else if (status >= 400) tail = "站点返回错误";
            else if (status >= 300) tail = "站点返回重定向";
            return new Probe {
                Ok = true, Message = "HTTP " + status + "  ·  " + Math.Round(seconds * 1000) + " ms  ·  " + tail
            };
        }

        internal static Probe Check(Endpoint ep, string host)
        {
            string binary = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"curl.exe");
            if (!File.Exists(binary)) return new Probe { Message = "未找到 Windows 自带的 curl.exe" };
            var info = new ProcessStartInfo {
                FileName = binary, Arguments = Arguments(ep, host),
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(binary),
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var key in new [] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY", "CURL_HOME", "CURL_CA_BUNDLE",
                "CURL_SSL_BACKEND", "SSL_CERT_DIR", "SSL_CERT_FILE", "SSLKEYLOGFILE", "QLOGDIR" })
                info.EnvironmentVariables.Remove(key);
            using (var child = Process.Start(info))
            {
                child.StandardInput.Close();
                Task<string> output = child.StandardOutput.ReadToEndAsync();
                Task<string> error = child.StandardError.ReadToEndAsync();
                if (!child.WaitForExit(14000))
                {
                    try { child.Kill(); child.WaitForExit(1500); }
                    catch { }
                    return Parse(28,"");
                }
                if (!Task.WaitAll(new Task[] {output, error}, 1500)) return Parse(28,"");
                return Parse(child.ExitCode, output.Result);
            }
        }
    }
}

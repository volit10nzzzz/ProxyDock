using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;

namespace ProxyDock
{
    internal static class Routes
    {
        public const string Auto = "auto";
        public const string Inherit = "inherit";
        public static bool Valid(string route)
        {
            if (route == Auto || route == Inherit) return true;
            var endpoint = Endpoint.Parse(route);
            return endpoint != null && endpoint.Url == route;
        }
    }

    // 严格限制可进入环境变量及启动参数的字符。只接受代理入口，不接受订阅、凭据和路径。
    internal sealed class Endpoint
    {
        public readonly string Scheme;
        public readonly string Host;
        public readonly int Port;
        public readonly string Url;
        public readonly bool Local;
        public string Authority { get { return Url.Substring(Scheme.Length + 3); } }

        Endpoint(string scheme, string host, int port, bool local)
        {
            Scheme = scheme;
            Host = host;
            Port = port;
            Local = local;
            Url = scheme + "://" + (host.Contains(":") ? "[" + host + "]" : host)
                + ":" + port.ToString(CultureInfo.InvariantCulture);
        }

        static readonly Regex Shape = new Regex(
            @"\A(?:(http|https|socks5)://)?(\[[0-9a-f:.]+\]|[a-z0-9.-]+):([0-9]{1,5})/?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static Endpoint Parse(string input)
        {
            if (String.IsNullOrEmpty(input) || input.Length > 330 || input.Any(Char.IsControl)) return null;
            var match = Shape.Match(input.Trim(' '));
            if (!match.Success) return null;
            string scheme = match.Groups[1].Value.ToLowerInvariant();
            if (scheme.Length == 0) scheme = "http";
            var host = match.Groups[2].Value.ToLowerInvariant();
            int port = Int32.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            if (port == 0 || port > 65535 || host.Length > 253) return null;
            bool local = host == "localhost";
            IPAddress ip;
            if (host.StartsWith("[", StringComparison.Ordinal))
            {
                if (!IPAddress.TryParse(host.Trim('[', ']'), out ip) || ip.AddressFamily != AddressFamily.InterNetworkV6 ||
                    ip.Equals(IPAddress.IPv6Any) || ip.IsIPv6Multicast || ip.IsIPv4MappedToIPv6 || ip.IsIPv6LinkLocal) return null;
                host = ip.ToString();
                local = IPAddress.IsLoopback(ip);
            }
            else if (IPAddress.TryParse(host, out ip))
            {
                if (ip.ToString() != host || ip.AddressFamily != AddressFamily.InterNetwork ||
                    ip.GetAddressBytes()[0] == 0 || ip.GetAddressBytes()[0] >= 224) return null;
                local = IPAddress.IsLoopback(ip);
            }
            else if (host.Split('.').Any(s => s.Length == 0 || s.Length > 63 || s[0] == '-' || s[s.Length - 1] == '-') ||
                     host.Split('.').Last().All(Char.IsDigit)) return null;
            return new Endpoint(scheme, host, port, local);
        }
    }

    internal sealed class Entry
    {
        public readonly Endpoint Endpoint;
        public string Label;
        public string Owner;
        public bool Listening;
        public bool Manual;
        public bool ConfiguredPort;
        public int Pid;
        public readonly List<string> Sources = new List<string>();
        public Entry(Endpoint endpoint) { Endpoint = endpoint; }
        public string Name
        {
            get
            {
                if (!String.IsNullOrEmpty(Label)) return Label;
                if (Discovery.Clash(Owner)) return "Clash";
                if (!String.IsNullOrEmpty(Owner)) return Owner;
                return Sources.FirstOrDefault() ?? "本地代理";
            }
        }
    }

    [DataContract]
    internal sealed class AppItem
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public string Name { get; set; }
        [DataMember] public string Path { get; set; }
        [DataMember] public string Route { get; set; }
        [DataMember] public bool Chromium { get; set; }
        public AppItem Copy() { return (AppItem)MemberwiseClone(); }

        public static AppItem Create(string name, string path, bool chromium)
        {
            return new AppItem { Id = Guid.NewGuid().ToString("N"), Name = name, Path = path,
                Route = Routes.Auto, Chromium = chromium };
        }

        public static bool SafePath(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || path.Length >= 260 ||
                !Regex.IsMatch(path, @"\A[A-Za-z]:\\") || path.Substring(2).Contains(":") ||
                path.IndexOfAny(System.IO.Path.GetInvalidPathChars()) >= 0 ||
                !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                if (path != System.IO.Path.GetFullPath(path)) return false;
                if (path.Substring(3).Split('\\').Any(s => s.Length == 0 ||
                    s.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 ||
                    s.EndsWith(".") || s.EndsWith(" "))) return false;
                var drive = new DriveInfo(System.IO.Path.GetPathRoot(path));
                return drive.DriveType == DriveType.Fixed || drive.DriveType == DriveType.Removable;
            }
            catch (Exception) { return false; }
        }
    }

    [DataContract]
    internal sealed class ManualItem
    {
        [DataMember] public string Label { get; set; }
        [DataMember] public string Url { get; set; }
    }

    [DataContract]
    internal sealed class Settings
    {
        [DataMember] public int Version = 1;
        [DataMember] public List<AppItem> Apps = new List<AppItem>();
        [DataMember] public List<ManualItem> Manual = new List<ManualItem>();

        public Settings Copy()
        {
            return new Settings {
                Apps = Apps.Select(a => a.Copy()).ToList(),
                Manual = Manual.Select(m => new ManualItem { Url = m.Url, Label = m.Label }).ToList()
            };
        }

        public static bool GoodLabel(string s)
        {
            return !String.IsNullOrWhiteSpace(s) && s.Length <= 48 &&
                !s.Any(c => Char.IsControl(c) || Char.GetUnicodeCategory(c) == UnicodeCategory.Format);
        }

        public void Validate()
        {
            if (Version != 1 || Apps == null || Manual == null || Apps.Count > 256 || Manual.Count > 128)
                throw new InvalidDataException("配置版本或条数不受支持。");
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in Apps)
            {
                Guid id;
                if (app == null || !Guid.TryParseExact(app.Id, "N", out id) || id == Guid.Empty || !ids.Add(app.Id) ||
                    !AppItem.SafePath(app.Path) || !paths.Add(app.Path) || !GoodLabel(app.Name) || !Routes.Valid(app.Route))
                    throw new InvalidDataException("请检查应用名称、本地 .exe 位置与代理选择，避免重复添加。");
            }
            var endpoints = new HashSet<string>();
            foreach (var item in Manual)
            {
                var ep = item == null ? null : Endpoint.Parse(item.Url);
                if (ep == null || ep.Url != item.Url || !GoodLabel(item.Label) || !endpoints.Add(item.Url))
                    throw new InvalidDataException("请检查代理名称与地址，避免重复添加。");
            }
        }
    }

    internal sealed class SettingsFile
    {
        public static string DefaultPath { get { return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProxyDock", "settings.json"); } }
        public readonly string FileName;
        public SettingsFile(string path) { FileName = Path.GetFullPath(path); }
        const int MaxBytes = 1024 * 1024;
        byte[] original;

        void CheckLocation()
        {
            string folder = Path.GetDirectoryName(FileName);
            if ((Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) ||
                (File.Exists(FileName) && (File.GetAttributes(FileName) & FileAttributes.ReparsePoint) != 0))
                throw new InvalidDataException("配置位置指向链接，请使用普通的本地文件。");
        }

        byte[] Current()
        {
            CheckLocation();
            if (!File.Exists(FileName)) return null;
            if (new FileInfo(FileName).Length > MaxBytes) throw new InvalidDataException("配置文件过大。");
            return File.ReadAllBytes(FileName);
        }

        public Settings Read()
        {
            var bytes = Current();
            if (bytes == null) { original = null; return new Settings(); }
            Settings value;
            try
            {
                using (var stream = new MemoryStream(bytes))
                    value = (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(stream);
                if (value == null) throw new SerializationException();
                value.Validate();
            }
            catch (Exception)
            {
                throw new InvalidDataException("无法读取已有配置，原文件已保留。请检查 " + FileName);
            }
            original = bytes;
            return value;
        }

        public void Write(Settings value)
        {
            value.Validate();
            CheckLocation();
            Directory.CreateDirectory(Path.GetDirectoryName(FileName));
            string temp = FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                byte[] data;
                using (var buffer = new MemoryStream())
                {
                    new DataContractJsonSerializer(typeof(Settings)).WriteObject(buffer, value);
                    if (buffer.Length > MaxBytes) throw new InvalidDataException("配置文件过大。");
                    data = buffer.ToArray();
                }
                using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    f.Write(data, 0, data.Length);
                    f.Flush(true);
                }
                // 从 GUI 打开到点击保存之间，若配置已被其他程序更新，不覆盖对方的改动。
                var now = Current();
                if (now == null ? original != null : original == null || !now.SequenceEqual(original))
                    throw new IOException("配置已更改。请重新打开 ProxyDock 后再保存。");
                if (now == null) File.Move(temp, FileName);
                else File.Replace(temp, FileName, null);
                original = data;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}

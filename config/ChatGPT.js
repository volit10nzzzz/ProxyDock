// ProxyDock 1.5.1 · Clash Verge Rev 全局扩展脚本。与本机的 Windows 域名策略配套。
// 仅接管下列域名的合成地址。禁用全局 TUN 时也可生效，且不添加默认路由。
function main(config, profileName) {
  var names = ['chatgpt.com', 'openai.com', 'oaistatic.com', 'oaiusercontent.com', 'oaistatsig.com'];
  var exact = 'cdn.openaimerge.com';
  var dns = config.dns || {};
  if (dns.listen !== '127.0.0.1:1053' || (config.tun && config.tun.enable)) {
    throw new Error('ProxyDock 需要本机 1053 DNS 和已关闭的全局 TUN。请核对配置。');
  }
  var groups = (config['proxy-groups'] || []).filter(function(g) { return g.name === 'ChatGPT'; });
  var safe = groups.length === 1 && Array.isArray(groups[0].proxies) && groups[0].proxies.length > 0 &&
    !groups[0].proxies.some(function(p) { return /^(DIRECT|PASS|COMPATIBLE)$/i.test(p); });
  // 订阅撤掉指定组时，不能把同一套受保护的域名悄悄交给末尾的直连规则。
  var policy = safe ? 'ChatGPT' : 'REJECT';
  var rules = names.map(function(n) { return 'DOMAIN-SUFFIX,' + n + ',' + policy; });
  rules.push('DOMAIN,' + exact + ',' + policy);
  rules.push('IN-NAME,PD-ChatGPT,REJECT');
  // 只匹配官方商店包里的客户端和随附后台。排除回环、纯 IP、局域网及 Tailscale 名称。
  var root = 'C:\\Program Files\\WindowsApps\\OpenAI.Codex_*__2p2nqsd0c76g0\\app\\';
  ['ChatGPT.exe','resources\\codex.exe','resources\\codex-code-mode-host.exe'].forEach(function(file) {
    rules.push('AND,((PROCESS-PATH-WILDCARD,' + root + file + '),(DOMAIN-REGEX,^[A-Za-z0-9._-]+[.][A-Za-z]+$),' +
      '(NOT,((DOMAIN-SUFFIX,localhost))),(NOT,((DOMAIN-SUFFIX,local))),(NOT,((DOMAIN-SUFFIX,lan))),' +
      '(NOT,((DOMAIN-SUFFIX,ts.net)))),' + policy);
  });
  var previous = config.rules || [];
  if (rules.every(function(r,i) { return previous[i] === r; })) previous = previous.slice(rules.length);
  // mihomo 在 TUN 网卡地址的下一个地址 198.19.235.2 上内置 DNS。
  // 使用该地址，不给物理网卡或回环口设置额外的 53 端口监听。
  var scoped = [
    {name:'PD-ChatGPT', type:'tun', device:'PD-ChatGPT', stack:'gvisor', mtu:1500,
     'inet4-address':['198.19.235.1/24'], 'inet6-address':[], 'auto-route':false,
     'auto-detect-interface':false, 'strict-route':false, 'dns-mode':'disabled', 'dns-hijack':[]}
  ];
  var listeners = (config.listeners || []).slice();
  scoped.forEach(function(item) {
    var existing = listeners.filter(function(l) { return l.name === item.name; });
    if (existing.length === 0) listeners.push(item);
    else if (existing.length !== 1 || JSON.stringify(existing[0]) !== JSON.stringify(item)) {
      throw new Error('ProxyDock 检测到同名监听，请先核对设置。');
    }
  });
  dns.enable = true;
  dns['enhanced-mode'] = 'fake-ip';
  dns['fake-ip-range'] = '198.19.235.1/24';
  delete dns['fake-ip-range6'];
  dns['fake-ip-filter-mode'] = 'whitelist';
  dns['fake-ip-filter'] = names.map(function(n) { return '+.' + n; }).concat([exact]);
  config.dns = dns;
  config.listeners = listeners;
  config.rules = rules.concat(previous);
  return config;
}

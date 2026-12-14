'use strict';
// node tests/ChatGPT.test.js. No profile, subscription, socket or application is opened.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const code = fs.readFileSync(path.join(__dirname, '../config/ChatGPT.js'), 'utf8');
function transform(input) {
  const config=JSON.parse(JSON.stringify(input));
  const result=vm.runInNewContext(code+'\nmain(cfg,"sample")', {cfg:config}, {timeout:1000});
  return JSON.parse(JSON.stringify(result));
}
const sample = {
  'proxy-groups':[{name:'ChatGPT',type:'select',proxies:['node']}],
  dns:{enable:true,listen:'127.0.0.1:1053','fake-ip-range':'28.0.0.1/8',
    'fake-ip-filter':['+.example.net'],nameserver:['127.0.0.1:5454']},
  rules:['DOMAIN,router.local,DIRECT','GEOIP,private,DIRECT','MATCH,DIRECT'],
  tun:{enable:false,'auto-route':true},
  listeners:[{name:'original',type:'http',listen:'127.0.0.1',port:18909}]
};
const out=transform(sample);
const domains=['chatgpt.com','openai.com','oaistatic.com','oaiusercontent.com','oaistatsig.com'];
const required=domains.map(d=>'DOMAIN-SUFFIX,'+d+',ChatGPT').concat('DOMAIN,cdn.openaimerge.com,ChatGPT');
assert.deepEqual(out.rules.slice(0,required.length),required);
assert.deepEqual(out.rules.slice(-sample.rules.length),sample.rules);
assert.deepEqual(out.tun,sample.tun);
assert.equal(out.listeners.length,2);
assert.deepEqual(out.listeners[0],sample.listeners[0]);
const nic=out.listeners.find(l=>l.type==='tun');
assert.equal(nic.device,'PD-ChatGPT');
assert.equal(nic['auto-route'],false);
assert.equal(nic['auto-detect-interface'],false);
assert.equal(nic['strict-route'],false);
assert.equal(nic['dns-mode'],'disabled');
assert.deepEqual(nic['inet4-address'],['198.19.235.1/24']);
assert.deepEqual(nic['inet6-address'],[]);
assert.equal(out.dns.listen,'127.0.0.1:1053');
assert.deepEqual(out.dns.nameserver,sample.dns.nameserver);
assert.equal(out.dns['fake-ip-filter-mode'],'whitelist');
assert.deepEqual(out.dns['fake-ip-filter'],domains.map(d=>'+.'+d).concat('cdn.openaimerge.com'));
assert.equal(out.dns['fake-ip-range'],'198.19.235.1/24');
assert.ok(!out.dns['fake-ip-range6']);
assert.ok(!out.listeners.some(l=>l.port===53 || l.name==='PD-ChatGPT-DNS'));
assert.deepEqual(nic['dns-hijack'],[]);
assert.ok(out.rules.includes('IN-NAME,PD-ChatGPT,REJECT'));
assert.ok(out.rules.some(r=>r.includes('OpenAI.Codex_') && r.includes('ChatGPT.exe')));
assert.ok(out.rules.some(r=>r.includes('OpenAI.Codex_') && r.includes('resources\\codex.exe')));
assert.ok(!out.rules.some(r=>/PROCESS-NAME,|steam|League of Legends|r5apex|uu\.exe/i.test(r)));
assert.deepEqual(transform(out),out);
assert.deepEqual(transform({...sample,'proxy-groups':[]}).rules.slice(0,6),
  required.map(s=>s.replace(/,ChatGPT$/,',REJECT')));
assert.equal(transform({...sample,'proxy-groups':[{name:'ChatGPT',proxies:['DIRECT']}]}).rules[0],
  'DOMAIN-SUFFIX,chatgpt.com,REJECT');
assert.throws(()=>transform({...sample,listeners:[{name:'PD-ChatGPT',type:'http'}]}));
assert.throws(()=>transform({...sample,dns:{listen:'0.0.0.0:53'}}));
assert.throws(()=>transform({...sample,tun:{enable:true}}));
console.log('OK  ChatGPT scoped DNS, routing, isolation, safe failure and idempotence');

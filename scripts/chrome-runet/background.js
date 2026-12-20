// Proxy and WebRTC settings set by an extension apply only to the Chrome profile
// it is installed in, so one profile goes out with the home IP and the rest stay in the tunnel.

const RUNET_PROXY = {
  mode: 'fixed_servers',
  rules: { singleProxy: { scheme: 'socks5', host: '127.0.0.1', port: 10818 } },
};

// fixed_servers never falls back to a direct connection: if xray-runet is down,
// pages fail with ERR_PROXY_CONNECTION_FAILED instead of leaving through the tunnel.
// WebRTC UDP would bypass the proxy and show the tunnel's IP, so only proxied paths are allowed.
async function applyRunet() {
  await chrome.proxy.settings.set({ value: RUNET_PROXY, scope: 'regular' });
  await chrome.privacy.network.webRTCIPHandlingPolicy.set({ value: 'disable_non_proxied_udp' });
  await showState();
}

async function showState() {
  const { levelOfControl } = await chrome.proxy.settings.get({});
  const active = levelOfControl === 'controlled_by_this_extension';
  await chrome.action.setBadgeText({ text: active ? 'RU' : 'OFF' });
  await chrome.action.setBadgeBackgroundColor({ color: active ? '#1a7f37' : '#cf222e' });
  await chrome.action.setTitle({
    title: active ? 'Окно в Рунет: домашний IP' : 'Окно в Рунет выключено: прокси перехватило другое расширение',
  });
}

chrome.runtime.onInstalled.addListener(applyRunet);
chrome.runtime.onStartup.addListener(applyRunet);
chrome.action.onClicked.addListener(applyRunet);
chrome.proxy.settings.onChange.addListener(showState);

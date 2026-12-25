<p align="center">
  <a href="https://github.com/privatekey7/killswitch-for-happ/releases/latest">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="docs/readme/banner-dark.png">
      <source media="(prefers-color-scheme: light)" srcset="docs/readme/banner-light.png">
      <img src="docs/readme/banner-light.png" alt="Kill Switch for Happ: leak protection for the Happ VPN client on Windows" width="820">
    </picture>
  </a>
</p>

<p align="center">
  <a href="README.md">Русский</a> • <b>English</b>
</p>

<h3 align="center">The VPN drops, the internet stops. Your real IP stays home.</h3>

<p align="center">
  A kill switch for the Happ VPN client on Windows. While the Happ tunnel is down, there is no internet: not when the VPN drops, not while Windows boots.
</p>

<p align="center">
  <a href="https://github.com/privatekey7/killswitch-for-happ/releases/latest"><img src="https://img.shields.io/github/v/release/privatekey7/killswitch-for-happ?color=1EA44A" alt="Latest release"></a>
  <a href="https://github.com/privatekey7/killswitch-for-happ/releases"><img src="https://img.shields.io/github/downloads/privatekey7/killswitch-for-happ/total?color=1EA44A" alt="Downloads"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-2EA043" alt="MIT license"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4" alt="Windows 10 and 11">
  <img src="https://img.shields.io/badge/Happ-TUN-1EA44A" alt="Happ in TUN mode">
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
</p>

<p align="center">
  <a href="https://github.com/privatekey7/killswitch-for-happ/releases/latest"><img src="https://img.shields.io/badge/Download%20for%20Windows-1EA44A?style=for-the-badge" alt="Download for Windows" height="44"></a>
  <br>
  <sub>KillSwitchForHapp-Setup.exe · Windows 10 and 11, 64-bit · free · nothing to install first</sub>
</p>

<p align="center">
  <a href="#why">Why</a> •
  <a href="#how-it-works">How it works</a> •
  <a href="#features">Features</a> •
  <a href="#leak-report">Leak report</a> •
  <a href="#install">Install</a> •
  <a href="#faq">FAQ</a> •
  <a href="#for-developers">Developers</a>
</p>

## Why

VPNs drop: the server restarts, the network changes, Happ hangs, or Windows is still booting and Happ has not started yet. Apps do not wait. Messengers, the browser, updates and cloud drives go straight to the internet with your real IP.

| What happened | Without a kill switch | With Kill Switch for Happ |
|---|---|---|
| The VPN server restarted | Traffic goes direct, sites see your IP | A few seconds without internet, then it flows through the VPN again |
| Windows is booting, Happ is not running yet | Everything that starts before Happ goes direct | No internet from the first second of boot until the tunnel is up |
| Happ crashed or was closed | Traffic goes direct | No internet, the shield near the clock turns yellow |
| Switched from Wi-Fi to cable | A short leak while Happ reconnects | No internet until Happ reconnects |

**Measured on 20 December 2026.** While the VPN server was down, `ks leak-watch` tried to reach the internet past the tunnel from 4 threads for 60 seconds: **1,707,320 attempts, none got through**. At the same time an ordinary "what is my IP" request, repeated 45 times, never returned the home address: 42 answers with the VPN IP and 3 timeouts while Happ reconnected (about 7 seconds).

## How it works

1. **Download and run the installer.** It sets everything up; .NET is already inside.
2. **Connect Happ in TUN mode**, as usual. Traffic goes through the VPN, the shield near the clock is green.
3. **That's it.** If the VPN drops, the internet stops instead of going around it. When Happ reconnects, the internet comes back on its own.

Windows itself (Windows Filtering Platform) holds the protection, not the tray app. So it works even when Happ or the tray icon is closed, and it starts before any program when Windows boots.

### The shield near the clock

| Colour | Meaning |
|---|---|
| 🟢 Green | VPN and protection work |
| 🟡 Yellow | VPN not connected. No internet, no leak |
| 🔴 Red | Protection is off: traffic may go around the VPN |
| ⚪ Grey | No network, nothing to check the protection with |

The shield reflects what actually happens: the tray tries to reach the internet directly, past the tunnel, and watches what Windows does. If such an attempt gets through, the shield turns red and you get a notification, whatever the settings say.

## Features

<table>
<tr>
<td width="50%" valign="top">

**From the first second of boot**

Boot-time filters (`FWPM_FILTER_FLAG_BOOTTIME`) apply before Windows services start. There is no moment when the PC is online and unprotected.

</td>
<td width="50%" valign="top">

**Independent of Happ**

The rules live in Windows. Close, update or reinstall Happ: until the tunnel is up, there is no internet.

</td>
</tr>
<tr>
<td valign="top">

**No gaps**

When the protection turns on again (at startup, at logon, from the menu), old rules are swapped for new ones in one transaction. Not a millisecond without rules.

</td>
<td valign="top">

**Pause, not removal**

"Turn off until restart" really lasts only until the restart. You cannot forget to turn it back on: after a reboot the protection is back.

</td>
</tr>
<tr>
<td valign="top">

**Your local network works**

Printer, router, NAS and TV on the home network stay reachable with the protection on. Only the internet past the VPN is closed.

</td>
<td valign="top">

**No DNS leaks**

DNS past the tunnel is closed separately, even to the router. Your ISP cannot see which sites you open.

</td>
</tr>
<tr>
<td valign="top">

**One-click leak report**

Exit IP and country, what claude.ai and chatgpt.com see, DNS, WebRTC, IPv6, time zone, browser languages. See [Leak report](#leak-report).

</td>
<td valign="top">

**Notifications**

"VPN disconnected: no internet, no leak", "VPN is back", "Found a way around the VPN". You always know what is going on.

</td>
</tr>
</table>

### Shield menu

| Item | What it does |
|---|---|
| **Turn protection on** | Turns the protection on, no admin password needed |
| **Turn protection off until restart…** | Pauses the protection until a restart. Asks for admin confirmation |
| **Check for leaks** | Opens the leak report |
| **Fix Chrome's language** | Removes `ru-RU` from Chrome's languages once Chrome is closed. Shown only when the shield finds such a profile |
| **How to fix Chrome's language…** | Steps for a profile signed in to Google, where only a command in Chrome itself works |
| **Always fix Chrome's language** | The shield fixes new profiles by itself, without asking |
| **Open the Runet window** | A separate browser window with your home IP. Shown only when the [Runet window](#runet-window) is on |
| **Open log** | The protection log: when it turned on, what it checked |
| **Update to …** | Downloads the new version and installs it over the old one. Shown when there is a new version |
| **Hide the icon (protection stays)** | Closes the icon. The protection keeps working |

The tray menu is in Russian.

## Leak report

Shield menu → "Check for leaks". The report only looks and changes nothing; no admin rights needed. Every line gets OK, WARN or FAIL.

| Check | What it looks at |
|---|---|
| `exit` | Your exit IP and country |
| `claude.ai`, `chatgpt.com` | The address and country Anthropic's and OpenAI's servers see |
| `dns` | Whose DNS server answers for you and whether it passes your subnet on (EDNS Client Subnet) |
| `udp` | How UDP, which WebRTC uses, leaves: through the VPN or not at all |
| `bypass` | Direct TCP, UDP and DNS past the tunnel must fail. This is what the kill switch guarantees |
| `ipv6` | No IPv6 past the tunnel |
| `timezone` | The Windows time zone: every site reads it through JavaScript |
| `languages` | Chrome and Edge languages: a tag like `ru-RU` names the country |
| `windows` | The languages desktop apps (Claude Desktop, Codex) send |

## Install

1. Download `KillSwitchForHapp-Setup-<version>.exe` from [Releases](https://github.com/privatekey7/killswitch-for-happ/releases/latest) and run it.
2. Connect Happ in TUN mode. If it is not connected, the installer warns you: after setup there is no internet until Happ connects.
3. The "Start the icon with Windows" box is only about the icon near the clock. The protection itself turns on at every Windows start either way.
4. The last page shows the result. When all is well it says "The protection is on: the internet goes only through Happ".

<p align="center"><img src="docs/readme/ui-report.png" alt="Leak report"><br><sub>Leak report. The addresses are examples</sub></p>

**Update.** From version 0.4.0 on, the shield tells you about a new version: open the menu, click "Update to …" and confirm the Windows prompt. The protection stays on and your settings are kept. From an older version update by hand once: download the installer and run it; nothing to remove first.

**Uninstall.** Windows Settings → Apps → Kill Switch for Happ → Uninstall. The protection rules go first, so the internet works without Happ again. Then the startup task, the icon, the files and the logs. If the rules cannot be removed, the uninstaller stops and touches nothing: otherwise the PC would be left with no internet and no program to bring it back.

## FAQ

<details>
<summary><b>Does Happ have its own kill switch?</b></summary>

Happ for Windows (checked on version 4.7.2, December 2026) has no setting that cuts the internet when the tunnel drops. Kill Switch for Happ adds one from the outside: the rules live in Windows and work even when Happ is closed or has not started yet.
</details>

<details>
<summary><b>Why does a VPN leak while Windows boots?</b></summary>

Happ does not start first: Windows services, updates, cloud drives and messengers in autostart come up before it. Whatever reaches the network before Happ leaves with your real IP. Kill Switch for Happ installs boot-time filters that Windows applies from the very start, before the network services. Until Happ connects there is no internet at all.
</details>

<details>
<summary><b>How do I check that the protection works?</b></summary>

Three ways, from simple to precise:

- **Disconnect Happ.** Sites stop opening, the shield turns yellow.
- **Shield menu → "Check for leaks".** The `bypass` line shows that direct connections past the tunnel fail.
- **Measure under load.** In a regular PowerShell window, no administrator rights needed: `& "C:\Program Files\HappKillSwitch\killswitch\ks.exe" leak-watch 60`, then drop the VPN. For 60 seconds, 4 threads try to get past the tunnel; at the end it prints how many attempts got through. It must be 0.
</details>

<details>
<summary><b>No internet after installing</b></summary>

Happ is not connected, or not in TUN mode. Connect Happ in TUN mode and the internet comes back. For internet without the VPN: shield menu → "Turn protection off until restart…".
</details>

<details>
<summary><b>How do I get the internet back if something broke or Happ is gone?</b></summary>

- **For a while:** shield menu → "Turn protection off until restart…".
- **For good:** uninstall Kill Switch for Happ in Settings → Apps.
- **No icon and the uninstaller fails:** in PowerShell as Administrator run `& "C:\Program Files\HappKillSwitch\killswitch\ks.exe" remove`. It removes every protection rule; they do not come back after a restart either.
</details>

<details>
<summary><b>Does it work with v2rayN, Hiddify, Amnezia or other clients?</b></summary>

No. Kill Switch for Happ lets only Happ's programs and its TUN tunnel reach the internet. With another client there is no internet.
</details>

<details>
<summary><b>How do I remove ru-RU from Chrome when there is no Remove button?</b></summary>

The leak report shows `languages: WARN` when Chrome's languages include a tag with a country, such as `ru-RU`. Chrome adds it to every new profile with a Russian interface. Plain Russian (`ru`) names no country and can stay.

**A profile not signed in to Google.** Shield menu → "Fix Chrome's language", then close Chrome. The shield removes `ru-RU` and keeps a copy of the old settings next to them (`Preferences.killswitch-backup`). Checked on 25 December 2026 with Chrome 159: `ru-RU` does not come back after restarts.

**A profile signed in to Google.** The language list of the Google account is in force here and editing a file on the PC does not change it, so it takes a command in Chrome itself. Shield menu → "How to fix Chrome's language…" shows the steps. By hand: open `chrome://settings/languages`, press F12, open Console and run `chrome.languageSettingsPrivate.disableLanguage('ru-RU')`. On the first paste Chrome asks you to type `allow pasting`. The answer `undefined` means it worked. Chrome saves the change in about 10 seconds, and it reaches your Google account too. Checked on 19 December 2026.

Chrome's interface stays Russian either way. The shield does not change Edge's languages; only the report shows them.

</details>

<details>
<summary><b>What does Claude Desktop send in Accept-Language?</b></summary>

Its own language (`ru`), with no country. That is how Electron works: the header carries the app's language, and Chromium's Russian locale is plain `ru`. The Windows display language (`ru-RU`) and home location never reach a server from desktop apps. Measured on 19 December 2026: in Claude Desktop's network log all 18 requests to claude.ai carried `accept-language: ru` or `*`, never `ru-RU`. The leak report checks this in the `windows` line.
</details>

<details>
<summary><b>SmartScreen warns about the installer</b></summary>

Click **More info → Run anyway**. The installer is not signed with a certificate yet. GitHub Actions builds it from the open source of this repository.

Download only from [Releases](https://github.com/privatekey7/killswitch-for-happ/releases/latest). To check the file was not swapped, run `(Get-FileHash .\KillSwitchForHapp-Setup-<version>.exe -Algorithm SHA256).Hash` in PowerShell in the download folder and compare it with the SHA-256 in the release notes.
</details>

## Limits

- **Happ in TUN mode only.** In proxy mode only programs that use the system proxy, mostly browsers, go through the VPN. Everything else has no internet.
- **WSL2 and Hyper-V** reach the network through their own NAT. These filters do not check their traffic.
- **Addresses Happ sends past the tunnel through the routing table** are closed. "Direct" rules inside Happ do work: that traffic comes from Happ's own program, which the protection lets through. For Russian sites with your home IP there is the [Runet window](#runet-window).
- **Local network names** like `router.lan` do not resolve: DNS past the tunnel is closed. The local network works by IP address.

## Runet window

Russian banks, government services and shops often refuse a foreign IP. The Runet window is a separate browser window that goes online with your home IP. The rest of the PC stays behind the VPN.

**Turn it on:** tick "Runet window" during setup. Already installed? Run the installer again and tick the box, no need to uninstall.

**Open it:** Start menu → "Runet window", or right-click the shield near the clock. A green Chrome window opens, or Edge if there is no Chrome. Nothing to configure.

- **Bookmarks and sign-ins** in this window are its own. Your main browser does not see it.
- **Changed the network,** say from cable to Wi-Fi: the window switches by itself in a few seconds. The protection of the rest of the PC is not interrupted.
- **Sites in this window see your real IP.** Open only what needs it there.

**Remove it:** run the installer again and clear the box.

## Privacy

- The program collects nothing and sends nothing anywhere. No accounts, no telemetry.
- Every 10 seconds the tray icon checks the tunnel (`www.gstatic.com/generate_204`), and every 5 minutes the exit address (`1.1.1.1/cdn-cgi/trace`, Cloudflare).
- If the Runet window is installed, the icon checks it every 5 minutes too, from your home address: `1.1.1.1`, `cloudflare.com` and `ya.ru`. While the window does not answer, every 30 seconds.
- Once a day the icon asks `github.com` whether there is a new version. It downloads the installer only after your click and checks its SHA-256 against the published one.
- The leak report talks only to the services it checks: Cloudflare (`1.1.1.1`, `stun.cloudflare.com`, the trace pages of claude.ai and chatgpt.com), `whoami.akamai.net` and `o-o.myaddr.l.google.com` (who your DNS is), `ipinfo.io` (country of an IP).

### Where things are

| Path | What is there |
|---|---|
| `C:\Program Files\HappKillSwitch\killswitch\` | The program. Only an administrator can change it |
| `C:\ProgramData\HappKillSwitch\killswitch.log` | Protection log |
| `%LOCALAPPDATA%\HappKillSwitch\tray.log` | Tray icon log |
| `%LOCALAPPDATA%\HappKillSwitch\tray.json` | Tray icon settings |
| `C:\Program Files\HappKillSwitch\runet\` | Runet window proxy (`127.0.0.1:10818`), when it is on. Its log: `C:\ProgramData\HappKillSwitch\runet.log` |
| `%LOCALAPPDATA%\HappKillSwitch\runet-browser\` | Bookmarks and sign-ins of the Runet window. The uninstaller asks whether to delete them |
| Task Scheduler → "Kill Switch for Happ" | Turns the protection on at startup and logon |

## For developers

C# (.NET 10), WinForms for the tray icon, PowerShell 5.1 for the leak report. The installer is Inno Setup.

```powershell
dotnet test ks.slnx                    # unit tests
Invoke-Pester tests/powershell         # script tests (PowerShell 7 and 5.1)
./build/package.ps1 -Version 1.2.3     # Setup.exe (needs Inno Setup 6)
```

| Folder | What is inside |
|---|---|
| `src/HappKillSwitch` | WFP rules, state checks, log |
| `src/ks` | `ks.exe`: `enable`, `disable`, `remove`, `status`, `plan`, `check`, `leak-watch`, `wfp-selftest`, `runet-install`, `runet-proxy` |
| `src/KillSwitchTray` | The tray icon |
| `scripts` | Leak report, setup configuration |
| `build` | Installer, build, README art |

CI on every commit: a build with no warnings, tests, `ks wfp-selftest` with real WFP filters on a clean Windows, Pester on PowerShell 7 and 5.1, PSScriptAnalyzer, gitleaks over the whole history. A release is built from a tag only after CI is green.

## Contact

News and questions: Telegram [@privatekey_ai](https://t.me/privatekey_ai). Bugs and ideas: [Issues](https://github.com/privatekey7/killswitch-for-happ/issues).

Kill Switch for Happ is an unofficial project, not affiliated with Happ or FlyFrog LLC.

## License

[MIT](LICENSE)

# ProxyDock

[Русский](README.md) · [Release notes in English and Russian](docs/releases/v0.2.0.md)

ProxyDock runs Windows 11 x64 apps in Launcher or Tunnel mode. Launcher applies per-process proxy settings without elevation. Tunnel temporarily changes Windows routes and sends selected executables through SOCKS5 over TCP and UDP.

## Download and upgrade

Choose Setup or Portable ZIP from [GitHub Releases](https://github.com/RomanBukatov/ProxyDock/releases/latest) for Velopack updates. Keep the extracted directory intact. Replace the standalone EXE manually. Verify downloads against SHA256SUMS.txt. Close Tunnel apps before applying updates. Existing v0.1.1 HTTP profiles, assignments and DPAPI passwords stay in the same Windows user profile. Existing cards keep using Launcher. Alpha data is separate.

## Discord and Tunnel

1. In Settings, install [official sing-box 1.14.10 x64](https://github.com/SagerNet/sing-box/releases/tag/v1.14.10) separately. ProxyDock checks SHA-256 for the archive and EXE and stores the binary and license in `%LOCALAPPDATA%\ProxyDock.Tools`. The engine is licensed under GPL-3.0-or-later. ProxyDock ships neither sing-box nor a separate [Wintun driver](https://www.wintun.net/).
2. Create a SOCKS5 profile with a numeric IP and port. Leave credentials blank for IP authorization. Voice requires UDP ASSOCIATE.
3. Select `%LOCALAPPDATA%\Discord\app-<version>\Discord.exe` instead of the updater. ProxyDock resolves newer installed versions for Discord, PTB and Canary. Assign SOCKS5 and enable Tunnel and optionally Kill Switch.
4. Quit all selected apps including tray instances. Launch from the card and accept UAC for ProxyDock.Host. The UI and launched apps stay unelevated.

The shared TUN affects the whole machine. DIRECT sends traffic to its destination through sing-box without an additional proxy. Apps retain their own proxies. Changing routes can interrupt connections. Windows DNS stays in use. Session rules cover all selected cards. After changing settings or updating Discord, exit all Tunnel apps and wait about six seconds before relaunching. Closing ProxyDock alone leaves the session running.

Kill Switch uses built-in WFP rules for known paths during the session. Unknown child processes, changed paths and system DNS can bypass them. WFP cannot verify sing-box outbound selection. Without Kill Switch, a crash may allow direct connections. After a crash, quit affected apps and choose Settings → Remove ProxyDock WFP blocks. Full builds also support `.\ProxyDock.Host.exe recover` in elevated PowerShell.

## Launch and manage an app

1. Add an HTTP proxy and test the connection.
2. Add a detected Claude Desktop, Codex Desktop or Google Antigravity profile, or select a Windows executable. Choose the proxy or direct connection on the app card.
3. Launch the app from the card. To apply a different proxy to a running app, select it and restart the app from ProxyDock.

For Codex Desktop, graceful exit uses the Quit command in the open window's File menu. Claude Desktop handles a Windows session-end notification. If processes remain, the card offers force quit with confirmation. ProxyDock reports the PID and Win32 error code when Windows denies termination. Restart waits for the old instance to exit. The separately installed Claude and ChatGPT system services can remain visible in Task Manager.

ProxyDock stores settings under `%LOCALAPPDATA%\ProxyDock` and protects saved proxy passwords with Windows DPAPI. Closing ProxyDock leaves launched apps running. The UI supports Russian and English.

## Build and test

Use Windows x64, .NET 10 SDK, MSVC x64 and the Windows SDK. The publish script builds the native Guard and includes a hash of ProxyDock.Host in the app. Use `publish/v0.2.0` for the full build or `publish/standalone20` for the standalone EXE. Use `--data-dir <new-directory>` for an isolated profile.

```powershell
dotnet tool restore
dotnet build ProxyDock.slnx -c Release
dotnet test tests/ProxyDock.Tests/ProxyDock.Tests.csproj -c Release
./src/ProxyDock.Host/Publish-Local.ps1 -StandaloneOutput publish/standalone20
```

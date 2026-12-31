# WyT-VPN for Windows

Native Windows desktop client with a custom WPF interface and the official AmneziaWG Windows tunnel engine.

## Included

- AmneziaWG only. No Mihomo engine and no separate standard WireGuard engine.
- Official AmneziaWG Windows client binary, built from a pinned upstream revision in GitHub Actions.
- Official Wintun runtime library bundled beside the engine.
- Import and local management of `.conf` profiles.
- Profile files stored in the current Windows user's Local AppData folder.
- Real tunnel start/stop through the AmneziaWG Windows tunnel service.
- Live tunnel service state, UAC elevation when required, and an application event log.

## Build

GitHub Actions builds the official AmneziaWG engine, restores the .NET project, publishes a self-contained Windows x64 application, and uploads it as the `WyT-VPN-Windows-x64` workflow artifact.

For local development, the WPF project targets `.NET 10`. The AmneziaWG runtime files must be present in `src/WyT.VPN.Windows/engine/`:

- `amneziawg.exe`
- `wintun.dll`
- `AMNEZIAWG-LICENSE.txt`

The CI workflow downloads/builds these from the official AmneziaWG Windows project at a pinned commit.

## Security notes

- Never commit private keys, subscription URLs, or user tunnel configurations.
- Imported profiles contain private keys and are stored locally under the current user's profile.
- Connecting and disconnecting invokes the official AmneziaWG service installer with Windows UAC elevation.
- This project does not implement its own VPN protocol or cryptography.

## Upstream

- AmneziaWG Windows client: https://github.com/amnezia-vpn/amneziawg-windows-client
- AmneziaWG Windows tunnel library: https://github.com/amnezia-vpn/amneziawg-windows
- Wintun: https://www.wintun.net/

The upstream AmneziaWG Windows client and Wintun licenses are included with the engine files in the published application.

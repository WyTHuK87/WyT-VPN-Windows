# WyT-VPN for Windows

Compact Windows desktop client with a custom WPF interface and the official AmneziaWG tunnel engine.

## Interface

The main window is intentionally compact (590 × 380) and contains only:
- Import profile button for AmneziaWG `.conf` files.
- A visible list of imported profiles.
- One button that switches between connecting and disconnecting the selected profile.
- Connection state.

## Runtime layout

The published portable package has one executable in its root. All supporting files are placed in `bin`:

```
WyT-VPN.exe
bin/
  engine/
    amneziawg.exe
    wintun.dll
    AMNEZIAWG-LICENSE.txt
    WINTUN-LICENSE.txt
```

The .NET application is published as a self-contained single-file executable. The official AmneziaWG engine and Wintun remain separate runtime files under `bin/engine`.

## Included

- AmneziaWG only. No Mihomo engine and no separate standard WireGuard engine.
- Official AmneziaWG Windows client binary, built from a pinned upstream revision in GitHub Actions.
- Official Wintun runtime library.
- Import and local management of `.conf` profiles.
- Profile files stored under the current Windows user's Local AppData folder.
- Tunnel start/stop through the AmneziaWG Windows tunnel service.
- Live tunnel service state and Windows UAC elevation when required.

## Build

GitHub Actions builds the official AmneziaWG engine, restores the .NET project, publishes a self-contained single-file Windows x64 executable, verifies the expected folder layout, and uploads the package as the `WyT-VPN-Windows-x64` workflow artifact.

## Security notes

- Never commit private keys, subscription URLs, or user tunnel configurations.
- Imported profiles contain private keys and are stored locally under the current user's profile.
- Connecting and disconnecting invokes the official AmneziaWG service installer with Windows UAC elevation.
- This project does not implement its own VPN protocol or cryptography.

## Upstream

- AmneziaWG Windows client: https://github.com/amnezia-vpn/amneziawg-windows-client
- Wintun: https://www.wintun.net/

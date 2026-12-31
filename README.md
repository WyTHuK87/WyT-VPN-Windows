# WyT-VPN for Windows

A native Windows desktop client focused on the AmneziaWG protocol.

## Planned architecture

- WPF desktop interface.
- AmneziaWG tunnel backend based on the official AmneziaWG Windows implementation.
- Profile management and secure local configuration storage.
- DNS settings, autoconnect, WARP profile support, and diagnostics.
- No Mihomo engine.

## Status

Initial repository setup. The current commit establishes project direction and documentation. Tunnel control is not considered implemented until it is connected to the AmneziaWG backend and tested on Windows.

## Development

Target platform: Windows 10/11 x64.
UI: C# / WPF.
Backend integration: official AmneziaWG Windows components.

Never commit private keys, subscription URLs, or user tunnel configurations.

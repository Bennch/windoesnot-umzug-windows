# WinDoesNot Setup

WinDoesNot Setup is a Windows companion application for preparing a WinDoesNot installation. It is based on [iGloo by Gilles Duif](https://github.com/gillesduif/iGloo) and remains licensed under GPL-3.0-or-later. See [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

<p align="center"><img src="docs/assets/screenshot-willkommen.png" width="48%" alt="Welcome page"> <img src="docs/assets/screenshot-dateien.png" width="48%" alt="Choosing files, Wi-Fi and browser passwords"></p>

## What it does today

**WinDoesNot Umzug for Windows** is the data assistant that runs on the old Windows PC before switching to WinDoesNot.
In four steps it checks the system, lets you pick accounts and folders (documents, pictures, desktop, browser profiles,
Wi-Fi networks if you agree) and writes a handoff (`WinDoesNotHandoff/manifest.json`, format in
[ENVELOPE-FORMAT.md](ENVELOPE-FORMAT.md)). The WinDoesNot installer finds the handoff and takes the data over.
German and English, light and dark. It only reads: the files themselves are copied later by the installer.

Download (ZIP, tested on Windows 10 and 11): https://windoesnot.me/download/ · The Linux counterpart is part of the
main repository: https://github.com/Bennch/windoesnot

The installation and USB writing parts inherited from iGloo are switched off on purpose: the WinDoesNot target stays
unavailable in the wizard until the Calamares and UEFI handoff are proven. Do not use this code to partition a disk
or write installation media.

## Building

`dotnet publish src/Igloo.App -c Release -r win-x64 --self-contained -p:EnableWindowsTargeting=true` (.NET 9 SDK,
works on Linux too). Test switch: `WINDOESNOT_SETUP_LANG=de|en`.

See [WINDOESNOT-PORT.md](WINDOESNOT-PORT.md) for the engineering status and next steps.

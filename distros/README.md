# WinDoesNot target

`windoesnot/distro.json` is the sole catalog entry. It describes an Arch/CachyOS-based live system with Calamares. The ISO URL and SHA-256 are loaded at runtime from the WinDoesNot release feed. The static JSON contains no pinned release.

The target remains `coming-soon` until a WinDoesNot installer plugin, migration agent, and UEFI boot path are implemented and tested. The manifest's release-feed URL is a placeholder required by the current `DistroIsoSpec` model, not an ISO download URL.

`_shared/` contains inherited iGloo resources that have not yet been audited or packaged for WinDoesNot. Do not copy those resources into a release without reviewing them.

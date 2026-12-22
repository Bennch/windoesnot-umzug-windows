# Third-Party Notices

Based on iGloo by Gilles Duif, modified for WinDoesNot. This work remains
GPL-3.0-or-later. Original copyright is retained in [COPYRIGHT](COPYRIGHT).
See [NOTICE](NOTICE) for the change list. Third-party components retain their
respective licenses and authors.

> This file is maintained by hand. If you add or bump a dependency, update it in
> the same change.

## Bundled runtime dependencies (NuGet)

| Package | Version | License |
|---|---|---|
| CommunityToolkit.Mvvm | 8.2.2 | MIT |
| Microsoft.Data.Sqlite | 8.0.4 | MIT |
| Microsoft.Extensions.Hosting | 8.0.0 | MIT |
| Microsoft.Extensions.Http | 8.0.0 | MIT |
| Microsoft.Extensions.Logging.Abstractions | 8.0.0 | MIT |
| System.Management | 8.0.0 | MIT |
| System.Security.Cryptography.ProtectedData | 8.0.0 | MIT |
| Serilog.Extensions.Hosting | 8.0.0 | Apache-2.0 |
| Serilog.Sinks.File | 5.0.0 | Apache-2.0 |
| Svg.Skia | 4.9.0 | MIT |
| BouncyCastle.Cryptography | 2.3.1 | MIT |

## Test-only dependencies (not shipped)

| Package | Version | License |
|---|---|---|
| xunit | 2.7.0 | Apache-2.0 |
| xunit.runner.visualstudio | 2.5.7 | Apache-2.0 |
| Microsoft.NET.Test.Sdk | 17.9.0 | MIT |
| FluentAssertions | 6.12.0 | Apache-2.0 (v6) |

> Note: FluentAssertions changed to a commercial license in v8. This project pins
> v6, which is Apache-2.0. Do not bump it past v7 without revisiting licensing.

## Bundled assets

### Microsoft Fluent 3D emoji icons
`src/Igloo.App/Assets/Fluent3D/*.png` - from Microsoft's **fluentui-emoji**
project, MIT licensed. © Microsoft.
<https://github.com/microsoft/fluentui-emoji>

### WPF Fluent theme
The application merges the WPF Fluent (`Fluent.Dark.xaml`) theme that ships with
the .NET Desktop runtime. It is part of .NET and covered by the .NET license.

### WinDoesNot brand assets
The application icon and wordmark were copied from `website/brand/png/` in the
WinDoesNot workspace. The icon is packaged as a Windows ICO without changing
its PNG image data.

### Historical GRUB and distribution material
Old iGloo code and documentation still describe GRUB and distro integrations.
These paths are not supported by WinDoesNot Setup and are not enabled for install.
The former shared GRUB theme and distribution logos are no longer bundled here.

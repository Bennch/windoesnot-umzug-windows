; ============================================================================
; WinDoesNot Setup installer script (Inno Setup 6)
; ----------------------------------------------------------------------------
; Builds WinDoesNot-Setup-<version>.exe from a `dotnet publish` output folder.
;
; 1. Publish (self-contained, includes the distros\ tree):
;      dotnet publish src\Igloo.App\Igloo.App.csproj -c Release -r win-x64 ^
;          --self-contained true -o installer\publish
;    NOTE: publish from a path WITHOUT an apostrophe. Under
;    C:\Users\Gilles D'huyvetter\... the SDK's publish Copy step collapses
;    %(RelativePath) and fails with MSB3094 ("DestinationFiles refers to 1
;    item(s)") - robocopy src\ + distros\ + Directory.Build.props +
;    .editorconfig to a clean path (e.g. C:\Temp\igloo-build) and publish
;    there. This is an SDK/publish-targets quirk with quoted paths, not an
;    iGloo bug; builds (non-publish) work fine from the real checkout.
;
; 2. Compile the installer:
;      ISCC.exe /DIglooPublishDir="installer\publish" installer\iGloo.iss
;    (override IglooPublishDir when publishing outside the repo, as above)
;
; Alpha note: the Setup.exe is UNSIGNED. An unsigned installer for a tool that
; repartitions disks will trip Windows SmartScreen - expected and acceptable
; for a source-first alpha; revisit when a code-signing certificate exists
; (see OSS_RELEASE_CHECKLIST.md section 7).
; ============================================================================

#ifndef IglooPublishDir
  #define IglooPublishDir "publish"
#endif
#ifndef IglooVersion
  #define IglooVersion "0.2-alpha"
#endif

[Setup]
AppId={{7B4E9C2A-6F3D-4A1B-9E5C-2D8F0A3B6C71}
AppName=WinDoesNot Setup
AppVersion={#IglooVersion}
; Display name in "Apps & Features" is "WinDoesNot Setup" - the version has its own
; column there and does not belong in the product name.
AppVerName=WinDoesNot Setup
AppPublisher=WinDoesNot
AppPublisherURL=https://windoesnot.me
DefaultDirName={autopf}\WinDoesNot Setup
DefaultGroupName=WinDoesNot Setup
LicenseFile=..\LICENSE
OutputDir=output
OutputBaseFilename=WinDoesNot-Setup-{#IglooVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\WinDoesNotSetup.exe
VersionInfoVersion=0.2.0.0

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional icons:"

[Files]
Source: "{#IglooPublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "__pycache__\*,*.pyc"

[Icons]
Name: "{group}\WinDoesNot Setup"; Filename: "{app}\WinDoesNotSetup.exe"
Name: "{autodesktop}\WinDoesNot Setup"; Filename: "{app}\WinDoesNotSetup.exe"; Tasks: desktopicon

[Run]
; shellexec is required: WinDoesNotSetup.exe has requireAdministrator in its manifest and a
; plain CreateProcess cannot raise a UAC prompt (error 740 on the finish page).
Filename: "{app}\WinDoesNotSetup.exe"; Description: "WinDoesNot Setup starten"; Flags: nowait postinstall skipifsilent shellexec

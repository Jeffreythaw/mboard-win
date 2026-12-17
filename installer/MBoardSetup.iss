; Inno Setup 6 installer script for MBoard for Windows (x64)
; Builds a single-file Windows installer that installs MBoard.Server, registers MBoardTSF.dll,
; installs the Masterpiece Yay Chan Zin Burmese font, and configures optional auto-start.

#ifndef AppVersion
  #define AppVersion "0.7.2"
#endif

#ifndef DistDir
  #define DistDir "..\build\dist"
#endif

#ifndef OutputDirPath
  #define OutputDirPath "..\build"
#endif

[Setup]
AppId={{8D7B2F4A-5C1E-49B6-9A3D-1F6E8C2B4D90}
AppName=MBoard for Windows
AppVersion={#AppVersion}
AppVerName=MBoard for Windows {#AppVersion}
AppPublisher=Jeffreythaw
AppPublisherURL=https://github.com/Jeffreythaw/mboard-win
AppSupportURL=https://github.com/Jeffreythaw/mboard-win/issues
; Inno defaults VersionInfoVersion to 0.0.0.0 — set explicitly so Explorer
; Properties / hover show the marketing version (v0.7.0 release shipped 0.0.0.0).
VersionInfoVersion={#AppVersion}
VersionInfoProductVersion={#AppVersion}
VersionInfoProductName=MBoard for Windows
DefaultDirName={autopf}\MBoard
DefaultGroupName=MBoard
AllowNoIcons=yes
LicenseFile=..\LICENSE
OutputDir={#OutputDirPath}
OutputBaseFilename=MBoard-Setup-v{#AppVersion}-x64
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no
UninstallDisplayName=MBoard for Windows {#AppVersion}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "autostart"; Description: "Start MBoard automatically when Windows starts"; GroupDescription: "Additional options:"

[Files]
; Self-contained .NET 8 Server + TSF COM DLL + resources
Source: "{#DistDir}\*"; Excludes: "MBoardTSF.dll"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; The TSF DLL is loaded inside every running app: if it is in use, replace it at the next restart instead of failing
Source: "{#DistDir}\MBoardTSF.dll"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete
; Install Burmese candidate popup font into Windows Fonts
Source: "..\resources\MasterpieceYayChanZin.ttf"; DestDir: "{autofonts}"; FontInstall: "Masterpiece Yay Chan Zin"; Flags: onlyifdoesntexist uninsneveruninstall

[Icons]
Name: "{group}\MBoard"; Filename: "{app}\MBoard.Server.exe"
Name: "{group}\Uninstall MBoard"; Filename: "{uninstallexe}"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "MBoard"; ValueData: """{app}\MBoard.Server.exe"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
; Register the 64-bit TSF COM DLL so MBoard appears in Windows Language / Input Method switcher
Filename: "{sys}\regsvr32.exe"; Parameters: "/s ""{app}\MBoardTSF.dll"""; StatusMsg: "Registering MBoard Text Service (TSF)..."; Flags: runhidden waituntilterminated
; Launch MBoard tray server after installation
Filename: "{app}\MBoard.Server.exe"; Description: "Launch MBoard now"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Stop running MBoard.Server.exe and cleanly unregister TSF COM DLL before removing files
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM MBoard.Server.exe"; Flags: runhidden waituntilterminated; RunOnceId: "KillMBoardServer"
Filename: "{sys}\regsvr32.exe"; Parameters: "/s /u ""{app}\MBoardTSF.dll"""; Flags: runhidden waituntilterminated; RunOnceId: "UnregisterMBoardTSF"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM MBoard.Server.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;

[Setup]
AppName=AfinaBT
AppVersion=1.0
DefaultDirName={autopf}\AfinaBT
DefaultGroupName=AfinaBT
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
OutputDir=salida
OutputBaseFilename=AfinaBT-Setup

[Files]
Source: "app\*"; DestDir: "{app}"; Flags: recursesubdirs
Source: "EqualizerAPO.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: NeedsApo

[Icons]
Name: "{group}\AfinaBT"; Filename: "{app}\AfinaBT.exe"
Name: "{autodesktop}\AfinaBT"; Filename: "{app}\AfinaBT.exe"

[Run]
Filename: "{tmp}\EqualizerAPO.exe"; StatusMsg: "Instalando el motor de audio: marca tus audífonos en la lista"; Check: NeedsApo
Filename: "{app}\AfinaBT.exe"; Description: "Abrir AfinaBT"; Flags: postinstall nowait skipifsilent

[Code]
var Missing: Boolean;
function InitializeSetup: Boolean;
begin
  Missing := not RegKeyExists(HKLM64, 'SOFTWARE\EqualizerAPO');
  Result := True;
end;
function NeedsApo: Boolean;
begin
  Result := Missing;
end;
function NeedRestart: Boolean;
begin
  Result := Missing;
end;

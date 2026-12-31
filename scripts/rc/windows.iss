[Setup]
AppId=DougongDesktop.AwA
AppName=Dougong Desktop
AppVersion={#Version}
DefaultDirName={localappdata}\Programs\Dougong Desktop
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
SetupIconFile=..\..\assets\brand\icons\dougong.ico
UninstallDisplayIcon={app}\DougongDesktop.AwA.Desktop.exe
Compression=lzma2/fast
SolidCompression=yes
[Files]
Source: "{#PayloadPath}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion
[Icons]
Name: "{userprograms}\Dougong Desktop"; Filename: "{app}\DougongDesktop.AwA.Desktop.exe"; WorkingDir: "{app}"

@echo off
rem Builds dist\SurrounDeadModLauncher.exe (.NET Framework 4.8, C# 5) and tests\SelfTest.exe
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set CSC=%FW%\csc.exe
set REFS=/reference:"%FW%\System.IO.Compression.dll" /reference:"%FW%\System.IO.Compression.FileSystem.dll" /reference:System.Web.Extensions.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Core.dll /reference:System.Security.dll /reference:System.Xaml.dll /reference:"%FW%\WPF\WindowsBase.dll" /reference:"%FW%\WPF\PresentationCore.dll"
set APP=/nologo /target:winexe /optimize+ /warn:4 /win32manifest:app.manifest /win32icon:assets\launcher.ico
set SRC=src\AssemblyInfo.cs src\Core.cs src\Mods.cs src\PakCheck.cs src\LocalMods.cs src\SaveBackup.cs src\Archive.cs src\Pictures.cs src\Nexus.cs src\Pixel.cs src\Ui.cs src\Program.cs
cd /d "%~dp0"
if not exist dist mkdir dist
"%CSC%" %APP% /out:dist\SurrounDeadModLauncher.exe %REFS% %SRC%
if errorlevel 1 exit /b 1
rem Only for the Nexus review: uses a personal API key instead of the Nexus login. Never publish this one.
"%CSC%" %APP% /define:NEXUS_TEST /out:dist\SurrounDeadModLauncher-NexusTest.exe %REFS% %SRC%
if errorlevel 1 exit /b 1
"%CSC%" /nologo /target:exe /out:tests\SelfTest.exe %REFS% src\Core.cs src\Mods.cs src\PakCheck.cs src\LocalMods.cs src\SaveBackup.cs src\Archive.cs src\Pictures.cs src\Nexus.cs tests\SelfTest.cs tests\NexusTest.cs tests\SafetyTest.cs
if errorlevel 1 exit /b 1
"%CSC%" /nologo /target:winexe /out:tests\UiShot.exe %REFS% src\Core.cs src\Mods.cs src\PakCheck.cs src\LocalMods.cs src\SaveBackup.cs src\Archive.cs src\Pictures.cs src\Nexus.cs src\Pixel.cs src\Ui.cs tests\UiShot.cs
if errorlevel 1 exit /b 1
echo OK

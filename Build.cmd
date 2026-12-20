@echo off
setlocal
pushd "%~dp0"
set "TRAMMA_CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%TRAMMA_CSC%" set "TRAMMA_CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
set "ROBO_INITIAL_WORKSPACE="
if exist InitialWorkspace.txt set "ROBO_INITIAL_WORKSPACE=/resource:InitialWorkspace.txt,Robo.InitialWorkspace.txt"
"%TRAMMA_CSC%" /nologo /codepage:65001 /target:winexe /optimize+ /win32manifest:TramMa.manifest /win32icon:Robo.ico /resource:Robo.ico,Robo.Brand.ico /resource:Robo.png,Robo.Brand.png /resource:FluentEmoji-LICENSE.txt,Robo.FluentEmoji-LICENSE.txt %ROBO_INITIAL_WORKSPACE% /out:Robo.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll App.cs Engine.cs PcRequest.cs PcTasks.cs NumberedRename.cs MainWindow.Features.cs ConversationStore.cs MainWindow.History.cs MainWindow.Rules.cs
set "TRAMMA_BUILD_RESULT=%ERRORLEVEL%"
if not "%TRAMMA_BUILD_RESULT%"=="0" goto finish
if /i "%~1"=="--compile-only" goto finish
rem Keep this filename for existing Robo shortcuts. Version numbers belong in the executable metadata.
set "ROBO_SOURCE=%CD%"
set "ROBO_OUTPUT=%~dp0..\outputs"
powershell.exe -NoLogo -NoProfile -NonInteractive -Command "$ErrorActionPreference='Stop'; $source=$env:ROBO_SOURCE; $destination=[IO.Path]::GetFullPath($env:ROBO_OUTPUT); function Get-Digest($path) { $sha=[Security.Cryptography.SHA256]::Create(); $stream=[IO.File]::OpenRead($path); try { [Convert]::ToBase64String($sha.ComputeHash($stream)) } finally { $stream.Dispose(); $sha.Dispose() } }; function Publish-File($from,$to) { $parent=[IO.Path]::GetDirectoryName($to); [void][IO.Directory]::CreateDirectory($parent); if ([IO.File]::Exists($to) -and (Get-Digest $from) -eq (Get-Digest $to)) { return }; $temp=Join-Path $parent ([Guid]::NewGuid().ToString('N')+'.tmp'); try { [IO.File]::Copy($from,$temp); if ([IO.File]::Exists($to)) { [IO.File]::Replace($temp,$to,[NullString]::Value) } else { [IO.File]::Move($temp,$to) } } finally { [IO.File]::Delete($temp) } }; $exe=Join-Path $destination 'Robo.exe'; Publish-File (Join-Path $source 'Robo.exe') $exe; Write-Output $exe"
set "TRAMMA_BUILD_RESULT=%ERRORLEVEL%"
:finish
popd
exit /b %TRAMMA_BUILD_RESULT%

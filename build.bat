@echo off
setlocal
set CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe

if not exist "%CSC%" (
    echo [Error] .NET Framework 4.x csc.exe not found at %CSC%
    exit /b 1
)

echo Building MouseKeyMapper.exe...
"%CSC%" /nologo /optimize+ /target:winexe /platform:x64 ^
    /out:"%~dp0MouseKeyMapper.exe" ^
    /r:System.Windows.Forms.dll ^
    /r:System.Drawing.dll ^
    "%~dp0Config.cs" ^
    "%~dp0OverlayForm.cs" ^
    "%~dp0InputEngine.cs" ^
    "%~dp0SettingsForm.cs" ^
    "%~dp0SideButtonsToRCtrl.cs"

if %ERRORLEVEL% NEQ 0 (
    echo Build failed.
    exit /b %ERRORLEVEL%
)

echo Build succeeded: %~dp0MouseKeyMapper.exe
endlocal

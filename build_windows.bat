@echo off
rem Builds dist\FloatView.exe using the C# compiler built into Windows (.NET Framework 4.x).
setlocal
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo Could not find csc.exe from .NET Framework 4.x.
    exit /b 1
)

if not exist assets\icon.ico powershell -NoProfile -ExecutionPolicy Bypass -File tools\make_icon.ps1
if not exist dist mkdir dist

"%CSC%" /nologo /target:winexe /optimize+ /platform:anycpu ^
    /win32icon:assets\icon.ico ^
    /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
    /out:"dist\FloatView.exe" src\*.cs
if errorlevel 1 exit /b 1

echo Built dist\FloatView.exe

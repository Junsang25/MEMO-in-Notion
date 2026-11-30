@echo off
rem Notion Sticky - build script (needs .NET 8 SDK)
cd /d "%~dp0"

where dotnet >nul 2>nul
if errorlevel 1 (
  echo [!] .NET SDK not found.
  echo     Install it with:  winget install Microsoft.DotNet.SDK.8
  echo     or download from: https://dotnet.microsoft.com/download/dotnet/8.0
  pause
  exit /b 1
)

echo === Building Notion Sticky ===
dotnet publish NotionSticky\NotionSticky.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
if errorlevel 1 (
  echo.
  echo [!] Build failed. Copy the error lines above and send them to Claude.
  pause
  exit /b 1
)

echo.
echo === Done ===
echo App: %~dp0publish\NotionSticky.exe
start "" "%~dp0publish\NotionSticky.exe"

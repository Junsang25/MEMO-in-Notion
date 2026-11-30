@echo off
rem Runs the sync-engine tests against a fake Notion server (no real Notion needed)
cd /d "%~dp0"
dotnet run --project tests\CoreTests\CoreTests.csproj
pause

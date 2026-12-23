@echo off
rem Builds GatherBot.exe into the "publish" folder.
rem Needs the .NET 8 SDK: https://dotnet.microsoft.com/download/dotnet/8.0  (pick "SDK", Windows x64)
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo The .NET 8 SDK is not installed. Get it from https://dotnet.microsoft.com/download/dotnet/8.0
  pause
  exit /b 1
)
dotnet publish src\GatherBot.App\GatherBot.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
if errorlevel 1 (
  echo.
  echo Build failed. Scroll up for the first error.
  pause
  exit /b 1
)
echo.
echo Done: publish\GatherBot.exe
pause

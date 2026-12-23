@echo off
rem Builds GatherBot.exe into the "publish" folder.
rem Needs the .NET 8 SDK: https://dotnet.microsoft.com/download/dotnet/8.0  (pick "SDK", Windows x64)
cd /d "%~dp0"
if not exist "src\GatherBot.App\GatherBot.App.csproj" (
  echo Can't find src\GatherBot.App\GatherBot.App.csproj next to this file.
  echo.
  echo You don't need to build GatherBot: download the ready-made GatherBot-x.y.z.zip from
  echo https://github.com/LFC-Chris/gatherbot/releases/latest
  echo.
  echo To build it anyway, keep the folder layout: build.bat must sit next to the src folder.
  echo On GitHub use Code ^> Download ZIP, unzip it, and run build.bat from inside.
  pause
  exit /b 1
)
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

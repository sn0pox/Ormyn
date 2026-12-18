@echo off
setlocal EnableDelayedExpansion
cd /d "%~dp0"

rem ================================================================
rem Ormyn v1.0 STABLE - build/publish script
rem Produces a win-x64 publish folder: publish\Ormyn.exe
rem Usage: build.bat [win-x64|win-arm64]
rem ================================================================

set RID=win-x64
if not "%~1"=="" set RID=%~1

where dotnet >nul 2>nul
if errorlevel 1 (
  echo .NET 8 SDK is required. Install it from https://dotnet.microsoft.com/download/dotnet/8.0
  pause
  exit /b 1
)

if not exist "src\Ormyn\Ormyn.csproj" (
  echo Project files are missing. Extract the complete folder before building.
  pause
  exit /b 1
)

echo Restoring dependencies for %RID%...
dotnet restore "src\Ormyn\Ormyn.csproj" -r %RID% --source "%~dp0dependencies" --source "https://api.nuget.org/v3/index.json"
if errorlevel 1 goto failed

echo Building Ormyn for %RID%...
dotnet publish "src\Ormyn\Ormyn.csproj" -c Release -r %RID% --no-restore --self-contained false ^
  -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:DebugType=None -p:DebugSymbols=false ^
  -o "%~dp0publish\%RID%"
if errorlevel 1 goto failed

echo.
echo Done: publish\%RID%\Ormyn.exe
echo Requires the .NET 8 Desktop Runtime.
pause
exit /b 0

:failed
echo.
echo Build failed. See the messages above.
pause
exit /b 1

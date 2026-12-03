@echo off
setlocal

rem ===========================================================================
rem  Fluxer Song Requests for BeatSaberPlus - build and install
rem
rem  Usage:
rem    build.bat                          finds Beat Saber by itself
rem    build.bat "D:\Games\Beat Saber"    or tell it where the game is
rem
rem  Builds FluxerSongRequests.dll and copies it into Beat Saber\Plugins.
rem ===========================================================================

echo.
echo  Fluxer Song Requests for BeatSaberPlus
echo  ======================================
echo.

rem --- 1. Find the game -------------------------------------------------------

set "BSDIR=%~1"
if not "%BSDIR%"=="" goto :checkgame

rem BSManager: prefer a 1.40.8 instance, otherwise take any instance
if exist "%USERPROFILE%\BSManager\BSInstances\1.40.8\Beat Saber.exe" set "BSDIR=%USERPROFILE%\BSManager\BSInstances\1.40.8"
if not "%BSDIR%"=="" goto :checkgame
for /d %%D in ("%USERPROFILE%\BSManager\BSInstances\*") do if exist "%%~D\Beat Saber.exe" set "BSDIR=%%~D"
if not "%BSDIR%"=="" goto :checkgame

if exist "C:\Program Files (x86)\Steam\steamapps\common\Beat Saber\Beat Saber.exe" set "BSDIR=C:\Program Files (x86)\Steam\steamapps\common\Beat Saber"
if not "%BSDIR%"=="" goto :checkgame
if exist "C:\Program Files\Oculus\Software\Software\hyperbolic-magnetism-beat-saber\Beat Saber.exe" set "BSDIR=C:\Program Files\Oculus\Software\Software\hyperbolic-magnetism-beat-saber"
if not "%BSDIR%"=="" goto :checkgame

echo  [X] Could not find Beat Saber.
echo      Run this script again with your game folder, for example:
echo          build.bat "D:\SteamLibrary\steamapps\common\Beat Saber"
goto :fail

:checkgame
if not exist "%BSDIR%\Beat Saber.exe" (
    echo  [X] "%BSDIR%" is not a Beat Saber folder: Beat Saber.exe is missing.
    goto :fail
)
echo  [OK] Beat Saber          %BSDIR%

rem --- 2. Check what the mod needs -------------------------------------------

if not exist "%BSDIR%\Beat Saber_Data\Managed\IPA.Loader.dll" (
    echo  [X] BSIPA is missing: the game is not modded yet. Install mods with BSManager first.
    goto :fail
)
echo  [OK] BSIPA

if not exist "%BSDIR%\Plugins\ChatPlexSDK_BS.dll" (
    echo  [X] BeatSaberPlus is missing: Plugins\ChatPlexSDK_BS.dll was not found.
    echo      See "Install BeatSaberPlus" in README.md.
    goto :fail
)
echo  [OK] BeatSaberPlus core  ChatPlexSDK_BS.dll

if exist "%BSDIR%\Plugins\BeatSaberPlus_ChatRequest.dll" (
    echo  [OK] BeatSaberPlus       ChatRequest module
) else (
    echo  [!]  BeatSaberPlus_ChatRequest.dll is not in Plugins. The mod builds, but requests
    echo       need it: copy it from the BeatSaberPlus zip into Plugins.
)

where dotnet >nul 2>nul
if errorlevel 1 (
    echo  [X] The .NET SDK is not installed. Install it with:
    echo          winget install Microsoft.DotNet.SDK.8
    echo      then open a NEW command prompt and run build.bat again.
    goto :fail
)
dotnet --list-sdks 2>nul | findstr /r "." >nul
if errorlevel 1 (
    echo  [X] Only the .NET runtime is installed, the SDK is needed to build. Install it with:
    echo          winget install Microsoft.DotNet.SDK.8
    echo      then open a NEW command prompt and run build.bat again.
    goto :fail
)
echo  [OK] .NET SDK

rem --- 3. Build and install ---------------------------------------------------

echo.
echo  Building...
echo.
dotnet build "%~dp0FluxerSongRequests\FluxerSongRequests.csproj" -c Release -nologo -v minimal -p:BeatSaberDir="%BSDIR%"
if errorlevel 1 (
    echo.
    echo  [X] Build failed, see the errors above.
    echo      If a file is "in use by another process", close Beat Saber and run build.bat again.
    goto :fail
)

echo.
echo  [OK] Installed: %BSDIR%\Plugins\FluxerSongRequests.dll
echo.
echo  Next: start Beat Saber, open BeatSaber+ ^> Settings ^> Chat Request, press the
echo  web configuration button and fill in the Fluxer Settings card. See README.md.
echo.
exit /b 0

:fail
echo.
exit /b 1

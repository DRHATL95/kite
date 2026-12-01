@echo off
rem Loads the VS x64 environment, then runs build-ffmpeg-msvc.sh inside MSYS2.
rem Usage: build-ffmpeg-msvc.cmd <tarball> <prefix>     (both as /c/... MSYS paths)
rem MSYS2 root: %MSYS_ROOT%, default C:\msys64 (preinstalled on GitHub's windows-latest).
setlocal
if not defined MSYS_ROOT set "MSYS_ROOT=C:\msys64"
rem vswhere goes on PATH, unquoted: cmd /c mangles a quoted command whose path holds "(x86)".
set "PATH=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer;%PATH%"
for /f "usebackq delims=" %%i in (`vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS=%%i"
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" || exit /b 1
set MSYS2_PATH_TYPE=inherit
set MSYSTEM=MSYS
set CHERE_INVOKING=1
rem Build tools the script needs; pacman checks the MSYS2 keyring signatures. Log the versions.
set "PACKAGES=make nasm diffutils pkgconf"
"%MSYS_ROOT%\usr\bin\bash.exe" -lc "pacman -S --noconfirm --needed %PACKAGES%" || exit /b 1
"%MSYS_ROOT%\usr\bin\bash.exe" -lc "pacman -Q %PACKAGES%" || exit /b 1
"%MSYS_ROOT%\usr\bin\bash.exe" -l "%~dp0build-ffmpeg-msvc.sh" %1 %2

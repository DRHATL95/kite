@echo off
rem THROWAWAY Phase 0 spike 2. Loads the VS x64 environment, then runs the build in MSYS2.
rem Usage: build-ffmpeg-msvc.cmd <tarball> <prefix>     (both as /c/... MSYS paths)
setlocal
set "MSYS=C:\Dev\Tools\msys64"
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS=%%i"
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" || exit /b 1
set MSYS2_PATH_TYPE=inherit
set MSYSTEM=MSYS
set CHERE_INVOKING=1
"%MSYS%\usr\bin\bash.exe" -l "%~dp0build-ffmpeg-msvc.sh" %1 %2

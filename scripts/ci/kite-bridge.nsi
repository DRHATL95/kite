; Kite 1.x -> 2.0 bridge: the file a 1.x install downloads as its "update" to 2.0.
;
;   makensis /DSETUP=<Velopack Setup.exe> /DOUT=<bridge exe> [/DOLD_DIR=<dir>] [/DAPP_EXE=<name>] kite-bridge.nsi
;
; Why not hand 1.x the Velopack Setup.exe directly: 2.0 installs to %LocalAppData%\io.github.drhatl95.kite,
; and 1.x already keeps its WebView2 profile and logs there. Velopack's setup then reports "Kite is already
; installed ... try repairing it" (wording compiled into it), and fails if the folder cannot be renamed within
; ~4 s while 1.x's WebView2 processes are still closing. This empties the folder first, then runs the setup.
;
; 1.x's updater starts it as `<this> /P /UPDATE /R /ARGS ...` (tauri-plugin-updater), unelevated; the
; switches are ignored. It never elevates, so the per-machine 1.x install itself is left in place.
; It deletes only OLD_DIR (1.x's cache and logs). 1.x settings and sign-in live elsewhere and are not touched.
Unicode true

!ifndef SETUP
  !error "pass /DSETUP=<path to the Velopack Setup.exe>"
!endif
!ifndef OUT
  !error "pass /DOUT=<path of the bridge exe to write>"
!endif
!ifndef OLD_DIR
  !define OLD_DIR "$LOCALAPPDATA\io.github.drhatl95.kite"
!endif
; Velopack names the start stub in the install folder after --packTitle, not after --mainExe.
!ifndef APP_EXE
  !define APP_EXE "Kite.exe"
!endif

Name "Kite"
OutFile "${OUT}"
RequestExecutionLevel user
SilentInstall silent
SetCompress off ; the payload is already compressed

Section
  ; 2.0 is already here (1.x was started again after the move and offered the update again):
  ; emptying the folder now would delete 2.0. Start it instead.
  IfFileExists "${OLD_DIR}\Update.exe" 0 +3
    Exec '"${OLD_DIR}\${APP_EXE}"'
    Quit

  RMDir /r "${OLD_DIR}.kite1" ; left by a run that was interrupted
  StrCpy $0 0
  wait:
    IfFileExists "${OLD_DIR}\*.*" 0 install
    ; A folder with an open file in it cannot be renamed, so a rename that works means 1.x has let go.
    ClearErrors
    Rename "${OLD_DIR}" "${OLD_DIR}.kite1"
    IfErrors 0 moved
    IntOp $0 $0 + 1
    IntCmp $0 60 giveup ; 60 x 500 ms
    Sleep 500
    Goto wait
  moved:
    RMDir /r "${OLD_DIR}.kite1"
    Goto install
  giveup:
    ; Nothing was changed: 1.x is intact and offers the update again on its next start.
    MessageBox MB_OK|MB_ICONEXCLAMATION "Kite could not be updated because the old version is still running.$\n$\nClose Kite completely (check the system tray), start it again and install the update."
    SetErrorLevel 1
    Quit
  install:
    InitPluginsDir
    File "/oname=$PLUGINSDIR\KiteSetup.exe" "${SETUP}"
    ExecWait '"$PLUGINSDIR\KiteSetup.exe"' $1
    SetErrorLevel $1
SectionEnd

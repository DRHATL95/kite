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
; switches are ignored. It deletes only OLD_DIR (1.x's cache and logs). 1.x settings and sign-in live
; elsewhere and are not touched.
;
; Once 2.0 is installed it also removes the per-machine 1.x install (Program Files\Kite). Left in place, its
; "Kite" Start menu entry sits next to 2.0's under the same name; starting it runs 1.x, which offers the 2.0
; update again, every time. The bridge itself never elevates: it starts 1.x's own uninstaller, which asks
; Windows for admin rights (one UAC prompt). Always /S: interactive, that uninstaller offers "Delete the
; application data", which removes %LocalAppData%\io.github.drhatl95.kite (now 2.0's install folder) and
; %AppData%\io.github.drhatl95.kite (settings). Silent, it keeps both and deletes only the shortcuts that
; point into its own folder. Declining the UAC prompt changes nothing; 1.x offers the update again later.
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

!include LogicLib.nsh

; Tauri's perMachine uninstall key for the 1.x product name, in the 64-bit view.
!define OLD_UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Kite"

Function RemoveKite1
  SetRegView 64
  ReadRegStr $R0 HKLM "${OLD_UNINSTKEY}" "DisplayVersion"
  ReadRegStr $R1 HKLM "${OLD_UNINSTKEY}" "UninstallString"
  SetRegView lastused
  StrCpy $R2 $R0 2
  ${If} $R2 != "1."
    Return ; no 1.x install, or the key is not 1.x's
  ${EndIf}
  ; Tauri quotes the path: "C:\Program Files\Kite\uninstall.exe"
  StrCpy $R2 $R1 1
  ${If} $R2 == '"'
    StrCpy $R1 $R1 "" 1
    StrCpy $R1 $R1 -1
  ${EndIf}
  ${IfNot} ${FileExists} "$R1"
    Return
  ${EndIf}
  MessageBox MB_OKCANCEL|MB_ICONINFORMATION "Kite 2.0 is installed. The old Kite $R0 is still installed next to it, and starting it is what keeps offering this update.$\n$\nRemove Kite $R0 now? Windows will ask for permission. Your settings and sign-in are kept." IDCANCEL done
  ; ShellExecute, not CreateProcess: the uninstaller requires admin, and only ShellExecute raises the UAC prompt.
  ExecShell "open" "$R1" "/S"
  done:
FunctionEnd

Section
  ; 2.0 is already here (1.x was started again after the move and offered the update again):
  ; emptying the folder now would delete 2.0. Remove the 1.x install that was started, then start 2.0.
  ${If} ${FileExists} "${OLD_DIR}\Update.exe"
    Call RemoveKite1
    Exec '"${OLD_DIR}\${APP_EXE}"'
    Quit
  ${EndIf}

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
    ${If} $1 == 0
    ${AndIf} ${FileExists} "${OLD_DIR}\Update.exe"
      Call RemoveKite1
    ${EndIf}
    SetErrorLevel $1
SectionEnd

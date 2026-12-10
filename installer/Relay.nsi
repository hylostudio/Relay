; Relay NSIS installer.
; Build through the root build.py script; output is dist\Relay-Setup-<version>.exe.
; Default installation is per-user and does not require administrator rights.

!ifndef APP_VERSION
  !define APP_VERSION "1.0.0"
!endif
!ifndef APP_VERSION_NUM
  !define APP_VERSION_NUM "1.0.0.0"
!endif
!ifndef ROOT
  !define ROOT ".."
!endif
!ifndef INCLUDE_HEADSETCONTROL
  !define INCLUDE_HEADSETCONTROL 0
!endif

Unicode true
ManifestDPIAware true
RequestExecutionLevel user

!define APP_NAME "Relay"
!define APP_PUBLISHER "Relay contributors"
!define APP_KEY "Software\Relay"
!define RUN_KEY "Software\Microsoft\Windows\CurrentVersion\Run"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Relay"

Name "${APP_NAME} ${APP_VERSION}"
BrandingText "${APP_NAME} ${APP_VERSION}"
OutFile "${ROOT}\dist\Relay-Setup-${APP_VERSION}.exe"
InstallDir "$LOCALAPPDATA\Programs\Relay"
InstallDirRegKey HKCU "${APP_KEY}" "InstallDir"

; The manager is published as a self-contained .NET single-file executable.
; zlib is substantially quicker to package than maximum LZMA compression.
SetCompressor /SOLID zlib

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"
!insertmacro GetParameters
!insertmacro GetOptions

!define MUI_ICON "${ROOT}\res\app.ico"
!define MUI_UNICON "${ROOT}\res\app.ico"
!define MUI_ABORTWARNING
; "Open Relay now" starts the app through Explorer (LaunchApp below), not as a child of Setup:
; started straight from the installer it inherited Setup's 32-bit process environment and was ended
; together with it, so it closed (or looked like Setup crashed) right after Finish.
!define MUI_FINISHPAGE_RUN ""
!define MUI_FINISHPAGE_RUN_TEXT "Open Relay now"
!define MUI_FINISHPAGE_RUN_FUNCTION LaunchApp

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "${ROOT}\LICENSE"
!insertmacro MUI_PAGE_COMPONENTS
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE DirLeave
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

VIProductVersion "${APP_VERSION_NUM}"
VIAddVersionKey "ProductName" "${APP_NAME}"
VIAddVersionKey "CompanyName" "${APP_PUBLISHER}"
VIAddVersionKey "FileDescription" "${APP_NAME} Setup"
VIAddVersionKey "FileVersion" "${APP_VERSION}"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "LegalCopyright" "${APP_PUBLISHER}"

; --- Shared process and registry helpers --------------------------------------
!macro DefineHelpers PREFIX
Function ${PREFIX}QuitRunningApp
  ; Ask the monitor to exit gracefully first, then close any remaining manager UI.
  ${If} ${FileExists} "$INSTDIR\Relay.Tray.exe"
    nsExec::ExecToLog '"$INSTDIR\Relay.Tray.exe" --quit'
    Pop $0
  ${EndIf}
  ; Also stop the background process if it came from an older install folder.
  nsExec::ExecToLog '"$SYSDIR\taskkill.exe" /F /T /IM Relay.Tray.exe'
  Pop $0
  nsExec::ExecToLog '"$SYSDIR\taskkill.exe" /F /T /IM Relay.exe'
  Pop $0
  nsExec::ExecToLog '"$SYSDIR\taskkill.exe" /F /T /IM Relay.Manager.exe'
  Pop $0
  Sleep 350
FunctionEnd

; Remove only an autostart value that points at the installed copy. A portable
; copy's startup value is not touched unless it is the path known to this install.
Function ${PREFIX}RemoveOwnAutostart
  ReadRegStr $0 HKCU "${RUN_KEY}" "Relay"
  StrCpy $1 '$\"$INSTDIR\Relay.Tray.exe$\"'
  ${If} $0 == $1
    DeleteRegValue HKCU "${RUN_KEY}" "Relay"
  ${EndIf}
  ; Background manager (flyouts / lighting restore), added from the Flyouts page.
  ReadRegStr $0 HKCU "${RUN_KEY}" "Relay.Manager"
  StrCpy $1 '$\"$INSTDIR\Relay.exe$\" --background'
  ${If} $0 == $1
    DeleteRegValue HKCU "${RUN_KEY}" "Relay.Manager"
  ${EndIf}
FunctionEnd

!macroend
!insertmacro DefineHelpers ""
!insertmacro DefineHelpers "un."

; --- Install sections ----------------------------------------------------------
Section "Relay" SecMain
  SectionIn RO
  SetRegView 64
  SetShellVarContext current
  DetailPrint "Closing any running Relay instance..."
  Call QuitRunningApp

  ; Remove a prior startup registration only when it belongs to the previous
  ; install path recorded by this installer. Portable installations are kept.
  ReadRegStr $0 HKCU "${RUN_KEY}" "Relay"
  ReadRegStr $1 HKCU "${APP_KEY}" "InstallDir"
  StrCpy $2 '$\"$INSTDIR\Relay.Tray.exe$\"'
  ${If} $0 == $2
    DeleteRegValue HKCU "${RUN_KEY}" "Relay"
  ${EndIf}
  StrCpy $2 '$\"$1\Relay.Tray.exe$\"'
  ${If} $1 != ""
  ${AndIf} $0 == $2
    DeleteRegValue HKCU "${RUN_KEY}" "Relay"
  ${EndIf}

  DetailPrint "Installing Relay files..."
  SetOutPath "$INSTDIR"
  SetOverwrite on
  File "${ROOT}\Relay.Tray.exe"
  File /r "${ROOT}\build\manager\*.*"
  !if ${INCLUDE_HEADSETCONTROL} == 1
    File "${ROOT}\third_party\headsetcontrol\headsetcontrol.exe"
  !endif
  File /oname=LICENSE.txt "${ROOT}\LICENSE"
  File "${ROOT}\installer\THIRD_PARTY_NOTICES.txt"

  WriteRegStr HKCU "${APP_KEY}" "InstallDir" "$INSTDIR"
  CreateDirectory "$SMPROGRAMS\Relay"
  CreateShortcut "$SMPROGRAMS\Relay\Relay.lnk" "$INSTDIR\Relay.exe" "" "$INSTDIR\Relay.exe" 0
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\Relay\Uninstall Relay.lnk" "$INSTDIR\Uninstall.exe"

  ; Windows Settings > Apps > Installed apps registration (per-user).
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "Relay"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "${APP_PUBLISHER}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\Relay.exe"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '$\"$INSTDIR\Uninstall.exe$\" /S'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
SectionEnd

Section /o "Start Relay when I sign in to Windows" SecAutostart
  WriteRegStr HKCU "${RUN_KEY}" "Relay" '$\"$INSTDIR\Relay.Tray.exe$\"'
SectionEnd

Section /o "Create a desktop shortcut" SecDesktop
  CreateShortcut "$DESKTOP\Relay.lnk" "$INSTDIR\Relay.exe" "" "$INSTDIR\Relay.exe" 0
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} "Relay manager, device inventory and supported peripheral integrations."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecAutostart} "Starts the Relay background monitor when you sign in to Windows."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "Adds a Relay shortcut to your desktop."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

; --- Installer callbacks -------------------------------------------------------
Function .onInit
  ; The tray process and WPF manager are x64; keep installer registry access in
  ; the same 64-bit view so the app and Windows Settings see identical entries.
  SetRegView 64
  ; Preserve the startup checkbox when upgrading the same registered installation.
  ReadRegStr $0 HKCU "${RUN_KEY}" "Relay"
  ReadRegStr $1 HKCU "${APP_KEY}" "InstallDir"
  ; Match both the current default folder (for migration from the older Inno build)
  ; and the last folder saved by this NSIS installer.
  StrCpy $2 '$\"$INSTDIR\Relay.Tray.exe$\"'
  ${If} $0 == $2
    SectionSetFlags ${SecAutostart} ${SF_SELECTED}
  ${Else}
    StrCpy $2 '$\"$1\Relay.Tray.exe$\"'
    ${If} $1 != ""
    ${AndIf} $0 == $2
      SectionSetFlags ${SecAutostart} ${SF_SELECTED}
    ${EndIf}
  ${EndIf}

  ; Optional switch for unattended deployments: Setup.exe /S /AUTOSTART
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/AUTOSTART" $R1
  ${IfNot} ${Errors}
    SectionSetFlags ${SecAutostart} ${SF_SELECTED}
  ${EndIf}
FunctionEnd

Function LaunchApp
  SetOutPath "$INSTDIR"
  ; Same as opening it from the Start menu: a normal (not elevated) process of the signed-in user.
  ${If} ${FileExists} "$WINDIR\explorer.exe"
    Exec '"$WINDIR\explorer.exe" "$INSTDIR\Relay.exe"'
  ${Else}
    ExecShell "open" "$INSTDIR\Relay.exe"
  ${EndIf}
FunctionEnd

Function un.onInit
  SetRegView 64
FunctionEnd

Function DirLeave
  ClearErrors
  CreateDirectory "$INSTDIR"
  FileOpen $0 "$INSTDIR\~relay-write-test.tmp" w
  ${If} ${Errors}
    MessageBox MB_OK|MB_ICONEXCLAMATION "Your account cannot write to:$\r$\n$INSTDIR$\r$\n$\r$\nChoose a folder that your Windows account can modify."
    Abort
  ${EndIf}
  FileClose $0
  Delete "$INSTDIR\~relay-write-test.tmp"
FunctionEnd

; --- Uninstaller ---------------------------------------------------------------
Section "Uninstall"
  SetRegView 64
  SetShellVarContext current
  DetailPrint "Closing Relay..."
  Call un.QuitRunningApp
  Call un.RemoveOwnAutostart

  Delete "$SMPROGRAMS\Relay\Relay.lnk"
  Delete "$SMPROGRAMS\Relay\Uninstall Relay.lnk"
  RMDir "$SMPROGRAMS\Relay"
  Delete "$DESKTOP\Relay.lnk"

  ; Keep the user's app preferences under HKCU\Software\Relay. Only the
  ; installer-owned InstallDir value and Add/Remove Programs entry are removed.
  ReadRegStr $0 HKCU "${APP_KEY}" "InstallDir"
  ${If} $0 == "$INSTDIR"
    DeleteRegValue HKCU "${APP_KEY}" "InstallDir"
  ${EndIf}
  DeleteRegKey HKCU "${UNINSTALL_KEY}"

  ; All files in this directory were placed by this installer.
  RMDir /r "$INSTDIR"
SectionEnd

; Relaunch only after a successful automatic installation.
Function .onInstSuccess
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/RELAYUPDATE" $R1
  ${IfNot} ${Errors}
    Call LaunchApp
  ${EndIf}
FunctionEnd

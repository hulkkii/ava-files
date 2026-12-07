; Per-user Windows installer for Ava Files. Build it with: dotnet msbuild eng/installer.proj
; Defines passed by installer.proj: VERSION (1.4.0), VERSION_QUAD (1.4.0.0), PUBLISH_DIR, OUT_FILE.
;
; Other apps can detect an installed Ava Files through any of these:
;   - the `ava-files` command on the user PATH (bin\ava-files.cmd), as editors such as VS Code expose `code`
;   - HKCU\Software\Microsoft\Windows\CurrentVersion\App Paths\ava-files.exe, whose default value is the executable
;   - HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\AvaFiles, with InstallLocation and DisplayVersion
; Run `ava-files <folder>` to open a folder, or `ava-files <file>` to open its folder with the file selected.

Unicode true
ManifestDPIAware true
SetCompressor /SOLID lzma
RequestExecutionLevel user

!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "LogicLib.nsh"
!include "Sections.nsh"

!define PRODUCT "Ava Files"
!define EXE "AvaFiles.Desktop.exe"
!define UNINSTALLER "Uninstall Ava Files.exe"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\AvaFiles"
!define APP_PATHS_KEY "Software\Microsoft\Windows\CurrentVersion\App Paths\ava-files.exe"
!define VERB_KEY "shell\AvaFiles"
; Keep this read-only lookup in sync with WindowsWinEShortcut. The app owns all writes.
!define WIN_E_KEY "Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\opennewwindow\command"
!define POWERSHELL "$SYSDIR\WindowsPowerShell\v1.0\powershell.exe"

Name "${PRODUCT}"
OutFile "${OUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\${PRODUCT}"
BrandingText "${PRODUCT} ${VERSION}"

VIProductVersion "${VERSION_QUAD}"
VIAddVersionKey "ProductName" "${PRODUCT}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "FileDescription" "${PRODUCT} Setup"
VIAddVersionKey "LegalCopyright" ""

!define MUI_ICON "..\..\src\AvaFiles.Desktop\Assets\ava-files.ico"
!define MUI_UNICON "..\..\src\AvaFiles.Desktop\Assets\ava-files.ico"
!define MUI_ABORTWARNING
!define MUI_COMPONENTSPAGE_NODESC
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Open ${PRODUCT}"

!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

; The app must be closed before its files can be replaced or removed. A running executable cannot be opened for writing.
!macro WaitForAppToClose
  ${Do}
    ${IfNot} ${FileExists} "$INSTDIR\${EXE}"
      ${Break}
    ${EndIf}
    ClearErrors
    FileOpen $0 "$INSTDIR\${EXE}" a
    ${IfNot} ${Errors}
      FileClose $0
      ${Break}
    ${EndIf}
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "Close ${PRODUCT} to continue, then select Retry." /SD IDCANCEL IDRETRY +2
    Abort
  ${Loop}
!macroend

!macro RegisterFolderVerb CLASS
  WriteRegStr HKCU "Software\Classes\${CLASS}\${VERB_KEY}" "" "Open in ${PRODUCT}"
  WriteRegStr HKCU "Software\Classes\${CLASS}\${VERB_KEY}" "Icon" "$INSTDIR\${EXE},0"
  WriteRegStr HKCU "Software\Classes\${CLASS}\${VERB_KEY}\command" "" '"$INSTDIR\${EXE}" "%V"'
!macroend

!macro SetWinE ACTION
  ClearErrors
  ExecWait '"$INSTDIR\${EXE}" --${ACTION}-win-e' $0
  ${If} ${Errors}
    StrCpy $0 1
  ${EndIf}
!macroend

Section "${PRODUCT}" SecApp
  SectionIn RO
  !insertmacro WaitForAppToClose
  ; Replace an earlier version cleanly. Only a folder that holds this product's uninstaller is cleared.
  ${If} ${FileExists} "$INSTDIR\${UNINSTALLER}"
    RMDir /r "$INSTDIR"
  ${EndIf}

  SetOutPath "$INSTDIR"
  File /r "${PUBLISH_DIR}\*.*"
  SetOutPath "$INSTDIR\bin"
  File "ava-files.cmd"
  SetOutPath "$INSTDIR\tools"
  File "user-path.ps1"
  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\${UNINSTALLER}"

  CreateShortcut "$SMPROGRAMS\${PRODUCT}.lnk" "$INSTDIR\${EXE}" "" "$INSTDIR\${EXE}" 0 SW_SHOWNORMAL "" "Keyboard-first file explorer"

  WriteRegStr HKCU "${APP_PATHS_KEY}" "" "$INSTDIR\${EXE}"
  WriteRegStr HKCU "${APP_PATHS_KEY}" "Path" "$INSTDIR"
  WriteRegStr HKCU "Software\Classes\Applications\${EXE}" "FriendlyAppName" "${PRODUCT}"

  ; Set the material on a fresh install and keep any preference left by an earlier install.
  ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "InstallLocation"
  ${If} $0 == ""
  ${AndIfNot} ${FileExists} "$LOCALAPPDATA\AvaFiles\material.txt"
    CreateDirectory "$LOCALAPPDATA\AvaFiles"
    ClearErrors
    FileOpen $0 "$LOCALAPPDATA\AvaFiles\material.txt" w
    ${IfNot} ${Errors}
      FileWrite $0 "acrylic"
      FileClose $0
    ${EndIf}
  ${EndIf}

  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "${PRODUCT}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\${EXE},0"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "URLInfoAbout" "https://github.com/hulkkii/ava-files"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\${UNINSTALLER}"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\${UNINSTALLER}" /S'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" $0
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1

  DetailPrint "Adding the ava-files command to your PATH…"
  nsExec::ExecToLog '"${POWERSHELL}" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$INSTDIR\tools\user-path.ps1" -Action Add -Folder "$INSTDIR\bin"'
  Pop $0
  ${If} $0 != 0
    DetailPrint "The ava-files command was not added to PATH ($0). Add $INSTDIR\bin to PATH to use it."
  ${EndIf}
  SendMessage ${HWND_BROADCAST} ${WM_SETTINGCHANGE} 0 "STR:Environment" /TIMEOUT=5000
SectionEnd

Section "Add $\"Open in ${PRODUCT}$\" to Explorer's folder menu" SecExplorer
  !insertmacro RegisterFolderVerb "Directory"
  !insertmacro RegisterFolderVerb "Directory\Background"
  !insertmacro RegisterFolderVerb "Drive"
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
SectionEnd

Section /o "Desktop shortcut" SecDesktop
  CreateShortcut "$DESKTOP\${PRODUCT}.lnk" "$INSTDIR\${EXE}"
SectionEnd

Section /o "Open ${PRODUCT} with Win+E" SecWinE
  !insertmacro SetWinE enable
  ${If} $0 == 2
    MessageBox MB_OK|MB_ICONEXCLAMATION "Another app has a Win+E override. Turn it off there, then enable Win+E from the Ava Files View menu." /SD IDOK
  ${ElseIf} $0 != 0
    MessageBox MB_OK|MB_ICONEXCLAMATION "Setup could not enable Win+E. You can try again from the Ava Files View menu." /SD IDOK
  ${EndIf}
SectionEnd

Section -ApplyWinEChoice
  ${IfNot} ${SectionIsSelected} ${SecWinE}
    !insertmacro SetWinE disable
    ${If} $0 != 0
      MessageBox MB_OK|MB_ICONEXCLAMATION "Setup could not turn off Win+E. You can try again from the Ava Files View menu." /SD IDOK
    ${EndIf}
  ${EndIf}
SectionEnd

Function .onInit
  ; Reinstall into the folder an earlier version used, unless /D chose another.
  ReadRegStr $0 HKCU "${UNINSTALL_KEY}" "InstallLocation"
  ${If} $0 != ""
  ${AndIf} $INSTDIR == "$LOCALAPPDATA\Programs\${PRODUCT}"
    StrCpy $INSTDIR $0
  ${EndIf}
  ; Keep the Explorer menu choice from the earlier install.
  ${If} $0 != ""
    ReadRegStr $1 HKCU "Software\Classes\Directory\${VERB_KEY}\command" ""
    ${If} $1 == ""
      SectionSetFlags ${SecExplorer} 0
    ${EndIf}
  ${EndIf}
  ; Keep an existing Ava Files registration selected on upgrades, including silent upgrades.
  SetRegView 64
  ReadRegStr $1 HKCU "${WIN_E_KEY}" ""
  ${If} $1 == '"$INSTDIR\${EXE}"'
    ClearErrors
    ReadRegStr $1 HKCU "${WIN_E_KEY}" "DelegateExecute"
    ${IfNot} ${Errors}
    ${AndIf} $1 == ""
      !insertmacro SelectSection ${SecWinE}
    ${EndIf}
  ${EndIf}
  SetRegView 32
FunctionEnd

Section "Uninstall"
  !insertmacro WaitForAppToClose
  ${If} ${FileExists} "$INSTDIR\${EXE}"
    !insertmacro SetWinE disable
    ${If} $0 != 0
      MessageBox MB_OK|MB_ICONEXCLAMATION "Uninstall could not turn off Win+E. Turn it off from the Ava Files View menu and try again." /SD IDOK
      SetErrorLevel 1
      Abort
    ${EndIf}
  ${EndIf}
  ${If} ${FileExists} "$INSTDIR\tools\user-path.ps1"
    nsExec::ExecToLog '"${POWERSHELL}" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$INSTDIR\tools\user-path.ps1" -Action Remove -Folder "$INSTDIR\bin"'
    Pop $0
    SendMessage ${HWND_BROADCAST} ${WM_SETTINGCHANGE} 0 "STR:Environment" /TIMEOUT=5000
  ${EndIf}

  DeleteRegKey HKCU "Software\Classes\Directory\${VERB_KEY}"
  DeleteRegKey HKCU "Software\Classes\Directory\Background\${VERB_KEY}"
  DeleteRegKey HKCU "Software\Classes\Drive\${VERB_KEY}"
  DeleteRegKey HKCU "Software\Classes\Applications\${EXE}"
  DeleteRegKey HKCU "${APP_PATHS_KEY}"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'

  Delete "$SMPROGRAMS\${PRODUCT}.lnk"
  Delete "$DESKTOP\${PRODUCT}.lnk"
  ; Settings and pins stay in %LOCALAPPDATA%\AvaFiles, so a reinstall keeps them.
  RMDir /r "$INSTDIR"
SectionEnd

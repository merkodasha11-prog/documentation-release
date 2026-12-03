Unicode true
!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "LogicLib.nsh"

Name "Выпуск документации ${APP_VERSION}"
OutFile "${OUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\ReleaseBuilder"
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 32
BrandingText "Выпуск документации"
Icon "${APP_DIR}\ReleaseBuilder.ico"
UninstallIcon "${APP_DIR}\ReleaseBuilder.ico"
VIProductVersion "${APP_VERSION}.0"
VIAddVersionKey /LANG=1049 "ProductName" "Выпуск документации"
VIAddVersionKey /LANG=1049 "FileDescription" "Установщик приложения «Выпуск документации»"
VIAddVersionKey /LANG=1049 "FileVersion" "${APP_VERSION}"
VIAddVersionKey /LANG=1049 "LegalCopyright" "Выпуск документации"

!define MUI_ABORTWARNING
!define MUI_ICON "${APP_DIR}\ReleaseBuilder.ico"
!define MUI_UNICON "${APP_DIR}\ReleaseBuilder.ico"
!define MUI_WELCOMEPAGE_TITLE "Выпуск документации ${APP_VERSION}"
!define MUI_WELCOMEPAGE_TEXT "Печать документов, сборка томов и комплектов в PDF, подготовка архива передачи.$\r$\n$\r$\nПриложение устанавливается для текущего пользователя. Для печати нужны Microsoft Word, Excel и AutoCAD 2024."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\ReleaseBuilder.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Запустить «Выпуск документации»"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Russian"

Var TestMode
Var Parameters

!macro SaveShortcutTime Path Section
 GetFileTime "${Path}" $0 $1
 WriteINIStr "$INSTDIR\.shortcuts.ini" "${Section}" "High" "$0"
 WriteINIStr "$INSTDIR\.shortcuts.ini" "${Section}" "Low" "$1"
!macroend

!macro DeleteOwnedShortcut Path Section
 ReadINIStr $0 "$INSTDIR\.shortcuts.ini" "${Section}" "High"
 ReadINIStr $1 "$INSTDIR\.shortcuts.ini" "${Section}" "Low"
 ClearErrors
 GetFileTime "${Path}" $2 $3
 ${IfNot} ${Errors}
 ${AndIf} $0 == $2
 ${AndIf} $1 == $3
  Delete "${Path}"
 ${EndIf}
!macroend

Function .onInit
 SetShellVarContext current
 SetRegView 64
 StrCpy $TestMode "0"
 ${GetParameters} $Parameters
 ClearErrors
 ${GetOptions} $Parameters "/TESTMODE" $0
 IfErrors +2
 StrCpy $TestMode "1"
FunctionEnd

Section "Приложение"
 SetOutPath "$INSTDIR"
 File "${APP_DIR}\ReleaseBuilder.exe"
 File "${APP_DIR}\ReleaseBuilder.ico"
 SetOutPath "$INSTDIR\Лицензии"
 File "${APP_DIR}\Лицензии\PDFsharp-MIT.txt"
 File "${APP_DIR}\Лицензии\PdfPig-Apache-2.0.txt"
 File "${APP_DIR}\Лицензии\ReleaseBuilder-MIT.txt"
 SetOutPath "$INSTDIR"
 WriteUninstaller "$INSTDIR\Удалить приложение.exe"
 FileOpen $0 "$INSTDIR\.releasebuilder-install" w
 FileWrite $0 "ReleaseBuilderInstaller-1"
 FileClose $0
 StrCmp $TestMode "1" test_install normal_install
 test_install:
  FileOpen $0 "$INSTDIR\.test-install" w
  FileWrite $0 "Test installation without shortcuts or registry entries"
  FileClose $0
  Goto install_done
 normal_install:
  Delete "$INSTDIR\.test-install"
  CreateShortcut "$DESKTOP\Выпуск документации.lnk" "$INSTDIR\ReleaseBuilder.exe" "" "$INSTDIR\ReleaseBuilder.ico"
  !insertmacro SaveShortcutTime "$DESKTOP\Выпуск документации.lnk" "Desktop"
  CreateDirectory "$SMPROGRAMS\Выпуск документации"
  CreateShortcut "$SMPROGRAMS\Выпуск документации\Выпуск документации.lnk" "$INSTDIR\ReleaseBuilder.exe" "" "$INSTDIR\ReleaseBuilder.ico"
  !insertmacro SaveShortcutTime "$SMPROGRAMS\Выпуск документации\Выпуск документации.lnk" "App"
  CreateShortcut "$SMPROGRAMS\Выпуск документации\Удалить приложение.lnk" "$INSTDIR\Удалить приложение.exe"
  !insertmacro SaveShortcutTime "$SMPROGRAMS\Выпуск документации\Удалить приложение.lnk" "Uninstall"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ReleaseBuilder" "DisplayName" "Выпуск документации"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ReleaseBuilder" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ReleaseBuilder" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ReleaseBuilder" "UninstallString" '$\"$INSTDIR\Удалить приложение.exe$\"'
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ReleaseBuilder" "DisplayIcon" "$INSTDIR\ReleaseBuilder.ico"
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ReleaseBuilder" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ReleaseBuilder" "NoRepair" 1
 install_done:
SectionEnd

Function un.onInit
 SetShellVarContext current
 SetRegView 64
 IfFileExists "$INSTDIR\.releasebuilder-install" +3
  MessageBox MB_ICONSTOP "Не удалось подтвердить папку приложения. Удаление остановлено."
  Abort
 StrCpy $TestMode "0"
 IfFileExists "$INSTDIR\.test-install" 0 +2
 StrCpy $TestMode "1"
FunctionEnd

Section "Uninstall"
 ; Delete only files installed by this package, never the directory recursively.
 Delete "$INSTDIR\ReleaseBuilder.exe"
 Delete "$INSTDIR\ReleaseBuilder.ico"
 Delete "$INSTDIR\Лицензии\PDFsharp-MIT.txt"
 Delete "$INSTDIR\Лицензии\PdfPig-Apache-2.0.txt"
 Delete "$INSTDIR\Лицензии\ReleaseBuilder-MIT.txt"
 RMDir "$INSTDIR\Лицензии"
 Delete "$INSTDIR\Удалить приложение.exe"
 Delete "$INSTDIR\.releasebuilder-install"
 Delete "$INSTDIR\.test-install"
 StrCmp $TestMode "1" uninstall_done
 !insertmacro DeleteOwnedShortcut "$DESKTOP\Выпуск документации.lnk" "Desktop"
 !insertmacro DeleteOwnedShortcut "$SMPROGRAMS\Выпуск документации\Выпуск документации.lnk" "App"
 !insertmacro DeleteOwnedShortcut "$SMPROGRAMS\Выпуск документации\Удалить приложение.lnk" "Uninstall"
 RMDir "$SMPROGRAMS\Выпуск документации"
 ReadRegStr $0 HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ReleaseBuilder" "InstallLocation"
 ${If} $0 == $INSTDIR
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\ReleaseBuilder"
 ${EndIf}
 uninstall_done:
 Delete "$INSTDIR\.shortcuts.ini"
 RMDir "$INSTDIR"
 ; User settings, source projects and issued PDF/ZIP files are outside INSTDIR.
SectionEnd

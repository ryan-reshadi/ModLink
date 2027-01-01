Unicode true
RequestExecutionLevel user
ManifestDPIAware true
SetCompressor /SOLID lzma
SetDateSave off
Name "ModLink"
BrandingText "ModLink ${APP_VERSION}"
VIProductVersion "${APP_VERSION}.0"
VIAddVersionKey "ProductName" "ModLink"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "FileVersion" "${APP_VERSION}.0"
VIAddVersionKey "FileDescription" "ModLink Setup"
VIAddVersionKey "LegalCopyright" "ModLink contributors"

; Test builds redirect every destination at compile time. The distributed
; installer has no command-line override for install or uninstall locations.
!ifdef FIXTURE
    OutFile "${FIXTURE}\ModLink-Setup.exe"
    !define APPDIR "${FIXTURE}\Programs\ModLink"
    !define DESK "${FIXTURE}\Desktop"
    !define MENU "${FIXTURE}\Start Menu"
    !define REGKEY "Software\ModLinkSetupTest-${TEST_ID}"
!else
    OutFile "..\out\ModLink-Setup.exe"
    !define APPDIR "$LOCALAPPDATA\Programs\ModLink"
    !define DESK "$DESKTOP"
    !define MENU "$SMPROGRAMS"
    !define REGKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\ModLink"
!endif

!include MUI2.nsh
!include FileFunc.nsh
!include WordFunc.nsh
!include Win\COM.nsh
!define MUI_ICON "ModLink.ico"
!define MUI_UNICON "ModLink.ico"
!define MUI_WELCOMEFINISHPAGE_BITMAP "..\out\wizard.bmp"
!define MUI_WELCOMEPAGE_TITLE "Install ModLink"
!define MUI_WELCOMEPAGE_TEXT "Setup will install ModLink ${APP_VERSION} for your Windows account and add shortcuts to your desktop and Start menu.$\r$\n$\r$\nClose ModLink before continuing. Your settings and Minecraft profiles will stay in place."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_TITLE "ModLink is ready"
!define MUI_FINISHPAGE_TEXT "Open ModLink from your desktop or Start menu. You can delete the setup file."
!define MUI_FINISHPAGE_RUN "$INSTDIR\ModLink.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Open ModLink"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

!macro StopSetup MESSAGE
    MessageBox MB_OK|MB_ICONSTOP "${MESSAGE}" /SD IDOK
    SetErrorLevel 1
    Abort
!macroend

; Recognize the product metadata from the C# compiler and this installer
; before replacing or removing an existing file with the same name.
!macro CheckProduct NAME LANG
    StrCpy $5 "$INSTDIR\${NAME}"
    ${If} ${FileExists} "$5"
        StrCpy $4 ""
        System::Call 'version::GetFileVersionInfoSizeW(w r5, *i 0)i.r0'
        ${If} $0 > 0
        ${AndIf} $0 < 1048576
            System::Alloc $0
            Pop $1
            System::Call 'version::GetFileVersionInfoW(w r5, i 0, i r0, p r1)i.r2'
            ${If} $2 != 0
                System::Call 'version::VerQueryValueW(p r1, w "\StringFileInfo\${LANG}\ProductName", *p.r3, *i 0)i.r2'
                ${If} $2 != 0
                    System::Call '*$3(&w8.r4)'
                ${EndIf}
            ${EndIf}
            System::Free $1
        ${EndIf}
        ${If} $4 != "ModLink"
            !insertmacro StopSetup "The file $5 does not belong to ModLink. Move it before continuing."
        ${EndIf}
    ${EndIf}
!macroend

; A copied uninstaller or /D argument must never select files elsewhere.
!macro SetAppDirectory
    SetShellVarContext current
    StrCpy $INSTDIR "${APPDIR}"
    System::Call 'kernel32::GetFileAttributesW(w "$INSTDIR")i.r0'
    ${If} $0 != -1
        IntOp $0 $0 & 0x400
        ${If} $0 != 0
            !insertmacro StopSetup "The ModLink application folder is a link. Use a local folder."
        ${EndIf}
    ${EndIf}
!macroend

Function .onInit
    !insertmacro SetAppDirectory
    ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
    ${If} $0 < 528040
        !insertmacro StopSetup "Install Microsoft .NET Framework 4.8 or later, then run ModLink Setup again."
    ${EndIf}
FunctionEnd

Function un.onInit
    !insertmacro SetAppDirectory
    ReadRegStr $0 HKCU "${REGKEY}" "InstallLocation"
    ${If} $0 != $INSTDIR
        !insertmacro StopSetup "This copy of ModLink is not registered for your Windows account."
    ${EndIf}
FunctionEnd

; Read without resolving or launching a shortcut. Keep unrelated links,
; including shortcuts a user has since redirected to a portable copy.
!macro ShortcutTarget PREFIX
Function ${PREFIX}ShortcutTarget
    StrCpy $4 ""
    !insertmacro ComHlpr_CreateInProcInstance ${CLSID_ShellLink} ${IID_IShellLink} r0 ""
    ${If} $0 P<> 0
        ${IUnknown::QueryInterface} $0 '("${IID_IPersistFile}",.r1)'
        ${If} $1 P<> 0
            ${IPersistFile::Load} $1 '("$5",0).r2'
            ${If} $2 = 0
                ${IShellLink::GetPath} $0 '(.r4,${NSIS_MAX_STRLEN},0,4)'
            ${EndIf}
            ${IUnknown::Release} $1 ""
        ${EndIf}
        ${IUnknown::Release} $0 ""
    ${EndIf}
FunctionEnd
!macroend
!insertmacro ShortcutTarget ""
!insertmacro ShortcutTarget "un."

!macro PickShortcut DIR DEST
    StrCpy $5 "${DIR}\ModLink.lnk"
    ${If} ${FileExists} "$5"
        Call ShortcutTarget
        ${If} $4 != "$INSTDIR\ModLink.exe"
            StrCpy $5 "${DIR}\ModLink (installed).lnk"
            ${If} ${FileExists} "$5"
                Call ShortcutTarget
                ${If} $4 != "$INSTDIR\ModLink.exe"
                    !insertmacro StopSetup "Both ModLink shortcut names in ${DIR} are taken. Rename one and retry."
                ${EndIf}
            ${EndIf}
        ${EndIf}
    ${EndIf}
    StrCpy ${DEST} "$5"
!macroend

Var DesktopLink
Var StartLink

Section "ModLink"
    !insertmacro PickShortcut "${DESK}" $DesktopLink
    !insertmacro PickShortcut "${MENU}" $StartLink
    !insertmacro CheckProduct "ModLink.exe" "000004b0"
    !insertmacro CheckProduct "Uninstall.exe" "040904b0"
    ${If} ${FileExists} "$INSTDIR\ModLink.exe"
        ${GetFileVersion} "$INSTDIR\ModLink.exe" $0
        ${If} $0 == ""
            !insertmacro StopSetup "An unrecognized file exists at $INSTDIR\ModLink.exe. Move it before installing."
        ${EndIf}
        ${VersionCompare} "$0" "${APP_VERSION}.0" $1
        ${If} $1 == 1
            !insertmacro StopSetup "A newer version of ModLink is already installed."
        ${EndIf}
        ${If} ${FileExists} "$INSTDIR\ModLink.exe.modlink-update"
            !insertmacro StopSetup "Open ModLink once to finish the previous update, then close it and retry."
        ${EndIf}
    ${EndIf}

    ; Extract beside the destination and swap only after extraction succeeds.
    ClearErrors
    SetOutPath "$INSTDIR"
    GetTempFileName $0 "$INSTDIR"
    IfErrors writeFailure
    File "/oname=$0" "..\out\ModLink.exe"
    IfErrors writeFailure
    System::Call 'kernel32::MoveFileExW(w r0, w "$INSTDIR\ModLink.exe", i 1)i.r1'
    ${If} $1 = 0
        Delete "$0"
        !insertmacro StopSetup "Close ModLink and check that you can write to $INSTDIR, then retry."
    ${EndIf}
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    IfErrors writeFailure
    WriteRegStr HKCU "${REGKEY}" "DisplayName" "ModLink"
    WriteRegStr HKCU "${REGKEY}" "DisplayVersion" "${APP_VERSION}"
    WriteRegStr HKCU "${REGKEY}" "DisplayIcon" "$INSTDIR\ModLink.exe,0"
    WriteRegStr HKCU "${REGKEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${REGKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegStr HKCU "${REGKEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
    WriteRegDWORD HKCU "${REGKEY}" "NoModify" 1
    WriteRegDWORD HKCU "${REGKEY}" "NoRepair" 1
    IfErrors writeFailure
    CreateShortcut "$StartLink" "$INSTDIR\ModLink.exe" "" "$INSTDIR\ModLink.exe" 0
    CreateShortcut "$DesktopLink" "$INSTDIR\ModLink.exe" "" "$INSTDIR\ModLink.exe" 0
    IfErrors writeFailure
    Goto done
writeFailure:
    !insertmacro StopSetup "Setup could not finish. Check write access to the app folder, desktop and Start menu, then run Setup again."
done:
SectionEnd

!macro RemoveShortcut PATH
    StrCpy $5 "${PATH}"
    ${If} ${FileExists} "$5"
        Call un.ShortcutTarget
        ${If} $4 == "$INSTDIR\ModLink.exe"
            Delete "$5"
        ${EndIf}
    ${EndIf}
!macroend

Section "Uninstall"
    !insertmacro CheckProduct "ModLink.exe" "000004b0"
    !insertmacro CheckProduct "Uninstall.exe" "040904b0"
    ClearErrors
    Delete "$INSTDIR\ModLink.exe"
    ${If} ${Errors}
        !insertmacro StopSetup "Close ModLink and try uninstalling again."
    ${EndIf}
    !insertmacro RemoveShortcut "${DESK}\ModLink.lnk"
    !insertmacro RemoveShortcut "${DESK}\ModLink (installed).lnk"
    !insertmacro RemoveShortcut "${MENU}\ModLink.lnk"
    !insertmacro RemoveShortcut "${MENU}\ModLink (installed).lnk"
    Delete "$INSTDIR\Uninstall.exe"
    DeleteRegKey HKCU "${REGKEY}"
    ; Never recurse. Keep user data, profiles and any unrelated files.
    RMDir "$INSTDIR"
SectionEnd

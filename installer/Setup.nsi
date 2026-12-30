Unicode true
RequestExecutionLevel user
ManifestDPIAware true
ManifestSupportedOS all
SetCompressor zlib
CRCCheck force
!include "MUI2.nsh"
!include "x64.nsh"
!include "WinVer.nsh"
!include "WordFunc.nsh"
!define APP "拾光 · Lumora"
!define PROTOCOL "Software\Classes\lumora"
!define LOCATION "$LOCALAPPDATA\Programs\Lumora"
!define UNKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Lumora.Windows"
!define LINK "${APP}.lnk"
Name "${APP}"
Caption "安装拾光 ${VERSION}"
UninstallCaption "卸载拾光"
BrandingText "Lumora  ${VERSION}   ·   Windows x64"
OutFile "${STAGE}\Lumora-Windows-${VERSION}-win-x64-Setup.exe"
InstallDir "${LOCATION}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${APP}"
VIAddVersionKey "CompanyName" "Lumora"
VIAddVersionKey "FileDescription" "拾光 Windows 安装程序"
VIAddVersionKey "FileVersion" "${VERSION}.0"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "Lumora"
; 嵌入安装包前签署卸载器，任何签名失败都中止构建。
!ifdef RELEASE
!uninstfinalize '"${PWSH}" -NoProfile -NonInteractive -File "${SIGNER}" -Thumbprint ${THUMB} -ReleaseProfile "${STAGE}\release-signing.json" -Path "%1"' = 0
!else
!uninstfinalize '"${PWSH}" -NoProfile -NonInteractive -File "${SIGNER}" -Thumbprint ${THUMB} -Path "%1"' = 0
!endif

!define MUI_ICON "${ART}\Lumora.ico"
!define MUI_UNICON "${ART}\Lumora.ico"
!define MUI_WELCOMEFINISHPAGE_BITMAP "${STAGE}\welcome.bmp"
!define MUI_WELCOMEFINISHPAGE_BITMAP_STRETCH FitControl
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "欢迎安装拾光 ${VERSION}"
!define MUI_WELCOMEPAGE_TEXT "播放本地视频，或连接你的拾光媒体库。$\r$\n$\r$\n安装包已包含播放内核和 .NET 桌面运行时。仅为当前 Windows 用户安装，无需管理员权限。$\r$\n$\r$\n如果已打开拾光，请先退出。更新会保留登录设置、播放偏好和观看进度。"
!insertmacro MUI_PAGE_WELCOME
!define MUI_COMPONENTSPAGE_TEXT_TOP "安装位置$\r$\n$INSTDIR"
!define MUI_COMPONENTSPAGE_TEXT_COMPLIST "选择要安装的项目"
!define MUI_COMPONENTSPAGE_TEXT_DESCRIPTION_TITLE "安装说明"
!define MUI_COMPONENTSPAGE_TEXT_DESCRIPTION_INFO "安装后，可从 Windows 开始菜单打开拾光。"
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_TITLE "拾光已安装"
!define MUI_FINISHPAGE_TEXT "现在可以从开始菜单打开拾光。$\r$\n$\r$\n按 Ctrl+O 选择本地视频，或按 Ctrl+Shift+O 打开整个文件夹。播放本地视频无需登录。"
!define MUI_FINISHPAGE_RUN "$INSTDIR\Lumora.exe"
!define MUI_FINISHPAGE_RUN_TEXT "启动拾光"
!insertmacro MUI_PAGE_FINISH
!define MUI_UNCONFIRMPAGE_TEXT_TOP "将移除拾光及其快捷方式。你的登录设置、播放偏好、缓存和观看记录会保留。"
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

!macro StopSetup Reason
    MessageBox MB_ICONSTOP|MB_OK "${Reason}" /SD IDOK
    SetErrorLevel 2
    Abort
!macroend

!macro CheckIdle
    IfFileExists "$INSTDIR\Lumora.exe" 0 idle
    System::Call 'kernel32::CreateFileW(w "$INSTDIR\Lumora.exe", i 0x40000000, i 0, p 0, i 3, i 0, p 0) p.r0'
    ${If} $0 == -1
        !insertmacro StopSetup "拾光正在运行或文件无法更新。请退出拾光后重试。"
    ${EndIf}
    System::Call 'kernel32::CloseHandle(p r0)'
    idle:
!macroend

Function .onInit
    ${IfNot} ${RunningX64}
    ${OrIfNot} ${AtLeastWin10}
        !insertmacro StopSetup "此版本需要 Windows 10 或更高版本的 x64 系统。"
    ${EndIf}
    SetRegView 64
    SetShellVarContext current
    ; 仅维护当前用户固定的程序目录，避免卸载器指向用户自选的媒体文件夹。
    StrCpy $INSTDIR "${LOCATION}"
    ReadRegStr $0 HKCU "${UNKEY}" "InstallLocation"
    ${If} $0 == "$INSTDIR"
        ReadRegStr $1 HKCU "${UNKEY}" "DisplayVersion"
        ${VersionCompare} "$1" "${VERSION}" $2
        ${If} $2 == 1
            !insertmacro StopSetup "已安装更新版本的拾光。如需回退版本，请先卸载。"
        ${EndIf}
    ${Else}
        ${If} $0 != ""
        ${OrIf} ${FileExists} "$INSTDIR\*.*"
        ${OrIf} ${FileExists} "$SMPROGRAMS\${LINK}"
            !insertmacro StopSetup "安装目录或开始菜单中有同名项目。请先检查已有文件，安装程序不会覆盖它们。"
        ${EndIf}
    ${EndIf}
    !insertmacro CheckIdle
FunctionEnd

Section "拾光播放器与开始菜单" Main
    SectionIn RO
    !insertmacro CheckIdle
    SetOutPath "$INSTDIR"
    File "${STAGE}\Lumora.exe"
    File "${STAGE}\libmpv-2.dll"
    File "${STAGE}\使用说明.txt"
    SetOutPath "$INSTDIR\licenses"
    File "${STAGE}\licenses\*"
    SetOutPath "$INSTDIR"
    ClearErrors
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    WriteRegStr HKCU "${UNKEY}" "DisplayName" "${APP}"
    WriteRegStr HKCU "${UNKEY}" "DisplayVersion" "${VERSION}"
    WriteRegStr HKCU "${UNKEY}" "Publisher" "Lumora"
    WriteRegStr HKCU "${UNKEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${UNKEY}" "DisplayIcon" '"$INSTDIR\Lumora.exe",0'
    WriteRegStr HKCU "${UNKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegStr HKCU "${UNKEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
    ; 仅为当前 Windows 用户注册。命令只接受授权模式和一个完整的 URI。
    WriteRegStr HKCU "${PROTOCOL}" "" "URL:Lumora"
    WriteRegStr HKCU "${PROTOCOL}" "URL Protocol" ""
    WriteRegStr HKCU "${PROTOCOL}\DefaultIcon" "" '"$INSTDIR\Lumora.exe",0'
    WriteRegStr HKCU "${PROTOCOL}\shell\open\command" "" '"$INSTDIR\Lumora.exe" --authorize "%1"'
    WriteRegDWORD HKCU "${UNKEY}" "NoModify" 1
    WriteRegDWORD HKCU "${UNKEY}" "NoRepair" 1
    WriteRegDWORD HKCU "${UNKEY}" "EstimatedSize" ${SIZE_KB}
    CreateShortcut "$SMPROGRAMS\${LINK}" "$INSTDIR\Lumora.exe"
    ${If} ${Errors}
        !insertmacro StopSetup "安装信息写入不完整。请检查当前用户目录的访问权限后重试。"
    ${EndIf}
SectionEnd

Section /o "桌面快捷方式" Shortcut
    IfFileExists "$DESKTOP\${LINK}" done
    CreateShortcut "$DESKTOP\${LINK}" "$INSTDIR\Lumora.exe"
    ${IfNot} ${Errors}
        WriteRegDWORD HKCU "${UNKEY}" "DesktopLink" 1
    ${EndIf}
    done:
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
    !insertmacro MUI_DESCRIPTION_TEXT ${Main} "包含播放器、解码内核、运行时、使用说明和许可文件。"
    !insertmacro MUI_DESCRIPTION_TEXT ${Shortcut} "在当前用户桌面创建快捷方式，保留已有的同名快捷方式。"
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Function un.onInit
    SetRegView 64
    SetShellVarContext current
    ReadRegStr $0 HKCU "${UNKEY}" "InstallLocation"
    ${If} $INSTDIR != "${LOCATION}"
    ${OrIf} $INSTDIR != $0
        !insertmacro StopSetup "安装位置与当前用户的安装记录不符，已取消卸载。"
    ${EndIf}
    !insertmacro CheckIdle
FunctionEnd

Section "Uninstall"
    !insertmacro CheckIdle
    SetOutPath "$TEMP"
    ClearErrors
    Delete "$INSTDIR\Lumora.exe"
    Delete "$INSTDIR\libmpv-2.dll"
    Delete "$INSTDIR\使用说明.txt"
    ; 仅逐个删除安装清单中的许可文件，不递归删除目录或用户资料。
    !include "${STAGE}\remove-licenses.nsh"
    ${If} ${Errors}
        !insertmacro StopSetup "部分文件正在使用。请关闭拾光后重试卸载。"
    ${EndIf}
    RMDir "$INSTDIR\licenses"
    Delete "$SMPROGRAMS\${LINK}"
    ReadRegDWORD $0 HKCU "${UNKEY}" "DesktopLink"
    ${If} $0 == 1
        Delete "$DESKTOP\${LINK}"
    ${EndIf}
    ReadRegStr $0 HKCU "${PROTOCOL}\shell\open\command" ""
    ${If} $0 == '"$INSTDIR\Lumora.exe" --authorize "%1"'
        DeleteRegKey HKCU "${PROTOCOL}"
    ${EndIf}
    Delete "$INSTDIR\Uninstall.exe"
    DeleteRegKey HKCU "${UNKEY}"
    RMDir "$INSTDIR"
SectionEnd

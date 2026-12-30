# 拾光 Windows 安装版

双击文件名以 `-Setup.exe` 结尾的安装程序。安装向导只为当前用户安装到 `%LOCALAPPDATA%\Programs\Lumora`，桌面快捷方式可选。更新前请退出播放器。通过 Windows 设置中的“应用”卸载时，系统会保留 `%LOCALAPPDATA%\Lumora` 下的登录设置、偏好、缓存和本地进度。在共享电脑上请先退出账号。

预览包使用自签名证书，Windows 可能提示未知发布者。请核对可信渠道提供的 SHA-256 和预期签名者，无需导入根证书。公开发行前请阅读[正式代码签名流程](正式签名.md)和[第三方组件许可说明](../licenses/第三方组件.txt)。签名文件和随包使用说明会公开证书身份或指纹。

## 核对便携包与高分辨率播放

使用没有既有拾光偏好的 Windows 测试用户，按[开发和打包](../README.md#开发和打包)在干净的 Git 工作区运行 `build.ps1`。保留与 ZIP 同名的原发布目录供逐项比对。以下命令用于验证刚从当前提交生成的未签名包。若验证其他构建，请指定该次构建的完整提交标识。

可选的解码回归需要将 `$clips` 指向 [codec_matrix.py](../Lumora.Tests/codec_matrix.py) 生成的样片根目录，包含 `matrix` 下的高分辨率、色度和持续播放样片。将支持旧版 VVC MKV 封装的 FFmpeg 加入 PATH。两项测试需串行执行。

```powershell
$revision = git rev-parse HEAD
$version = ([xml](Get-Content ./Lumora.Windows/Lumora.Windows.csproj -Raw)).Project.PropertyGroup.Version
$output = & ./Lumora.Tests/verify-package.ps1 -Workspace (Get-Location).Path -Revision $revision
$output
$unpacked = ($output | Where-Object { $_ -like '本次独立解压目录 *' }) -replace '^本次独立解压目录 ', ''
if (!$unpacked -or '全部验收通过' -notin $output) { throw '请先完成便携包验收。' }
$portableDir = Join-Path $unpacked "Lumora-Windows-$version-win-x64"
$playbackLog = Join-Path $unpacked '实播记录'
& ./Lumora.Tests/verify-decode-package.ps1 -Directory $portableDir -Revision $revision -Clips $clips -Output $playbackLog -ExpectHevc
```

解码回归会在解压版中自然连播七个合成静音文件。用进程 ID 筛选 Windows GPU Engine 的 VideoDecode 计数器，并检查样片摘要是否变化。`-ExpectHevc` 适用于支持 8K HEVC 和 4K60 HEVC 硬解且可读取该计数器的测试机。其他设备可省略这个参数，仍检查连播、退出和文件完整性。

在 `实播记录` 下查看 `打包实播.json` 和 `计数器.csv`。片中统计去掉每片开头 1 秒与最后 0.5 秒。`MaxGapMs` 为含开头在内、两次观测到计数增长的最长间隔，样本不足时留空。首尾两段 HEVC 达到 1 秒会提示复测。`PrivateMiB` 为标题显示期间采到的进程专用内存峰值，可能包含换片时前后两项的开销。

## 本地预览构建与回归

`tools/nsis-3.13.zip` 是未经修改的 [NSIS 3.13 官方归档](https://sourceforge.net/projects/nsis/files/NSIS%203/3.13/nsis-3.13.zip/download)，SHA-256 为 `ba63dffc4410ee89193e1cb5a41989991bd77c61068da17e3156d136b7b0b3d8`。许可全文见归档内的 `nsis-3.13/COPYING`，对应源码可从 [NSIS 3.13 发布目录](https://sourceforge.net/projects/nsis/files/NSIS%203/3.13/) 获取。

在仓库根目录使用 PowerShell 7.4 或更高版本运行。与 Actions 共用的脚本会先校验归档，再解压到独立的 `.temp` 子目录并验证编译器版本。将 `$thumbprint` 设为当前用户个人存储区内自签名预览代码签名证书的指纹。构建脚本仅使用指定证书，不生成或导出私钥。

```powershell
$compiler = & ./tools/Expand-NSIS.ps1
$archiveHash = (Read-Host '输入已验收的未签名 ZIP 的 SHA-256').Trim()
& ./installer/Build.ps1 -MakeNSIS $compiler -Thumbprint $thumbprint -ArchiveSha256 $archiveHash
```

脚本在独立目录准备文件，先签主程序，在 NSIS 嵌入卸载器之前签署卸载器，最后签署整个安装包。默认输出至 `output/Lumora-Windows-<版本>-win-x64-preview/`。如需定制名称、地址或图标，参见[独立仓库说明](../README.md)。重新打包时通过 `-Destination` 指定新目录。

使用装有 FFmpeg 且没有既有安装、同名快捷方式或播放偏好的测试用户，将 `$stage` 和 `$dest` 分别设为上一步打印的暂存目录和输出目录。以下测试会在当前用户下真实安装、覆盖安装、播放合成样片并卸载。

```powershell
$file = (Get-Item -Path "$dest/*-Setup.exe").FullName
& ./installer/Test-Signature.ps1 -Path $file -Thumbprint $thumbprint
& ./installer/Verify-Install.ps1 -Installer $file -Thumbprint $thumbprint -Stage $stage
```

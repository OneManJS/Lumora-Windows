# 拾光 Windows 客户端

0.9.0 是面向 Windows 10 / 11 x64 的本地预览版，使用 WPF、.NET 10 和 libmpv 0.41.0。便携目录内保留 `Lumora.exe`、`libmpv-2.dll`、使用说明和授权文件。直接打开程序连接拾光，也可传入本地视频路径。详见[使用说明](使用说明.txt)和[安装说明](installer/README.md)。

## 公开源码前的隐私检查

- 通用版的 `Lumora.Windows/Brand.json` 中应保持 `Server` 为空。定制时使用 `package.ps1` 的参数，私有站点请在本地打包。收件人可以从程序中读取预设地址。
- 提交前检查 `git diff --cached` 和 `git var GIT_AUTHOR_IDENT`。提交者姓名和邮箱会进入公开历史。请勿提交签名材料、测试日志、截图或从 `%LOCALAPPDATA%\Lumora` 复制的用户数据。
- 分享源码可运行 `git archive --format=zip -o Lumora-Windows-source.zip HEAD`。归档只包含该提交的跟踪文件，并在 ZIP 注释中记录提交标识。分享前检查文件清单，避免直接压缩整个工作目录。

## GitHub Actions 定制打包

将这个独立仓库推送到 GitHub 的默认分支，在 **Actions → 打包 Windows 客户端 → Run workflow** 填写参数。四项均可留空。

| 参数 | 用途 |
| --- | --- |
| server | 固定服务器 HTTP(S) 根地址，例如 `https://media.example.org/cinema`。定制包隐藏地址栏并只接受该站点的授权，通用包保留手填地址 |
| icon | 仓库内 PNG 或 ICO 相对路径，或可公开获取的 HTTPS 图标链接。使用正方形图标，推荐 256 × 256，最大 8 MB |
| name | 应用显示名称，最多 32 字符。影响标题、登录页、主界面、安装向导和快捷方式 |
| version | 三段发行版本，例如 `0.9.1`。留空沿用项目文件中的版本，发布升级时请递增 |

从本次运行的 **Artifacts → Lumora-Windows-x64** 取安装器、便携 ZIP 与各自的 SHA-256。工作流仅生成预览包，不自动公开发布。Actions 生成临时自签名证书，Windows 可能提示未知发布者。正式发行需准备受信任代码签名并核实 libmpv 对应源码和许可。

预设地址会嵌入客户端，隐藏输入框无法将它保密。参数会出现在 GitHub 运行记录中，请勿传入密钥、账号密码或私有签名网址。各定制版使用相同安装位置和 `lumora://` 协议，适合覆盖升级，不支持同一用户并行安装多款定制版。升级时请保持名称、地址和图标一致。

## 网页登录和升级

安装版注册当前用户的 `lumora://login`。在已登录拾光网页打开「客户端连接 → 一键授权登录」，允许浏览器打开客户端。通用版需确认来源，定制版只接受预设站点（含部署路径）。授权码单次有效，60 秒后过期。网页登录只授予观影权限，不覆盖已保存的账号。点击「撤销授权」可使这些设备下线。便携包不注册系统协议，可用账号密码登录。

管理员在「运行设置 → 站点管理 → Windows 客户端」填写公开的 HTTPS 下载地址、最新版本、更新说明和可选 SHA-256。使用安装程序的直链和该文件对应的摘要，不要用 Actions 产物外层压缩包的摘要。客户端登录后自动检查，也能在「偏好设置 → 账号 → 检查更新」手动检查。HTTPS 站点或本机回环测试服务提供摘要时，客户端可下载、验证并保存，退出播放器后手动运行安装器。无摘要或通过非回环 HTTP 访问时使用浏览器下载。使用便携包时，链接路径应以 `.zip` 结尾。

## 从选片到播放

- 发现页提供精选、新入库、高分榜和未看入口。缺少宽幅图片时保留海报原比例。电影可选单击直放，右键或键盘 I 仍可看详情。Ctrl+F 搜索，Ctrl+Enter 播放建议项。
- 列表每页 30 条，多取一项判断是否还有下一页。连续浏览保留最多 3 页，接近视口才展开海报。切换海报和列表复用条目、图片请求与定位。详情先显示可用资料，片源和演职员随后补齐。
- 详情可选版本、音轨及字幕。播放嵌入主窗口，Ctrl+M 切换小窗。E 选择剧集，可切换季、查看剧照或数字集号。长按方向键先更新目标时间，合并定位请求，松键精确落点。
- 正常停止和切集在后台依序上报。返回时优先使用尚在保存的本机进度。重试使用新会话，保留原进度和当前轨道偏好。断电或强制结束进程可能丢失未发送的进度。
- 一起看支持从大厅、详情和播放页进入，邀请链接或二维码加入。房主可等齐开播、暂停、定位、变速、切集。每人按自己的权限取流，独立选轨和音量。房间不等待个人的额外开播预缓冲。
- 支持自动硬解、D3D11VA 回拷和软件解码。可选跟随显示器、SDR 色调映射及 HDR 输出策略，支持 PCM 和兼容功放的光纤或 HDMI 直通。变速与一起看切回 PCM。按 I 查看实际解码、输出和网络数据。

界面和插图独立实现。浏览与操作参考 [卡皮巴拉](https://capyplayer.feifeiduck.com/zh)、[Forward](https://forwardplayer.com/) 和 [Hills](https://hills.im/zh-hans/) 的常见播放器流程。PotPlayer 只用作解码覆盖面的参考。

## 缓存策略

| 对象 | 范围和上限 | 失效或降级 |
| --- | --- | --- |
| 目录、片源描述 | 当前账号，目录 12 页、45 秒，片源描述 8 条、15 秒 | 收藏、续播重新取数。片尾只预取下一集资料，不预先拉流 |
| 海报、背景图 | 解码内存预算 48 MiB。按服务器路径与账号隔离的磁盘目录上限 256 MiB、8192 项 | 按图片标识和尺寸复用，遵守有效期、条件请求及禁止存储策略。损坏后重取 |
| 开播预缓冲 | 默认快速开播，可选预读 1 或 3 秒 | 额外等待最多 5 秒，可跳过或取消。本地文件与房间跳过 |
| 播放中预读 | 省流量 15 秒 / 32 MiB，均衡 90 秒 / 128 MiB，大缓存 180 秒 / 320 MiB | 先达到的上限起作用。回看预算分别为 8、48、64 MiB，实际时长受码率和关键帧影响 |
| 原画字节段 | 单次登录内共享，可关闭、256 MiB 或 1 GiB。1 MiB 槽位，最多 4 个后台写入 | 写入繁忙时放弃该块暂存。清理后新请求不再命中，正在读取的槽位用完释放 |

登录后在 **偏好设置 → 缓存** 修改预算或清理。图像压缩数据由当前 Windows 用户的 DPAPI 加密，显式退出登录时清理。视频是独占的临时文件，系统在文件句柄关闭时删除，未做持久化加密。可关闭视频暂存，保留内核预读。所有服务端影片仍需联网鉴权，不提供离线下载。

## 网盘动态地址与权限

1. 每次播放创建只监听 127.0.0.1 的随机端口和路径。内核对该路径请求原画或获准的字幕。每次回源均带当前拾光凭据、播放会话、来源 ID 和新的播放尝试标识。短期复用的片源描述不含网盘直链。
2. 收到原画重定向时，独立 HTTP 客户端跟随最多 5 跳，使用同一 UA 和原始字节范围。网盘端不携带拾光账号头、Cookie 或 Referer。签名链接只用于本次读取，不作为视频缓存键。HLS 清单交给内核按原地址解析相对分片，视频分段暂存与断点续读限于原画。
3. 缓存键包含登录实例、条目、媒体来源、强 ETag 和总字节数。短前缀命中时直接申请后半段。全部命中或连续前缀至少 4 MiB 时先鉴权并读取一个验证字节。较长前缀交付后再取后段地址，重新核对版本和范围。
4. 直链返回 401、403、404、410 或出现可恢复的连接故障时，每个播放器请求最多尝试一次换链。保留 PlaySessionId，新 PlaybackAttemptId 通过 RefreshOf 关联前次尝试。拾光服务端有冷却时间和进程内缓存，可能返回同一个地址。直链等响应头和正文空闲时间分别限制为 8 秒，写入播放器期间暂停正文计时。
5. 传输中断后，只有强 ETag、总长度和精确续读区间都吻合才补传。收到 no-store 可在线续读，但不暂存。无可靠版本标识时只保留内核预读。新请求发现换版则废弃旧段，已经发出部分内容时禁止拼接其他版本。
6. 拾光拒绝授权时不会返回缓存。拾光明确返回网盘错误时只查询本人本次尝试的失败原因，客户端按已知原因码给出绑定、限流等提示。错误响应正文和签名不会复制到提示中。

当服务端或第三方网盘未提供可靠的版本标识时，客户端自动降级。文件元数据生成的 ETag 依赖文件系统准确更新元数据，无法替代全片内容校验。

## 开发和打包

在仓库根目录使用 PowerShell 7 与正式版 .NET 10 SDK。

```powershell
dotnet restore Lumora.Windows --locked-mode
dotnet run --project Lumora.Windows
pwsh -File build.ps1
```

如需本地复现 Actions 的安装包，使用 PowerShell 7.4 或更高版本并准备本机预览签名证书。将 `$thumbprint` 设为证书指纹。Actions 和本地构建使用[仓库随附的 NSIS 3.13](installer/README.md#本地预览构建与回归)，无需在线下载该工具。输出目录必须是新的目录。

```powershell
$compiler = & ./tools/Expand-NSIS.ps1
./package.ps1 -MakeNSIS $compiler -Thumbprint $thumbprint -Server 'https://media.example.org' -AppName '星河影院' -Icon 'Lumora.Windows/Icon.png' -Destination ./output/preview
dotnet run --project Lumora.Tests -c Release -- --release-check unused output/check
```

单独运行 `build.ps1` 生成未签名通用便携包。脚本校验锁文件和播放内核哈希，生成自包含目录 `output/Lumora-Windows-0.9.0-win-x64`、ZIP 和 SHA-256。客户端不进入服务端 Docker 镜像。本地预览包尚未签名。实际 libmpv 启用了 GPL 组件，公开分发前需核实对应源码、构建选项和整体分发许可，详见[第三方组件说明](licenses/第三方组件.txt)。

## 复现验收

联调需要 Windows 图形桌面、拾光服务端仓库的 Python 3.12 开发环境、FFmpeg 与 FFprobe。默认从相邻的 `../Lumora` 导入服务端，可用 `LUMORA_SERVER_ROOT` 覆盖。纯桌面构建和上述登录、升级回归不需要服务端仓库。下例的 `$dovi` 指向自行安装的 dovi_tool 2.3.5。FFmpeg 需具备相应的软件编码器，45 秒高码率样片额外需要支持 Main 10 的 NVIDIA NVENC。请为测试样片选择独立目录。

```powershell
$python = "../Lumora/.venv/Scripts/python.exe"
$tests = "Lumora.Tests"
$clips = ".temp/windows-codecs-04"
$out = "output/windows-check"
$dovi = (Get-Command dovi_tool.exe).Source
& $python "$tests/run.py" --windows-live
& $python "$tests/run.py"
& $python "$tests/run.py" --experience
& $python "$tests/codecs.py" $clips $dovi
& $python "$tests/codecs.py" --network $clips
& $python "$tests/run.py" --theater $clips
foreach ($mode in "--cache","--decode","--profiles","--network") {
    dotnet run --project $tests -c Release -- $mode $clips $out
    if ($LASTEXITCODE) { throw "$mode 验收失败" }
}
```

网页互通验收另需安装前端依赖、Python Playwright 和 Google Chrome。使用独立的 Vite 输出目录。

```powershell
npm --prefix ../Lumora/frontend-next run build -- --outDir ../../Lumora-Windows/.temp/windows-web-04
& $python "$tests/run.py" --web .temp/windows-web-04
```

测试使用临时 SQLite、回环 FastAPI、虚构条目和合成画面。截图与解码 CSV 输出到 `output/windows-check`。播放预览按原生视频宿主的位置合成同一播放窗口的 libmpv 截图和 WPF 控件，正式程序不注入演示内容。

#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Path,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{40}$')][string]$Thumbprint,
    [ValidateNotNullOrEmpty()][string]$ReleaseProfile
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/ReleaseSigning.ps1"
$file = (Resolve-Path -LiteralPath $Path).Path
if ((Get-AuthenticodeSignature -LiteralPath $file).Status -ne 'NotSigned') { throw '目标已有签名或签名状态异常。' }
if ($ReleaseProfile) {
    # 主程序、NSIS 生成的卸载器、安装包共用相同的非敏感参数。签名密钥由系统提供程序管理。
    $config = Get-Content -LiteralPath $ReleaseProfile -Raw -Encoding utf8 | ConvertFrom-Json
    $store = $config.Store
    $cert = Get-LumoraSigningCertificate -Thumbprint $Thumbprint -Store $store -Release
    $tool = Resolve-LumoraSignTool $config.SignTool
    $server = Get-LumoraTimestampUrl $config.TimestampServer
    $arguments = @('sign','/s','My','/sha1',$cert.Thumbprint,'/fd','SHA256','/tr',$server,'/td','SHA256')
    if ($store -eq 'LocalMachine') { $arguments += '/sm' }
    & $tool @arguments $file
    if ($LASTEXITCODE -ne 0) { throw "代码签名或时间戳失败，SignTool 退出码 $LASTEXITCODE。已停止发布。" }
    & "$PSScriptRoot/Test-Signature.ps1" -Path $file -Thumbprint $Thumbprint -RequireTrusted -SignTool $tool
} else {
    $cert = Get-LumoraSigningCertificate -Thumbprint $Thumbprint
    $null = Set-AuthenticodeSignature -LiteralPath $file -Certificate $cert -HashAlgorithm SHA256 -IncludeChain Signer
    & "$PSScriptRoot/Test-Signature.ps1" -Path $file -Thumbprint $Thumbprint
}

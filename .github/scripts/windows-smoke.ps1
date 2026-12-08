param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $Executable).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "预览目录已存在：$output" }

$work = Join-Path $env:RUNNER_TEMP ("Xitu smoke " + [guid]::NewGuid())
$data = Join-Path $work 'data'
New-Item -ItemType Directory -Path $data -Force | Out-Null
$env:XITU_DIAGNOSTIC_TEMP = $data
$env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path $work 'bundle'
try {
    $p = Start-Process -FilePath $exe -ArgumentList '--render-themes', ('"{0}"' -f $output) -PassThru
    if (-not $p.WaitForExit(120000)) {
        $p.Kill()
        $p.WaitForExit()
        throw '主题预览渲染超时'
    }
    if ($p.ExitCode -ne 0) { throw "主题预览退出码：$($p.ExitCode)" }
    $images = @(Get-ChildItem -LiteralPath $output -File -Filter *.png)
    if ($images.Count -eq 0 -or ($images | Where-Object Length -eq 0)) {
        throw '主题预览未生成或 PNG 为空'
    }
    if (Get-ChildItem -LiteralPath $data -Force) { throw '诊断数据目录未清理' }
    Write-Host "主题预览 $($images.Count) 张"
}
finally {
    if (Test-Path -LiteralPath $data) {
        Get-ChildItem -LiteralPath $data -Filter log.txt -Recurse | ForEach-Object {
            Get-Content -LiteralPath $_.FullName
        }
    }
    Remove-Item -LiteralPath $work -Recurse -Force
}

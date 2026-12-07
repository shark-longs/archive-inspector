$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$target = Join-Path $env:TEMP 'ArchiveInspectorSmokeTest.exe'
& $compiler /nologo /target:exe /platform:anycpu /codepage:65001 /main:SmokeTest "/out:$target" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:Microsoft.CSharp.dll (Join-Path $root 'ArchiveInspector.cs') (Join-Path $PSScriptRoot 'SmokeTest.cs')
if ($LASTEXITCODE -ne 0) { throw '测试编译失败。' }
& $target @args
if ($LASTEXITCODE -ne 0) { throw '测试失败。' }

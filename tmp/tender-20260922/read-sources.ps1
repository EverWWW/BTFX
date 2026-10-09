$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot
$files = @(
  'E:/6.项目资料/1.步态分析/2.提交测试/02技术要求 步态信息采集系统.doc',
  'E:/6.项目资料/1.步态分析/2.提交测试/03说明书 步态信息采集系统XY-K-BTFX-I.doc',
  'E:/6.项目资料/1.步态分析/步态信息采集系统送检文件-20260112/招标文件下载/1、研发版技术参数/步态信息采集系统XY-K-BTFX-I挂网参数.docx',
  'E:/6.项目资料/1.步态分析/步态信息采集系统送检文件-20260112/招标文件下载/1、研发版技术参数/步态信息采集系统XY-K-BTFX-I技术参数.doc'
)
$word = New-Object -ComObject Word.Application
$word.Visible = $false
$word.DisplayAlerts = 0
$word.AutomationSecurity = 3
try {
  for ($i=0; $i -lt $files.Count; $i++) {
    $path = (Resolve-Path -LiteralPath $files[$i]).Path
    try { $doc = $word.Documents.Open($path, $false, $true) }
    catch { Write-Output "Cannot open source $i : $_"; continue }
    try {
      [IO.File]::WriteAllText((Join-Path $dir "source-$i.txt"), $doc.Content.Text)
      $doc.SaveAs2((Join-Path $dir "source-$i.docx"),16)
      if ($i -ge 2) { $doc.ExportAsFixedFormat((Join-Path $dir "source-$i.pdf"),17) }
      Write-Output "Extracted $i : $($files[$i])"
    } finally { $doc.Close(0) }
  }
} finally { $word.Quit() }

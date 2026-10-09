$ErrorActionPreference='Stop'
$word=New-Object -ComObject Word.Application
$word.Visible=$false
$word.DisplayAlerts=0
$word.AutomationSecurity=3
$m=[Type]::Missing
try {
 $path=(Resolve-Path -LiteralPath 'E:/6.项目资料/1.步态分析/2.提交测试/03说明书 步态信息采集系统XY-K-BTFX-I.doc').Path
 $doc=$word.Documents.Open($path,$false,$true,$false,$m,$m,$m,$m,$m,$m,$m,$false,$true)
 try {
  [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'source-1.txt'),$doc.Content.Text)
  $doc.SaveAs2((Join-Path $PSScriptRoot 'source-1.docx'),16)
 } finally {$doc.Close(0)}
} finally {$word.Quit()}

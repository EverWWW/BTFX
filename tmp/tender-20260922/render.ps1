$ErrorActionPreference='Stop'
$word=New-Object -ComObject Word.Application
$word.Visible=$false
$word.DisplayAlerts=0
$word.AutomationSecurity=3
try {
 foreach ($file in Get-ChildItem -LiteralPath 'D:\3.code\ai-test\BTFX\output\招标及挂网参数_20260922' -Filter *.docx) {
  $doc=$word.Documents.Open($file.FullName,$false,$true)
  try {
   $doc.Repaginate()
   $target=Join-Path $PSScriptRoot ($file.BaseName+'.pdf')
   $doc.ExportAsFixedFormat($target,17)
   Write-Output "$($file.Name): $($doc.ComputeStatistics(2)) pages"
  } finally {$doc.Close(0)}
 }
} finally {$word.Quit()}

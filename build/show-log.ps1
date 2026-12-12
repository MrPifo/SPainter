# Zeigt die neuesten SPainter-Logs (Fehler, Warnungen, Ende der Datei).
$logs = Join-Path $env:LOCALAPPDATA 'SPainter\logs'
Get-ChildItem $logs | Sort-Object LastWriteTime -Descending | Select-Object -First 4 Name, LastWriteTime, Length | Format-Table -AutoSize
$f = Get-ChildItem $logs | Sort-Object LastWriteTime -Descending | Select-Object -First 1
"LOG: $($f.FullName)"
Select-String -Path $f.FullName -Pattern 'ERR\]|WRN\]|Viewport|GPU:' | Select-Object -Last 15 | ForEach-Object { $_.Line.Substring(0, [Math]::Min(300, $_.Line.Length)) }
"--- tail ---"
Get-Content $f.FullName -Tail 8 | ForEach-Object { $_.Substring(0, [Math]::Min(200, $_.Length)) }

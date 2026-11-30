# Spike S5: mide decodificar y mostrar imagenes de diapositivas en el Chromium de WebView2 (Edge headless con perfil temporal; NO toca la aplicacion ni su WebView2).
param([Parameter(Mandatory)][string]$S2Dir, [Parameter(Mandatory)][string]$S3Dir, [int]$Navigations = 300, [int]$HoldMs = 120, [int]$Port = 9333)
$ErrorActionPreference = "Stop"
$edge = "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"
$profile = Join-Path ([IO.Path]::GetTempPath()) ("s5-profile-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
function Urls($dir, $pat) { Get-ChildItem $dir -Filter $pat | Sort-Object Name | ForEach-Object { "file:///" + ($_.FullName -replace "\\", "/") } }
$cfg = @{ sets = @{ png169 = @(Urls "$S3Dir\out\deck169.pptx" "*.png"); png43 = @(Urls "$S3Dir\out\deck43.pptx" "*.png"); png4k = @(Urls "$S3Dir\out\alta" "*.png"); jpg169 = @(Urls "$S2Dir\out\p169-img-jpg1920" "*.jpg") }; nav = @(Urls "$S3Dir\out\deck169.pptx" "*.png"); n = $Navigations; hold = $HoldMs } | ConvertTo-Json -Depth 5 -Compress
$page = "file:///" + (((Join-Path $PSScriptRoot "s5.html")) -replace "\\", "/")
$p = Start-Process $edge -ArgumentList @("--headless=new", "--remote-debugging-port=$Port", "--user-data-dir=`"$profile`"", "--window-size=1920,1080", "--no-first-run", "--disable-extensions", $page) -PassThru
try {
    for ($i = 0; $i -lt 40; $i++) { try { Invoke-RestMethod "http://127.0.0.1:$Port/json/version" | Out-Null; break } catch { Start-Sleep -Milliseconds 250 } }
    function Rss() { $pr = Get-CimInstance Win32_Process -Filter "Name='msedge.exe'" | Where-Object { $_.CommandLine -like "*$profile*" -and $_.CommandLine -like "*--type=renderer*" }; if (-not $pr) { return 0 }; [math]::Round((($pr | ForEach-Object { (Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue).WorkingSet64 } | Measure-Object -Sum).Sum) / 1MB, 0) }
    $rssStart = Rss
    $samples = New-Object System.Collections.Generic.List[double]
    $tmp = Join-Path $env:TEMP "s5cfg.json"; $cfg | Set-Content $tmp -Encoding utf8
    $node = Start-Process node -ArgumentList @((Join-Path $PSScriptRoot "s5.mjs"), $Port, $tmp) -PassThru -RedirectStandardOutput "$tmp.out" -RedirectStandardError "$tmp.err" -WindowStyle Hidden
    while (-not $node.HasExited) { $samples.Add((Rss)); Start-Sleep 2 }
    $res = Get-Content "$tmp.out" -Raw; if (-not $res) { Get-Content "$tmp.err" -Raw; throw "sin resultado" }
    $o = $res | ConvertFrom-Json
    foreach ($k in "png169", "png43", "png4k", "jpg169") { $v = $o."decode_$k" | Sort-Object; "decodificar {0,-7}: n={1} mediana {2} ms, max {3} ms (frio, tamano real en disco)" -f $k, $v.Count, $v[[int]($v.Count / 2)], $v[-1] }
    "navegacion x$Navigations (nodo A/B, fundido 120 ms, liberando con src=''): decodificacion mediana {0} ms, max {1} ms; fotogramas: p50 {2:N1} ms, p99 {3:N1} ms, max {4:N1} ms, >33 ms: {5} de {6}; imagenes vivas al final: {7}" -f $o.navigateRelease.decodeP50, $o.navigateRelease.decodeMax, $o.navigateRelease.frames.p50, $o.navigateRelease.frames.p99, $o.navigateRelease.frames.max, $o.navigateRelease.frames.over33, $o.navigateRelease.frames.n, $o.navigateRelease.imgs
    "montón JS antes {0} MB, despues {1} MB; nodos {2} -> {3}; documentos {4} -> {5}" -f $o.metricsBefore.jsHeapMB, $o.metricsAfter.jsHeapMB, $o.metricsBefore.nodes, $o.metricsAfter.nodes, $o.metricsBefore.docs, $o.metricsAfter.docs
    "memoria del renderizador (RSS, MB): inicio {0}; muestras cada 2 s: {1}" -f $rssStart, (($samples | Where-Object { $_ -gt 0 } | ForEach-Object { [int]$_ }) -join " ")
}
finally { Get-CimInstance Win32_Process -Filter "Name='msedge.exe'" | Where-Object { $_.CommandLine -like "*$profile*" } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }; Start-Sleep 1; Remove-Item $profile -Recurse -Force -ErrorAction SilentlyContinue }



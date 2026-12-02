# Prueba REAL de PRESENTACIONES sobre la APLICACION REAL (compilacion Debug), con la depuracion remota de WebView2 SOLO para esta prueba. La salida se abre en una VENTANA NORMAL
# (nunca en el proyector). Los datos van a una carpeta temporal (OAK_DATA_DIR). NINGUN material de terceros: el PDF se GENERA aqui, con paginas inventadas (barras de color y un numero).
# NO usa PowerPoint (solo la ruta PDF); NO toca ningun proceso que no haya lanzado.
#
# Comprueba (PR-C del diseno, docs/DISENO_PRESENTACIONES.md): la aplicacion arranca sirviendo la interfaz nueva (pestana «Presentaciones»); el dialogo nativo «Elegir archivo…» se abre y se
# cierra sin dejar nada colgado (se cancela por Win32); importar el PDF por IPC real (progreso y resultado); proyectar en la SALIDA real y hacer N navegaciones seguidas (por defecto 300)
# midiendo, antes y despues, la memoria privada de los procesos del navegador de la salida, los nodos del DOM, las <img> vivas y el monton de JS: NO deben crecer; y el tiempo que tarda en
# aparecer cada diapositiva pedida (latencia hasta que la <img> correcta esta en pantalla). Al final: sin procesos del conversor ni POWERPNT, y el registro sin titulos ni rutas.
#   powershell -File tools\presentation-test.ps1 [-Navigations 300] [-Pages 20] [-StepMs 60] [-SkipDialog] [-KeepData]
param(
    [int]$Navigations = 300,
    [int]$Pages = 20,
    [int]$StepMs = 60,
    [int]$TransitionMs = 0,   # 0 = corte; 200 = el fundido por defecto (la proyeccion real)
    [switch]$SkipDialog,
    [switch]$SkipPrc,    # omite las N navegaciones (PR-C): para repetir solo el caso de la lista
    [switch]$KeepData
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$protoV = [regex]::Match((Get-Content (Join-Path $root "frontend\src\ipc\protocol.ts") -Raw), 'PROTOCOL_VERSION\s*=\s*(\d+)').Groups[1].Value
if (-not $protoV) { throw 'No se pudo leer PROTOCOL_VERSION de frontend\src\ipc\protocol.ts' }
$exe = Get-ChildItem (Join-Path $root "backend\src\OakProyektor.App\bin\Debug") -Recurse -Filter OakProyektor.App.exe | Select-Object -First 1
if (-not $exe) { throw "Compila en Debug primero (npm run build en frontend/ y dotnet build)." }
if (Get-Process POWERPNT -ErrorAction SilentlyContinue) { throw "Hay un POWERPNT abierto: esta prueba no empieza con PowerPoint en marcha (no toca procesos ajenos)." }

# El panel que sirve la app sale de frontend\dist COPIADO a wwwroot en `dotnet build`. Un dist o un wwwroot viejos hacen que se pruebe (o se use) un panel sin los ultimos arreglos: el 2026-12-02 la app
# real seguia mostrando un error ya corregido porque nadie reconstruyo dist (en Debug, CheckFrontendBuild solo AVISA). Aqui es un error: el orden es `npm run build` en frontend/ y DESPUES `dotnet build`.
$distIndex = Join-Path $root "frontend\dist\index.html"
if (-not (Test-Path $distIndex)) { throw "Falta frontend\dist: ejecuta npm run build en frontend/ y despues dotnet build." }
$srcNewest = (Get-ChildItem (Join-Path $root "frontend\src") -Recurse -File | Sort-Object LastWriteTime -Descending | Select-Object -First 1).LastWriteTime
if ((Get-Item $distIndex).LastWriteTime -lt $srcNewest) { throw "frontend\dist es MAS VIEJO que las fuentes del frontend: ejecuta npm run build en frontend/ y despues dotnet build." }
$distJs = Get-ChildItem (Join-Path $root "frontend\dist\assets") -Filter "index-*.js" | Select-Object -First 1
$wwwJs = Join-Path $exe.DirectoryName ("wwwroot\assets\" + $distJs.Name)
if (-not (Test-Path $wwwJs)) { throw "La app (bin\Debug\...\wwwroot) no tiene el panel actual ($($distJs.Name)): ejecuta dotnet build despues de npm run build." }

$data = Join-Path $env:TEMP ("oak-pres-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory $data | Out-Null
$env:OAK_DATA_DIR = $data; $env:OAK_NO_DIALOG = "1"
$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = "--remote-debugging-port=0"
$proc = $null

Add-Type @"
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class WinProbe {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
  // Ventanas visibles de nivel superior de UN proceso, con su clase.
  public static List<string> Windows(uint pid) {
    var r = new List<string>();
    EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) { var sb = new StringBuilder(256); GetClassName(h, sb, 256); r.Add(h.ToInt64() + "|" + sb); } return true; }, IntPtr.Zero);
    return r;
  }
}
"@

function Get-PortFor($which) {
    $dir = if ($which -eq "output") { "WebView2-output" } else { "WebView2" }
    $file = Join-Path $data "cache\$dir\EBWebView\DevToolsActivePort"
    if (Test-Path $file) { [int](Get-Content $file | Select-Object -First 1) } else { 0 }
}
function Get-Targets($which = "control") {
    $p = Get-PortFor $which; if ($p -eq 0) { return @() }
    try { Invoke-RestMethod "http://127.0.0.1:$p/json" -TimeoutSec 2 } catch { @() }
}
function Connect-Cdp($url) {
    $ws = New-Object System.Net.WebSockets.ClientWebSocket
    $ws.ConnectAsync([Uri][string]($url | Select-Object -First 1), [Threading.CancellationToken]::None).Wait(5000) | Out-Null
    return $ws
}
$script:cdpId = 0
function Invoke-Cdp($ws, $method, $params = @{}, $timeoutMs = 8000) {
    $script:cdpId++
    $id = $script:cdpId
    $json = @{ id = $id; method = $method; params = $params } | ConvertTo-Json -Depth 10 -Compress
    $ws.SendAsync([ArraySegment[byte]][Text.Encoding]::UTF8.GetBytes($json), [System.Net.WebSockets.WebSocketMessageType]::Text, $true, [Threading.CancellationToken]::None).Wait(5000) | Out-Null
    $deadline = [DateTime]::UtcNow.AddMilliseconds($timeoutMs)
    $buffer = New-Object byte[] 262144
    while ([DateTime]::UtcNow -lt $deadline) {
        $sb = New-Object Text.StringBuilder
        do {
            $left = [int]($deadline - [DateTime]::UtcNow).TotalMilliseconds
            if ($left -le 0) { return $null }
            $cts = New-Object Threading.CancellationTokenSource($left)
            try { $r = $ws.ReceiveAsync([ArraySegment[byte]]$buffer, $cts.Token).GetAwaiter().GetResult() } catch { return $null }
            [void]$sb.Append([Text.Encoding]::UTF8.GetString($buffer, 0, $r.Count))
        } while (-not $r.EndOfMessage)
        $msg = $sb.ToString() | ConvertFrom-Json
        if ($msg.id -eq $id) { return $msg }
    }
    return $null
}
function Eval($ws, $expr, $timeoutMs = 8000) {
    $expr = $expr.Replace('@@V@@', $protoV)   # la version del protocolo sale de frontend\src\ipc\protocol.ts: nunca un numero a mano
    $r = Invoke-Cdp $ws "Runtime.evaluate" @{ expression = $expr; awaitPromise = $true; returnByValue = $true } $timeoutMs
    if ($null -eq $r) { return $null }
    if ($r.result.exceptionDetails) { throw ("Error en la pagina: " + ($r.result.exceptionDetails | ConvertTo-Json -Depth 4 -Compress)) }
    return $r.result.result.value
}
function Send-Command($ws, [string]$type, $payload) {
    $json = $payload | ConvertTo-Json -Depth 8 -Compress
    [void](Eval $ws ("window.external.sendMessage(JSON.stringify({v:@@V@@,id:crypto.randomUUID(),kind:'command',type:'$type',payload:$json}));true"))
}
# Manda un comando y devuelve su id (para correlacionar los eventos que llegan despues).
function Send-CommandId($ws, [string]$type, $payload) {
    $json = $payload | ConvertTo-Json -Depth 8 -Compress
    return (Eval $ws ("(() => { const id = crypto.randomUUID(); window.external.sendMessage(JSON.stringify({v:@@V@@,id,kind:'command',type:'$type',payload:$json})); return id; })()"))
}
function Query($ws, [string]$type, $payload) {
    $json = $payload | ConvertTo-Json -Depth 8 -Compress
    $r = Eval $ws ("(async () => { const id = crypto.randomUUID(); return await new Promise((resolve) => { window.external.receiveMessage((raw) => { const m = JSON.parse(raw); if (m.id === id) resolve(JSON.stringify(m.payload)); }); window.external.sendMessage(JSON.stringify({ v:@@V@@, id, kind: 'query', type: '$type', payload: $json })); }); })()") 15000
    if ($r) { return ($r | ConvertFrom-Json).result } else { return $null }
}
# Espera un evento (del panel) de un tipo y, si se da, con un id de comando; devuelve su payload.
function Wait-Event($ws, [string]$type, [string]$commandId, [int]$timeoutMs = 60000) {
    $deadline = [DateTime]::UtcNow.AddMilliseconds($timeoutMs)
    while ([DateTime]::UtcNow -lt $deadline) {
        $js = "JSON.stringify((window.__ev || []).filter(m => m.type === '$type'))"
        $all = (Eval $ws $js) | ConvertFrom-Json
        foreach ($m in $all) {
            if (-not $commandId -or $m.payload.commandId -eq $commandId -or $m.payload.importId -eq $commandId) { return $m.payload }
        }
        Start-Sleep -Milliseconds 250
    }
    return $null
}

function Get-OutputMemory {
    $match = [regex]::Escape((Join-Path $data "cache\WebView2-output"))
    $by = @{ renderer = 0.0; gpu = 0.0; browser = 0.0; other = 0.0 }
    Get-CimInstance Win32_Process -Filter "Name = 'msedgewebview2.exe'" | Where-Object { $_.CommandLine -match $match } | ForEach-Object {
        $p = Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue; if (-not $p) { return }
        $mb = $p.PrivateMemorySize64 / 1MB
        $type = if ($_.CommandLine -match '--type=renderer') { "renderer" } elseif ($_.CommandLine -match '--type=gpu-process') { "gpu" } elseif ($_.CommandLine -notmatch '--type=') { "browser" } else { "other" }
        $by[$type] += $mb
    }
    [pscustomobject]@{ renderer = [math]::Round($by.renderer, 1); gpu = [math]::Round($by.gpu, 1); browser = [math]::Round($by.browser, 1); other = [math]::Round($by.other, 1); total = [math]::Round(($by.renderer + $by.gpu + $by.browser + $by.other), 1) }
}
$readState = 'JSON.stringify({ nodes: document.querySelectorAll("*").length, imgs: document.querySelectorAll("img").length, videos: document.querySelectorAll("video").length, heapMB: Math.round((performance.memory ? performance.memory.usedJSHeapSize : 0) / 1048576 * 10) / 10 })'

# PDF sintetico minimo (sin bibliotecas): paginas 16:9 con barras de color (muchas, para que decodificar cueste algo) y el numero de pagina. Solo ASCII.
function New-TestPdf([string]$path, [int]$pages) {
    $objs = New-Object System.Collections.Generic.List[string]
    $kids = (1..$pages | ForEach-Object { "{0} 0 R" -f (4 + 2 * ($_ - 1)) }) -join " "
    $objs.Add("<< /Type /Catalog /Pages 2 0 R >>")
    $objs.Add("<< /Type /Pages /Kids [$kids] /Count $pages >>")
    $objs.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>")
    for ($p = 1; $p -le $pages; $p++) {
        $sb = New-Object Text.StringBuilder
        for ($i = 0; $i -lt 120; $i++) {
            $r = [math]::Abs([math]::Sin($p * 0.7 + $i * 0.05)); $g = [math]::Abs([math]::Sin($p * 0.3 + $i * 0.09)); $b = [math]::Abs([math]::Cos($p * 0.5 + $i * 0.04))
            [void]$sb.AppendFormat([Globalization.CultureInfo]::InvariantCulture, "{0:0.00} {1:0.00} {2:0.00} rg 0 {3} 960 5 re f`n", $r, $g, $b, ($i * 4.5))
        }
        [void]$sb.AppendFormat([Globalization.CultureInfo]::InvariantCulture, "1 1 1 rg BT /F1 120 Tf 80 220 Td (PAGINA {0}) Tj ET`n", $p)
        $stream = $sb.ToString()
        $pageObj = 4 + 2 * ($p - 1)
        $objs.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 960 540] /Resources << /Font << /F1 3 0 R >> >> /Contents $($pageObj + 1) 0 R >>")
        $objs.Add("<< /Length $($stream.Length) >>`nstream`n$stream" + "endstream")
    }
    $out = New-Object Text.StringBuilder
    [void]$out.Append("%PDF-1.4`n")
    $offsets = @()
    for ($i = 0; $i -lt $objs.Count; $i++) { $offsets += $out.Length; [void]$out.Append("$($i + 1) 0 obj`n$($objs[$i])`nendobj`n") }
    $xref = $out.Length
    [void]$out.Append("xref`n0 $($objs.Count + 1)`n0000000000 65535 f `n")
    foreach ($o in $offsets) { [void]$out.AppendFormat("{0:0000000000} 00000 n `n", $o) }
    [void]$out.Append("trailer`n<< /Size $($objs.Count + 1) /Root 1 0 R >>`nstartxref`n$xref`n%%EOF`n")
    [IO.File]::WriteAllBytes($path, [Text.Encoding]::ASCII.GetBytes($out.ToString()))
}

$result = [ordered]@{}
$fails = New-Object System.Collections.Generic.List[string]
function Check([bool]$ok, [string]$what) { if ($ok) { Write-Host "  ok    $what" } else { Write-Host "  FALLA $what" -ForegroundColor Red; $script:fails.Add($what) } }
$SECRET = "SECRETO-OPERADOR"
try {
    $proc = Start-Process $exe.FullName -PassThru
    Remove-Item Env:\WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS -ErrorAction SilentlyContinue
    $control = $null
    for ($i = 0; $i -lt 40 -and -not $control; $i++) { Start-Sleep -Milliseconds 500; $control = Get-Targets "control" | Where-Object { $_.type -eq "page" -and $_.url -match "index\.html" } | Select-Object -First 1 }
    if (-not $control) { throw "No aparecio el panel" }
    $cws = Connect-Cdp $control.webSocketDebuggerUrl
    Start-Sleep -Seconds 2
    # Captura de TODOS los eventos que llegan al panel (para esperar importFinished, filePicked...).
    [void](Eval $cws 'window.__ev = []; window.external.receiveMessage((raw) => { try { const m = JSON.parse(raw); if (m.kind === "event") window.__ev.push({ type: m.type, payload: m.payload }); } catch {} }); true')

    Write-Host "== Arranque =="
    $tabs = Eval $cws 'JSON.stringify(Array.from(document.querySelectorAll("button")).map(b => b.textContent.trim()))'
    $tabList = $tabs | ConvertFrom-Json
    Check ($tabList -contains "Presentaciones") "el panel sirve la interfaz nueva: pestana «Presentaciones» presente (pestanas: $($tabList -join ', '))"
    $caps = Query $cws "presentation.getCapabilities" @{}
    Check ($null -ne $caps -and $caps.pdf) "getCapabilities: PDF disponible (PowerPoint: $($caps.powerPoint.state) $($caps.powerPoint.version))"
    $result.capabilities = $caps

    if (-not $SkipDialog) {
        Write-Host "== Dialogo «Elegir archivo…» =="
        $pickId = Send-CommandId $cws "presentation.pickFile" @{}
        $dialog = $null
        for ($i = 0; $i -lt 30 -and -not $dialog; $i++) {
            Start-Sleep -Milliseconds 300
            $dialog = [WinProbe]::Windows([uint32]$proc.Id) | Where-Object { $_ -match '\|#32770$' } | Select-Object -First 1
        }
        Check ($null -ne $dialog) "el dialogo nativo de archivos aparece (ventana #32770 del propio proceso)"
        # Con el dialogo abierto el panel sigue vivo (la orden volvio al instante): una consulta responde.
        $alive = Query $cws "database.getStatus" @{}
        Check ($null -ne $alive) "con el dialogo abierto el panel sigue respondiendo"
        if ($dialog) {
            [void][WinProbe]::PostMessage([IntPtr][int64]($dialog.Split('|')[0]), 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)   # WM_CLOSE = cancelar
            $picked = Wait-Event $cws "presentation.filePicked" $pickId 15000
            Check ($null -ne $picked -and $null -eq $picked.path) "al cerrar el dialogo llega presentation.filePicked con path nulo (cancelado)"
            Start-Sleep -Milliseconds 500
            $left = [WinProbe]::Windows([uint32]$proc.Id) | Where-Object { $_ -match '\|#32770$' }
            Check (-not $left) "no queda ningun dialogo abierto"
        }
    }

    # ───────── Salida real en ventana normal ─────────
    $list = Query $cws "display.list" @{}
    $panelId = ($list.displays | Where-Object { $_.hostsPanel } | Select-Object -First 1).id
    Send-Command $cws "output.open" @{ displayId = $panelId }
    $output = $null
    for ($i = 0; $i -lt 40 -and -not $output; $i++) { Start-Sleep -Milliseconds 500; $output = Get-Targets "output" | Where-Object { $_.type -eq "page" -and $_.url -match "output\.html" } | Select-Object -First 1 }
    if (-not $output) { throw "No aparecio la ventana de salida" }
    $ows = Connect-Cdp $output.webSocketDebuggerUrl
    Start-Sleep -Seconds 2
    $result.chromium = Eval $ows "navigator.userAgent"
    Send-Command $cws "output.setMaster" @{ master = "live" }

    # ───────── Importar ─────────
    Write-Host "== Importar un PDF sintetico de $Pages paginas =="
    $src = Join-Path $data "origen"; New-Item -ItemType Directory $src | Out-Null
    $pdf = Join-Path $src "Presentacion $SECRET.pdf"
    New-TestPdf $pdf $Pages
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $impId = Send-CommandId $cws "presentation.import" @{ path = $pdf; title = $null; longSidePx = $null; replaceId = $null; expectedRevision = $null; asNew = $false }
    $fin = Wait-Event $cws "presentation.importFinished" $impId 120000
    $sw.Stop()
    Check ($null -ne $fin -and $fin.ok) "importFinished ok (error: $($fin.errorCode))"
    Check ($fin.slideCount -eq $Pages) "slideCount = $Pages (fue $($fin.slideCount))"
    $result.importSeconds = [math]::Round($sw.Elapsed.TotalSeconds, 1)
    Write-Host "  (importacion: $($result.importSeconds) s)"
    $pid_ = $fin.presentationId
    $detail = Query $cws "presentation.get" @{ id = $pid_ }
    Check ($detail.slides.Count -eq $Pages) "presentation.get devuelve $Pages diapositivas"
    Check (($detail.slides | Where-Object { $_.missing }).Count -eq 0) "ninguna diapositiva falta"
    Check (($detail.slides | Where-Object { -not $_.thumbnailUrl }).Count -eq 0) "todas tienen miniatura"

    # ───────── PR-C: N navegaciones ─────────
    if (-not $SkipPrc) {
    Write-Host "== PR-C: $Navigations navegaciones seguidas (cada $StepMs ms) =="
    Send-Command $cws "presentation.show" @{ presentationId = $pid_; index = 0; origin = $null; transitionMs = $null }
    Start-Sleep -Seconds 3
    $shown = Eval $ows 'JSON.stringify(Array.from(document.querySelectorAll("img")).map(i => ({ w: i.naturalWidth, h: i.naturalHeight, complete: i.complete })))'
    Check ($shown -and @(($shown | ConvertFrom-Json) | Where-Object { $_.w -gt 0 -and $_.complete }).Count -ge 1) "la salida pinta la diapositiva 0 (imagen decodificada: $shown)"
    $result.frame = Eval $ows 'JSON.stringify({ w: innerWidth, h: innerHeight })'
    $warm = 30
    for ($n = 0; $n -lt $warm; $n++) { Send-Command $cws "presentation.goto" @{ presentationId = $pid_; index = ($n % $Pages); origin = $null; transitionMs = $TransitionMs }; Start-Sleep -Milliseconds $StepMs }
    Start-Sleep -Seconds 2
    $before = [ordered]@{ mem = Get-OutputMemory; dom = ((Eval $ows $readState) | ConvertFrom-Json) }
    Write-Host ("  antes:   renderer {0} MB, gpu {1} MB, total {2} MB; nodos {3}, img {4}, video {5}, heap JS {6} MB" -f $before.mem.renderer, $before.mem.gpu, $before.mem.total, $before.dom.nodes, $before.dom.imgs, $before.dom.videos, $before.dom.heapMB)
    $samples = @()
    $latencies = New-Object System.Collections.Generic.List[double]
    $rng = New-Object Random 7
    for ($n = 1; $n -le $Navigations; $n++) {
        $idx = if ($n % 10 -eq 0) { $rng.Next(0, $Pages) } else { $n % $Pages }
        Send-Command $cws "presentation.goto" @{ presentationId = $pid_; index = $idx; origin = $null; transitionMs = $TransitionMs }
        Start-Sleep -Milliseconds $StepMs
        if ($n % 50 -eq 0 -or $n -eq $Navigations) {
            Start-Sleep -Seconds 1
            $s = [ordered]@{ n = $n; mem = Get-OutputMemory; dom = ((Eval $ows $readState) | ConvertFrom-Json) }
            $samples += $s
            Write-Host ("  tras {0,3}: renderer {1} MB, gpu {2} MB, total {3} MB; nodos {4}, img {5}, video {6}, heap JS {7} MB" -f $n, $s.mem.renderer, $s.mem.gpu, $s.mem.total, $s.dom.nodes, $s.dom.imgs, $s.dom.videos, $s.dom.heapMB)
        }
    }
    # Latencia: pedir una diapositiva lejana y medir hasta que aparece en la <img> de la salida (se identifica por su URL, que lleva el indice en el nombre del archivo).
    [void](Eval $ows 'window.__ch = []; new MutationObserver(() => { const s = Array.from(document.querySelectorAll("img")).map(i => i.currentSrc).join("|"); if (s !== window.__lastS) { window.__lastS = s; window.__ch.push(Date.now()); } }).observe(document.body, { subtree: true, childList: true, attributes: true, attributeFilter: ["src", "style", "class"] }); true')
    $sent = @()
    for ($k = 0; $k -lt 20; $k++) {
        $sent += [double](Eval $cws ("(() => { window.external.sendMessage(JSON.stringify({v:@@V@@,id:crypto.randomUUID(),kind:'command',type:'presentation.goto',payload:{presentationId:$pid_,index:" + (($k * 7 + 3) % $Pages) + ",origin:null,transitionMs:$TransitionMs}})); return Date.now(); })()"))
        Start-Sleep -Milliseconds 700
    }
    $seen = ((Eval $ows 'JSON.stringify(window.__ch)') | ConvertFrom-Json) | ForEach-Object { [double]$_ }
    $lat = @(); foreach ($s in $sent) { $n1 = $seen | Where-Object { $_ -ge $s } | Select-Object -First 1; if ($n1) { $lat += ($n1 - $s) } }
    $latSorted = $lat | Sort-Object
    if ($latSorted.Count -gt 0) { $result.latencyMs = @{ n = $latSorted.Count; median = $latSorted[[int]($latSorted.Count / 2)]; max = $latSorted[-1] }; Write-Host "  latencia pedir->primer cambio en la salida (ms): mediana $($result.latencyMs.median), maxima $($result.latencyMs.max) ($($latSorted.Count) de 20)" }
    Check ($latSorted.Count -ge 15 -and $latSorted[-1] -lt 1500) "cada diapositiva pedida aparece en la salida en menos de 1,5 s"
    Start-Sleep -Seconds 8
    $idle = [ordered]@{ mem = Get-OutputMemory; dom = ((Eval $ows $readState) | ConvertFrom-Json) }
    Write-Host ("  reposo 8 s despues: renderer {0} MB, gpu {1} MB, total {2} MB; nodos {3}, img {4}" -f $idle.mem.renderer, $idle.mem.gpu, $idle.mem.total, $idle.dom.nodes, $idle.dom.imgs)
    $result.idle = $idle
    $lastIdx = 7
    Send-Command $cws "presentation.goto" @{ presentationId = $pid_; index = $lastIdx; origin = $null; transitionMs = 0 }
    Start-Sleep -Seconds 1
    $final = Eval $ows 'JSON.stringify(Array.from(document.querySelectorAll("img")).map(i => i.currentSrc.split("/").pop().slice(0, 12)))'
    $result.finalImages = $final
    $last = $samples[-1]
    $result.before = $before; $result.samples = $samples
    $rendererGrowth = [math]::Round($last.mem.renderer - $before.mem.renderer, 1)
    $totalGrowth = [math]::Round($last.mem.total - $before.mem.total, 1)
    Write-Host "  crecimiento: renderer $rendererGrowth MB, total $totalGrowth MB, nodos $($last.dom.nodes - $before.dom.nodes), img $($last.dom.imgs - $before.dom.imgs), heap JS $([math]::Round($last.dom.heapMB - $before.dom.heapMB, 1)) MB"
    Check ($last.dom.imgs -le 6) "las <img> vivas se mantienen acotadas (precarga con presupuesto): $($last.dom.imgs)"
    Check (($last.dom.nodes - $before.dom.nodes) -le 20) "los nodos del DOM no crecen ($($last.dom.nodes - $before.dom.nodes))"
    Check ($rendererGrowth -le 40) "la memoria del renderizador de la salida no crece de forma sostenida (<= 40 MB de margen; crecio $rendererGrowth MB)"
    Check ((($samples | ForEach-Object { $_.dom.heapMB }) | Measure-Object -Maximum).Maximum - $before.dom.heapMB -le 15) "el monton de JS no crece mas de 15 MB"
    # Sin tendencia: de la 2a mitad de muestras a la ultima, el renderer no sube de forma monotona mas de 20 MB.
    if ($samples.Count -ge 3) { Check (($samples[-1].mem.renderer - $samples[0].mem.renderer) -le 20) "sin tendencia al alza entre la primera y la ultima muestra" }
    $st = Query $cws "output.getState" @{}
    Check ($st.state.content -and $st.state.content.slide.image) "el estado de la salida lleva la imagen de la diapositiva"
    }

    # ───────── Lista de culto con la presentacion: navegacion por cada via, con la INTERFAZ REAL del panel y teclas de confianza ─────────
    # Regresion del 2026-12-02: el panel mandaba en cada presentation.goto el origen de la diapositiva ANTERIOR (position distinta del indice pedido) y el backend lo rechazaba
    # («El origen de una diapositiva debe ser de tipo «presentation» y con su misma posicion»). Aqui se registra, SOLO con ids y numeros (nada de titulos ni rutas), lo que el panel envia en cada
    # show/goto y lo que el backend exige (itemType = presentation y position = indice pedido), y se cuentan los command.failed de presentation.* que llegan al panel.
    Write-Host "== Lista con la presentacion: navegacion por cada via (panel real) =="
    [void](Eval $cws @'
(() => {
  if (window.__nav) return true;
  window.__nav = { sent: [], failed: [] };
  const original = window.external.sendMessage.bind(window.external);
  window.external.sendMessage = (raw) => {
    try {
      const m = JSON.parse(raw);
      if (m.type === "presentation.goto" || m.type === "presentation.show") {
        const o = m.payload.origin;
        window.__nav.sent.push({ type: m.type, index: m.payload.index, presentationId: m.payload.presentationId, origin: o ? { playlistId: o.playlistId, itemId: o.itemId, itemType: o.itemType, position: o.position } : null });
      }
    } catch { /* ignorar */ }
    return original(raw);
  };
  window.external.receiveMessage((raw) => {
    try { const m = JSON.parse(raw); if (m.type === "command.failed" && String(m.payload.commandType).startsWith("presentation.")) window.__nav.failed.push({ commandType: m.payload.commandType, code: m.payload.error.code }); } catch { /* ignorar */ }
  });
  return true;
})()
'@)
    $planId = Send-CommandId $cws "playlist.create" @{ name = "Domingo sintetico"; serviceDate = (Get-Date -Format "yyyy-MM-dd"); notes = $null }
    $planDone = Wait-Event $cws "playlist.changed" $planId 15000
    Check ($null -ne $planDone) "playlist.create responde con playlist.changed"
    $listId = $planDone.playlistId
    foreach ($n in 1..2) {
        $addId = Send-CommandId $cws "playlist.addItem" @{ playlistId = $listId; position = $null; item = @{ itemType = "presentation"; presentationId = $pid_; songId = $null; bookNumber = $null; chapter = $null; verseStart = $null; verseEnd = $null; bibleAbbreviation = $null; title = $null; note = $null; clearOnActivate = $false } }
        $added = Wait-Event $cws "playlist.changed" $addId 15000
        Check ($null -ne $added) "playlist.addItem #$n (presentacion) responde"
    }
    $tab = Eval $cws "(() => { const b = [...document.querySelectorAll('nav button')].find((x) => /^Lista/.test(x.textContent)); if (!b) return false; b.click(); return true; })()"
    Check ([bool]$tab) "existe la pestana Lista"
    $rowsJs = "document.querySelectorAll('[data-testid=`"items`"] [role=`"option`"]').length"
    $deadline = (Get-Date).AddSeconds(10); while ((Get-Date) -lt $deadline -and [int](Eval $cws $rowsJs) -lt 2) { Start-Sleep -Milliseconds 200 }
    Check ([int](Eval $cws $rowsJs) -eq 2) "la lista muestra los 2 elementos de presentacion"

    $KEYS = @{
        Enter = @{ key = "Enter"; code = "Enter"; vk = 13 }; Right = @{ key = "ArrowRight"; code = "ArrowRight"; vk = 39 }; Left = @{ key = "ArrowLeft"; code = "ArrowLeft"; vk = 37 }
        PageDown = @{ key = "PageDown"; code = "PageDown"; vk = 34 }; PageUp = @{ key = "PageUp"; code = "PageUp"; vk = 33 }; End = @{ key = "End"; code = "End"; vk = 35 }; Home = @{ key = "Home"; code = "Home"; vk = 36 }
    }
    function Press($ws, [string]$name) {
        $k = $KEYS[$name]
        [void](Invoke-Cdp $ws "Input.dispatchKeyEvent" @{ type = "rawKeyDown"; key = $k.key; code = $k.code; windowsVirtualKeyCode = $k.vk; modifiers = 0 })
        [void](Invoke-Cdp $ws "Input.dispatchKeyEvent" @{ type = "keyUp"; key = $k.key; code = $k.code; windowsVirtualKeyCode = $k.vk; modifiers = 0 })
        Start-Sleep -Milliseconds 450   # el envio del panel se agrupa cada 60 ms; el backend contesta enseguida
    }
    $slideNow = { $s = (Query $cws "output.getState" @{}).state.content.slide; if ($s -and $s.image) { [pscustomobject]@{ index = $s.image.index; itemId = $s.origin.itemId; position = $s.origin.position; itemType = $s.origin.itemType } } else { $null } }
    $nav = @(
        @{ via = "Enter (activar el elemento)"; key = "Enter" }
        @{ via = "flecha derecha"; key = "Right" }
        @{ via = "flecha derecha"; key = "Right" }
        @{ via = "flecha izquierda"; key = "Left" }
        @{ via = "clicker Av Pag"; key = "PageDown" }
        @{ via = "clicker Av Pag"; key = "PageDown" }
        @{ via = "clicker Re Pag"; key = "PageUp" }
        @{ via = "Fin"; key = "End" }
        @{ via = "Inicio"; key = "Home" }
    )
    foreach ($step in $nav) {
        $before = [int](Eval $cws "window.__nav.sent.length")
        Press $cws $step.key
        $after = [int](Eval $cws "window.__nav.sent.length")
        $shown = & $slideNow
        Write-Host ("  {0,-30} mensajes enviados: {1}; en pantalla: indice {2}, origen item {3} posicion {4}" -f $step.via, ($after - $before), $shown.index, $shown.itemId, $shown.position)
    }
    # La tira de miniaturas de la fila activa: clic en una diapositiva concreta.
    foreach ($target in 4, 1, 3) {
        $before = [int](Eval $cws "window.__nav.sent.length")
        $clicked = Eval $cws "(() => { const strip = document.querySelector('[data-testid=`"presentation-strip`"]'); if (!strip) return false; const t = strip.querySelectorAll('li')[$target]; if (!t) return false; t.click(); return true; })()"
        Start-Sleep -Milliseconds 450
        $after = [int](Eval $cws "window.__nav.sent.length"); $shown = & $slideNow
        Write-Host ("  {0,-30} clic: {1}; mensajes enviados: {2}; en pantalla: indice {3}, origen posicion {4}" -f "miniatura $target de la tira", $clicked, ($after - $before), $shown.index, $shown.position)
    }
    $log = (Eval $cws "JSON.stringify(window.__nav)") | ConvertFrom-Json
    Write-Host "  -- Lo que el panel envio (solo ids y numeros) y lo que el backend exige --"
    $badOrigins = 0
    foreach ($m in $log.sent) {
        $o = $m.origin
        $ok = ($null -eq $o) -or ($o.itemType -eq "presentation" -and $o.position -eq $m.index)
        if (-not $ok) { $badOrigins++ }
        $originText = if ($o) { "lista $($o.playlistId) item $($o.itemId) tipo $($o.itemType) pos $($o.position)" } else { "sin origen" }
        Write-Host ("    {0,-18} presentacion {1} indice {2,2} | origen: {3} | backend exige tipo presentation y pos {2} -> {4}" -f $m.type, $m.presentationId, $m.index, $originText, $(if ($ok) { "valido" } else { "RECHAZARIA" }))
    }
    Check ($log.sent.Count -ge 10) "el panel envio show/goto por cada via ($($log.sent.Count) mensajes)"
    Check ($badOrigins -eq 0) "ningun show/goto lleva un origen que el backend rechazaria ($badOrigins)"
    Check (@($log.failed).Count -eq 0) "el panel no recibio ningun command.failed de presentation.* ($(@($log.failed).Count): $((@($log.failed) | ForEach-Object { $_.code }) -join ', '))"
    $result.listNavigation = @{ sent = @($log.sent).Count; rejectedOrigins = $badOrigins; failed = @($log.failed).Count }

    # ───────── Fin: sin procesos sobrantes y registro limpio ─────────
    Write-Host "== Higiene =="
    Check (-not (Get-Process POWERPNT -ErrorAction SilentlyContinue)) "no hay POWERPNT"
    $workers = Get-Process OakProyektor.RenderWorker -ErrorAction SilentlyContinue
    Check (-not $workers) "no quedan procesos OakProyektor.RenderWorker tras importar"
    $logs = Get-ChildItem (Join-Path $data "logs") -File -ErrorAction SilentlyContinue
    $leak = $logs | Select-String -Pattern $SECRET -SimpleMatch | Select-Object -First 1
    Check ($logs -and -not $leak) "el registro no contiene el titulo ni la ruta del operador ($(@($logs).Count) archivos de log)"
    $result.meta = @{ pages = $Pages; navigations = $Navigations; stepMs = $StepMs }
}
finally {
    if ($proc -and -not $proc.HasExited) { try { $proc.CloseMainWindow() | Out-Null; if (-not $proc.WaitForExit(6000)) { Stop-Process -Id $proc.Id -Force } } catch {} }
    Start-Sleep -Milliseconds 800
    if (-not $KeepData) { Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue } else { Write-Host "Datos conservados en $data" }
}
$result | ConvertTo-Json -Depth 6 | Out-Host
if ($fails.Count -gt 0) { Write-Host "`nFALLARON $($fails.Count):" -ForegroundColor Red; $fails | ForEach-Object { Write-Host " - $_" -ForegroundColor Red }; exit 1 }
Write-Host "`nTODO CORRECTO" -ForegroundColor Green

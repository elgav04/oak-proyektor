# PRUEBA DE RESISTENCIA de la reproduccion (protocolo v19) sobre la APLICACION REAL (compilacion Debug): una lista de culto con canciones y medios (videos y una pista de audio), cambios de
# elemento con las TECLAS reales del navegador sobre la pestana «Lista» (Enter, flecha derecha, Ctrl+flecha derecha, Esc), el video de fondo en bucle debajo, controles maestros y audio, durante
# -Minutes minutos (60 por defecto). Cada -SampleSeconds segundos escribe una fila en un CSV (como la resistencia del video de fondo, tools\media-test.ps1 -Mode soak) con la MEMORIA del proceso de
# la aplicacion y de los navegadores del panel y de la salida (renderizador, GPU, navegador y otros, memoria PRIVADA), el monton de JS y el numero de nodos, cuantos videos hay montados, si el fondo sigue
# siendo el mismo nodo, las tareas largas del panel, los comandos fallidos, los «seguir con el siguiente» logrados y fallidos, y la RUTA DE AUDIO (dispositivo de la iglesia, predeterminado de Windows,
# discrepancia, fase de la pista, pico de sonido de la aplicacion). Al terminar da un veredicto de tendencias.
#
# ATENCION: HACE SONAR el dispositivo de audio predeterminado de Windows durante buena parte de la prueba (una pista de 440 Hz y los videos con audio, al volumen maestro de -MasterVolumePct,
# 10 % por defecto). No cambia el dispositivo predeterminado de Windows (lo comprueba). La salida se abre en una VENTANA NORMAL (nunca en el proyector) y los datos van a una carpeta temporal.
# NINGUN medio de terceros: los videos se GENERAN dentro de la propia salida (MediaRecorder) y la pista es un WAV sintetico.
#
#   powershell -File tools\media-soak-test.ps1 [-Minutes 60] [-SampleSeconds 30] [-StepSeconds 4] [-MasterVolumePct 10] [-Out <csv>] [-KeepData]
#   powershell -File tools\media-soak-test.ps1 -Minutes 3 -SampleSeconds 10     # humo rapido (comprueba el script y el ciclo, no la resistencia)
param(
    [int]$Minutes = 60,
    [int]$SampleSeconds = 30,
    [int]$StepSeconds = 4,
    [int]$MasterVolumePct = 10,
    [string]$Out = "",
    [switch]$KeepData
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$protoV = [regex]::Match((Get-Content (Join-Path $root "frontend\src\ipc\protocol.ts") -Raw), 'PROTOCOL_VERSION\s*=\s*(\d+)').Groups[1].Value
if (-not $protoV) { throw 'No se pudo leer PROTOCOL_VERSION de frontend\src\ipc\protocol.ts' }
$exe = Get-ChildItem (Join-Path $root "backend\src\OakProyektor.App\bin\Debug") -Recurse -Filter OakProyektor.App.exe | Select-Object -First 1
if (-not $exe) { throw "Compila en Debug primero (npm run build en frontend/ y dotnet build)." }
if (-not $Out) { $dir = Join-Path $root "data"; New-Item -ItemType Directory -Force $dir | Out-Null; $Out = Join-Path $dir ("media-soak-playback-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".csv") }

. (Join-Path $PSScriptRoot "SoakVerdict.ps1")   # el veredicto (pendientes por regresion, sin calentamiento): se prueba aparte con tools\soak-verdict-test.ps1
Add-Type -TypeDefinition (Get-Content (Join-Path $PSScriptRoot "AudioMeter.cs") -Raw)
$defaultBefore = [PeakMeter]::DefaultId()
$data = Join-Path $env:TEMP ("oak-soak-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory $data | Out-Null
$env:OAK_DATA_DIR = $data; $env:OAK_NO_DIALOG = "1"
$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = "--remote-debugging-port=0"
$proc = $null   # la aplicacion se lanza DENTRO del try (mas abajo): si algo falla, el finally la cierra siempre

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
function ConvertTo-B64Json($payload) { [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($payload | ConvertTo-Json -Depth 10 -Compress))) }

# Sonda IPC en la pagina del panel. NO guarda cada mensaje (media.progress llega unas 4 veces por segundo durante una hora): solo cuenta por tipo y conserva los fallos y las respuestas pendientes.
$probeJs = @'
(() => {
  if (window.__probe) return true;
  const p = (window.__probe = { counts: {}, failures: [], pending: {}, done: {}, longMax: 0, longOver100: 0, ended: 0 });
  p.send = (type, kind, payload) => { const id = crypto.randomUUID(); window.external.sendMessage(JSON.stringify({ v: @@V@@, id, kind, type, payload })); return id; };
  p.ask = (type, payload) => new Promise((resolve) => { const id = p.send(type, 'query', payload); p.pending[id] = resolve; setTimeout(() => { if (p.pending[id]) { delete p.pending[id]; resolve(null); } }, 6000); });
  p.write = (type, payload) => new Promise((resolve) => { const id = p.send(type, 'command', payload); p.done[id] = resolve; setTimeout(() => { if (p.done[id]) { delete p.done[id]; resolve({ type: 'timeout' }); } }, 12000); });
  window.external.receiveMessage((raw) => {
    let m; try { m = JSON.parse(raw); } catch { return; }
    p.counts[m.type] = (p.counts[m.type] || 0) + 1;
    if (m.kind === 'reply' && p.pending[m.id]) { const r = p.pending[m.id]; delete p.pending[m.id]; r(m.payload); }
    if (m.kind === 'event' && m.payload && m.payload.commandId && p.done[m.payload.commandId]) { const r = p.done[m.payload.commandId]; delete p.done[m.payload.commandId]; r({ type: m.type, payload: m.payload }); }
    if (m.type === 'command.failed' && p.failures.length < 100) p.failures.push({ t: m.payload.commandType, c: m.payload.error.code });
    if (m.type === 'media.ended') p.ended++;
  });
  try { new PerformanceObserver((l) => { for (const e of l.getEntries()) { const d = Math.round(e.duration); if (d > p.longMax) p.longMax = d; if (d >= 100) p.longOver100++; } }).observe({ entryTypes: ['longtask'] }); } catch (e) { }
  return true;
})()
'@
function Ask($ws, [string]$type, $payload = @{}) {
    $b64 = ConvertTo-B64Json $payload
    $raw = Eval $ws ("(async () => { const p = JSON.parse(new TextDecoder().decode(Uint8Array.from(atob('" + $b64 + "'), c => c.charCodeAt(0)))); const r = await window.__probe.ask('$type', p); return JSON.stringify(r); })()") 12000
    if (-not $raw -or $raw -eq "null") { return $null }
    return ($raw | ConvertFrom-Json).result
}
function Write-Cmd($ws, [string]$type, $payload) {
    $b64 = ConvertTo-B64Json $payload
    $raw = Eval $ws ("(async () => { const p = JSON.parse(new TextDecoder().decode(Uint8Array.from(atob('" + $b64 + "'), c => c.charCodeAt(0)))); const r = await window.__probe.write('$type', p); return JSON.stringify(r); })()") 15000
    if (-not $raw) { return $null }
    return ($raw | ConvertFrom-Json)
}
function Send-Command($ws, [string]$type, $payload) {
    $b64 = ConvertTo-B64Json $payload
    [void](Eval $ws ("(() => { const p = JSON.parse(new TextDecoder().decode(Uint8Array.from(atob('" + $b64 + "'), c => c.charCodeAt(0)))); window.external.sendMessage(JSON.stringify({v:@@V@@,id:crypto.randomUUID(),kind:'command',type:'$type',payload:p})); return true; })()"))
}

# Teclas de CONFIANZA del navegador (Input.dispatchKeyEvent): la misma tuberia que el teclado real dentro de la pagina.
$KEYS = @{
    Enter = @{ key = "Enter"; code = "Enter"; vk = 13 }; Right = @{ key = "ArrowRight"; code = "ArrowRight"; vk = 39 }; Esc = @{ key = "Escape"; code = "Escape"; vk = 27 }
}
function Press($ws, [string]$name, [switch]$Ctrl) {
    $k = $KEYS[$name]; $mods = if ($Ctrl) { 2 } else { 0 }
    [void](Invoke-Cdp $ws "Input.dispatchKeyEvent" @{ type = "rawKeyDown"; key = $k.key; code = $k.code; windowsVirtualKeyCode = $k.vk; modifiers = $mods })
    [void](Invoke-Cdp $ws "Input.dispatchKeyEvent" @{ type = "keyUp"; key = $k.key; code = $k.code; windowsVirtualKeyCode = $k.vk; modifiers = $mods })
    Start-Sleep -Milliseconds 150
}

# Memoria PRIVADA de los procesos del navegador de un perfil (la ruta del perfil esta en la linea de comandos), por tipo.
function Get-BrowserMemory([string]$profileDir) {
    $match = [regex]::Escape((Join-Path $profileDir "EBWebView"))
    $by = @{ renderer = 0.0; gpu = 0.0; browser = 0.0; other = 0.0 }
    Get-CimInstance Win32_Process -Filter "Name = 'msedgewebview2.exe'" | Where-Object { $_.CommandLine -match $match } | ForEach-Object {
        $p = Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue; if (-not $p) { return }
        $mb = $p.PrivateMemorySize64 / 1MB
        $type = if ($_.CommandLine -match '--type=renderer') { "renderer" } elseif ($_.CommandLine -match '--type=gpu-process') { "gpu" } elseif ($_.CommandLine -notmatch '--type=') { "browser" } else { "other" }
        $by[$type] += $mb
    }
    [pscustomobject]@{ renderer = [math]::Round($by.renderer, 1); gpu = [math]::Round($by.gpu, 1); browser = [math]::Round($by.browser, 1); other = [math]::Round($by.other, 1) }
}
function Get-OakPids {
    $match = [regex]::Escape($data)
    $ids = New-Object System.Collections.Generic.List[int]; $ids.Add($proc.Id)
    Get-CimInstance Win32_Process -Filter "Name = 'msedgewebview2.exe'" | Where-Object { $_.CommandLine -match $match } | ForEach-Object { $ids.Add([int]$_.ProcessId) }
    return ,$ids.ToArray()
}

function New-TestVideo($ws, [string]$path, [int]$seconds, [int]$hueBase) {
    $js = @"
(async () => {
  const mime = 'video/mp4;codecs=avc1.640028,mp4a.40.2';
  const withAudio = MediaRecorder.isTypeSupported(mime);
  const useMime = withAudio ? mime : 'video/mp4;codecs=avc1.640028';
  if (!MediaRecorder.isTypeSupported(useMime)) return 'UNSUPPORTED';
  const c = document.createElement('canvas'); c.width = 1920; c.height = 1080; document.body.appendChild(c);
  const g = c.getContext('2d'); let f = 0, run = true;
  (function draw() { if (!run) return; f++;
    g.fillStyle = 'hsl(' + (($hueBase + f * 3) % 360) + ',60%,35%)'; g.fillRect(0, 0, 1920, 1080);
    g.fillStyle = '#fff'; g.font = 'bold 180px sans-serif'; g.fillText('F' + String(f).padStart(4, '0'), 120, 540);
    requestAnimationFrame(draw); })();
  const stream = c.captureStream(30);
  let ac = null;
  if (withAudio) { ac = new AudioContext(); await ac.resume(); const osc = ac.createOscillator(); osc.frequency.value = 330; const gain = ac.createGain(); gain.gain.value = 0.3; const dest = ac.createMediaStreamDestination(); osc.connect(gain); gain.connect(dest); osc.start(); dest.stream.getAudioTracks().forEach((t) => stream.addTrack(t)); }
  const rec = new MediaRecorder(stream, { mimeType: useMime, videoBitsPerSecond: 6e6 });
  const chunks = []; rec.ondataavailable = (e) => e.data.size && chunks.push(e.data);
  const stopped = new Promise((r) => { rec.onstop = r; });
  rec.start(1000); await new Promise((r) => setTimeout(r, $seconds * 1000)); rec.stop(); await stopped; run = false; c.remove(); if (ac) ac.close();
  const blob = new Blob(chunks);
  const b64 = await new Promise((resolve) => { const fr = new FileReader(); fr.onload = () => resolve(String(fr.result).split(',')[1]); fr.readAsDataURL(blob); });
  return (withAudio ? 'A:' : 'V:') + b64;
})()
"@
    $r = Eval $ws $js (($seconds + 40) * 1000)
    if (-not $r -or $r -eq "UNSUPPORTED") { throw "No se pudo generar el MP4 de prueba (MediaRecorder sin H.264)." }
    [IO.File]::WriteAllBytes($path, [Convert]::FromBase64String($r.Substring(2)))
}
function New-TestWav([string]$path, [int]$seconds) {
    $rate = 22050; $samples = $rate * $seconds
    $bytes = New-Object byte[] (44 + $samples * 2)
    [Text.Encoding]::ASCII.GetBytes("RIFF").CopyTo($bytes, 0); [BitConverter]::GetBytes([int](36 + $samples * 2)).CopyTo($bytes, 4); [Text.Encoding]::ASCII.GetBytes("WAVEfmt ").CopyTo($bytes, 8)
    [BitConverter]::GetBytes([int]16).CopyTo($bytes, 16); [BitConverter]::GetBytes([int16]1).CopyTo($bytes, 20); [BitConverter]::GetBytes([int16]1).CopyTo($bytes, 22); [BitConverter]::GetBytes([int]$rate).CopyTo($bytes, 24)
    [BitConverter]::GetBytes([int]($rate * 2)).CopyTo($bytes, 28); [BitConverter]::GetBytes([int16]2).CopyTo($bytes, 32); [BitConverter]::GetBytes([int16]16).CopyTo($bytes, 34)
    [Text.Encoding]::ASCII.GetBytes("data").CopyTo($bytes, 36); [BitConverter]::GetBytes([int]($samples * 2)).CopyTo($bytes, 40)
    for ($i = 0; $i -lt $samples; $i++) { [BitConverter]::GetBytes([int16](12000 * [Math]::Sin(2 * [Math]::PI * 440 * $i / $rate))).CopyTo($bytes, 44 + 2 * $i) }
    [IO.File]::WriteAllBytes($path, $bytes)
}
function Log-Text { (Get-ChildItem "$data\logs" -Filter *.log -ErrorAction SilentlyContinue | ForEach-Object { Get-Content $_.FullName -Raw }) -join "`n" }

$script:cycle = 0; $script:nextOk = 0; $script:nextFail = 0; $script:backOk = 0; $script:backFail = 0; $script:silenceOk = 0; $script:silenceFail = 0; $script:quietOk = 0; $script:quietFail = 0
$script:rows = New-Object System.Collections.Generic.List[object]
$script:nextSample = 0.0
$script:t0 = $null
$cols = "t_s,cycle,app_private_mb,app_handles,app_threads,panel_renderer_mb,panel_gpu_mb,panel_browser_mb,panel_other_mb,output_renderer_mb,output_gpu_mb,output_browser_mb,output_other_mb,panel_js_heap_mb,output_js_heap_mb,output_nodes,fg_videos,bg_videos,bg_same_node,bg_dropped_frames,panel_longtask_max_ms,panel_longtasks_over_100,next_ok,next_fail,back_ok,back_fail,silence_ok,silence_fail,quiet_ok,quiet_fail,cmd_failed,media_ended_events,route_church_connected,route_default,route_mismatch,windows_default_unchanged,track_phase,session_peak,log_errors"
Set-Content -Path $Out -Value $cols -Encoding ASCII

function Sample-Now {
    $t = [math]::Round(((Get-Date) - $script:t0).TotalSeconds, 0)
    $app = Get-Process -Id $proc.Id -ErrorAction SilentlyContinue
    $pm = Get-BrowserMemory (Join-Path $data "cache\WebView2")
    $om = Get-BrowserMemory (Join-Path $data "cache\WebView2-output")
    $po = Eval $cws '(() => { const p = window.__probe; return JSON.stringify({ heap: Math.round((performance.memory ? performance.memory.usedJSHeapSize : 0) / 1048576 * 10) / 10, longMax: p.longMax, over100: p.longOver100, failed: p.failures.length, ended: p.ended }); })()' | ConvertFrom-Json
    $oo = Eval $ows '(() => { const bg = document.querySelector("[data-layer=background] video"); const q = bg && bg.getVideoPlaybackQuality ? bg.getVideoPlaybackQuality() : { droppedVideoFrames: -1 }; return JSON.stringify({ heap: Math.round((performance.memory ? performance.memory.usedJSHeapSize : 0) / 1048576 * 10) / 10, nodes: document.getElementsByTagName("*").length, fg: document.querySelectorAll("[data-layer=foreground] video").length, bgv: document.querySelectorAll("[data-layer=background] video").length, same: !!(bg && bg.__oakSoakNode), dropped: q.droppedVideoFrames }); })()' | ConvertFrom-Json
    $audio = Ask $cws "audio.getState" @{}
    $pids = Get-OakPids
    $peak = [math]::Round([double][PeakMeter]::SessionPeak("", $pids), 4)
    $logErrors = ([regex]::Matches((Log-Text), '\[ERR\]|\[FTL\]')).Count
    $trackPhase = if ($audio -and $audio.track) { $audio.track.phase } else { "none" }
    $line = @(
        $t, $script:cycle, [math]::Round($app.PrivateMemorySize64 / 1MB, 1), $app.HandleCount, $app.Threads.Count,
        $pm.renderer, $pm.gpu, $pm.browser, $pm.other, $om.renderer, $om.gpu, $om.browser, $om.other,
        $po.heap, $oo.heap, $oo.nodes, $oo.fg, $oo.bgv, [int]$oo.same, $oo.dropped, $po.longMax, $po.over100,
        $script:nextOk, $script:nextFail, $script:backOk, $script:backFail, $script:silenceOk, $script:silenceFail, $script:quietOk, $script:quietFail, $po.failed, $po.ended,
        $(if ($audio) { [int]$audio.route.churchConnected } else { -1 }), $(if ($audio) { [int]$audio.route.usesWindowsDefault } else { -1 }), $(if ($audio) { [int]$audio.route.mismatch } else { -1 }),
        [int]([PeakMeter]::DefaultId() -eq $defaultBefore), $trackPhase, $peak, $logErrors
    ) -join ","
    Add-Content -Path $Out -Value $line -Encoding ASCII
    $script:rows.Add([pscustomobject]@{ t = $t; appMB = [math]::Round($app.PrivateMemorySize64 / 1MB, 1); panelMB = [math]::Round($pm.renderer + $pm.gpu + $pm.browser + $pm.other, 1); outputMB = [math]::Round($om.renderer + $om.gpu + $om.browser + $om.other, 1); outHeap = $oo.heap; nodes = $oo.nodes; handles = $app.HandleCount; threads = $app.Threads.Count; dropped = $oo.dropped; fg = $oo.fg; same = $oo.same; failed = $po.failed; longOver100 = $po.over100; logErrors = $logErrors; unchanged = ([PeakMeter]::DefaultId() -eq $defaultBefore) })
    Write-Host ("  t={0,5}s ciclo {1,3} app {2,6} MB  panel {3,6} MB  salida {4,6} MB  heap salida {5,5} MB  nodos {6}  videos fg/bg {7}/{8}  seguir ok/fallo {9}/{10}  fallos {11}  pista {12}" -f $t, $script:cycle, [math]::Round($app.PrivateMemorySize64 / 1MB, 0), [math]::Round($pm.renderer + $pm.gpu + $pm.browser + $pm.other, 0), [math]::Round($om.renderer + $om.gpu + $om.browser + $om.other, 0), $oo.heap, $oo.nodes, $oo.fg, $oo.bgv, $script:nextOk, $script:nextFail, $po.failed, $trackPhase)
}
# Espera $seconds segundos tomando las muestras que toquen (el muestreo corre entre las acciones: nunca dentro de una pulsacion).
function Wait-Op([double]$seconds) {
    $end = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $end) {
        if (((Get-Date) - $script:t0).TotalSeconds -ge $script:nextSample) { Sample-Now; $script:nextSample += $SampleSeconds }
        Start-Sleep -Milliseconds 250
    }
}
function Active-Row { Eval $cws "(() => { const rows = [...document.querySelectorAll('[data-testid=items] [role=option]')]; return rows.findIndex((r) => r.dataset.active === 'true'); })()" }
function Click-Row([int]$index) { [void](Eval $cws "(() => { const r = [...document.querySelectorAll('[data-testid=items] [role=option]')][$index]; if (!r) return false; r.click(); return true; })()") }
$fg = { Eval $ows 'document.querySelectorAll("[data-layer=foreground] video").length' }

$fails = New-Object System.Collections.Generic.List[string]
$SECRET = "SECRETO-OPERADOR"
try {
    $proc = Start-Process $exe.FullName -PassThru   # dentro del try: cualquier fallo desde aqui pasa por el finally, que cierra SIEMPRE esta instancia (por su PID)
    Remove-Item Env:\WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS -ErrorAction SilentlyContinue
    # ───────── 1. Panel y salida ─────────
    $control = $null
    for ($i = 0; $i -lt 40 -and -not $control; $i++) { Start-Sleep -Milliseconds 500; $control = Get-Targets "control" | Where-Object { $_.type -eq "page" -and $_.url -match "index\.html" } | Select-Object -First 1 }
    if (-not $control) { throw "No aparecio el panel" }
    $cws = Connect-Cdp $control.webSocketDebuggerUrl
    Start-Sleep -Seconds 2
    [void](Eval $cws $probeJs)
    $panelId = ((Ask $cws "display.list").displays | Where-Object { $_.hostsPanel } | Select-Object -First 1).id
    Send-Command $cws "output.open" @{ displayId = $panelId }
    $output = $null
    for ($i = 0; $i -lt 40 -and -not $output; $i++) { Start-Sleep -Milliseconds 500; $output = Get-Targets "output" | Where-Object { $_.type -eq "page" -and $_.url -match "output\.html" } | Select-Object -First 1 }
    if (-not $output) { throw "No aparecio la ventana de salida" }
    $ows = Connect-Cdp $output.webSocketDebuggerUrl
    Start-Sleep -Seconds 2
    Send-Command $cws "output.setMaster" @{ master = "live" }
    Send-Command $cws "audio.setMasterVolume" @{ volumePct = $MasterVolumePct }

    # ───────── 2. Material generado e importado por la biblioteca real ─────────
    $src = Join-Path $data "origen"; New-Item -ItemType Directory $src | Out-Null
    Write-Host "Generando material (3 videos H.264 y una pista WAV)..."
    $v1 = Join-Path $src "$SECRET testimonio.mp4"; New-TestVideo $ows $v1 4 40
    $v2 = Join-Path $src "$SECRET anuncio.mp4"; New-TestVideo $ows $v2 5 120
    $bgf = Join-Path $src "$SECRET fondo.mp4"; New-TestVideo $ows $bgf 4 200
    $wav = Join-Path $src "$SECRET pista.wav"; New-TestWav $wav 12
    foreach ($f in $v1, $v2, $bgf, $wav) { Send-Command $cws "media.import" @{ path = $f; name = $null; folderId = $null }; Start-Sleep -Seconds 3 }
    $items = $null
    for ($i = 0; $i -lt 30; $i++) { $items = (Ask $cws "media.list" @{ folderId = $null; onlyUnfiled = $false; kind = $null; query = $null; limit = $null }).items; if ($items.Count -ge 4) { break }; Start-Sleep -Seconds 1 }
    $m1 = $items | Where-Object { $_.originalFileName -like "*testimonio.mp4" } | Select-Object -First 1
    $m2 = $items | Where-Object { $_.originalFileName -like "*anuncio.mp4" } | Select-Object -First 1
    $mbg = $items | Where-Object { $_.originalFileName -like "*fondo.mp4" } | Select-Object -First 1
    $mw = $items | Where-Object { $_.kind -eq "audio" } | Select-Object -First 1
    if (-not ($m1 -and $m2 -and $mbg -and $mw)) { throw "No se importo todo el material" }
    Start-Sleep -Seconds 3   # el panel verifica cada archivo en su reproductor oculto

    # ───────── 3. Canciones y la lista (IPC real) ─────────
    function New-Song([string]$name, [int]$sections) {
        $secs = @(); for ($i = 1; $i -le $sections; $i++) { $secs += @{ id = $null; kind = "x"; label = "Verso $i"; text = "Estrofa sintetica $name $i`nsegunda linea sintetica $name $i" } }
        $r = Write-Cmd $cws "song.save" @{ id = $null; expectedRevision = $null; title = "Cancion sintetica $name"; author = $null; copyright = $null; ccliNumber = $null; notes = $null; background = $null; sections = $secs; arrangement = @(0..($sections - 1)); reason = $null }
        if ($r.type -ne "song.changed") { throw "no se pudo crear la cancion $name : $($r | ConvertTo-Json -Compress)" }
        return $r.payload.songId
    }
    $songA = New-Song "alfa" 3
    $songB = New-Song "beta" 3
    $created = Write-Cmd $cws "playlist.create" @{ name = "Domingo sintetico"; serviceDate = (Get-Date -Format "yyyy-MM-dd"); notes = $null }
    if ($created.type -ne "playlist.changed") { throw "playlist.create fallo" }
    $listId = $created.payload.playlistId
    function New-Dto([hashtable]$over) { $d = @{ itemType = $null; songId = $null; bookNumber = $null; chapter = $null; verseStart = $null; verseEnd = $null; bibleAbbreviation = $null; title = $null; note = $null; clearOnActivate = $false; mediaId = $null; startMode = $null; onEnd = $null; loop = $false }; foreach ($k in $over.Keys) { $d[$k] = $over[$k] }; return $d }
    function Add-Item($dto) { $r = Write-Cmd $cws "playlist.addItem" @{ playlistId = $listId; item = $dto; position = $null }; if ($r.type -ne "playlist.changed") { throw "playlist.addItem fallo: $($r | ConvertTo-Json -Compress)" } }
    Add-Item (New-Dto @{ itemType = "song"; songId = $songA })                                                       # 0
    Add-Item (New-Dto @{ itemType = "media"; mediaId = $m1.id; startMode = "PLAY"; onEnd = "NEXT" })                  # 1 video: al terminar sigue (lo hace el panel)
    Add-Item (New-Dto @{ itemType = "song"; songId = $songB })                                                       # 2
    Add-Item (New-Dto @{ itemType = "media"; mediaId = $mw.id; startMode = "PLAY"; onEnd = "STAY"; loop = $true })    # 3 audio en bucle
    Add-Item (New-Dto @{ itemType = "media"; mediaId = $m2.id; startMode = "PLAY"; onEnd = "BACK" })                  # 4 video: al terminar vuelve
    Add-Item (New-Dto @{ itemType = "note"; title = "Fin del ciclo"; note = "Separador" })                            # 5

    Send-Command $cws "media.setBackground" @{ mediaId = $mbg.id; muted = $true; transitionMs = 0 }
    Start-Sleep -Seconds 2
    [void](Eval $ows '(() => { const v = document.querySelector("[data-layer=background] video"); if (v) v.__oakSoakNode = true; return !!v; })()')

    # Pestana «Lista» (modo EN VIVO) con la lista abierta.
    [void](Eval $cws '(() => { const b = [...document.querySelectorAll("nav button")].find((x) => x.textContent.startsWith("Lista")); b.click(); return true; })()')
    Start-Sleep -Seconds 2
    for ($i = 0; $i -lt 20; $i++) { $n = Eval $cws "document.querySelectorAll('[data-testid=items] [role=option]').length"; if ($n -ge 6) { break }; Start-Sleep -Milliseconds 500 }
    if ([int](Eval $cws "document.querySelectorAll('[data-testid=items] [role=option]').length") -lt 6) { throw "La pestana Lista no mostro los 6 elementos" }

    # ───────── 4. El ciclo del operador, durante -Minutes ─────────
    Write-Host ("Resistencia: {0} min, muestras cada {1} s. CSV: {2} (Ctrl+C para cortar)" -f $Minutes, $SampleSeconds, $Out) -ForegroundColor Cyan
    $script:t0 = Get-Date
    $deadline = $script:t0.AddMinutes($Minutes)
    Sample-Now; $script:nextSample = $SampleSeconds
    while ((Get-Date) -lt $deadline) {
        $script:cycle++
        # a) cancion A: Enter y dos diapositivas
        Click-Row 0; Press $cws "Enter"; Wait-Op $StepSeconds
        Press $cws "Right"; Wait-Op $StepSeconds; Press $cws "Right"; Wait-Op $StepSeconds
        # b) video con «seguir»: al terminar, el PANEL activa solo la cancion B (fila 2)
        Click-Row 1; Press $cws "Enter"
        $ok = $false; $waitEnd = (Get-Date).AddSeconds(25)
        while ((Get-Date) -lt $waitEnd -and -not $ok) { Wait-Op 1; if ([int](Active-Row) -eq 2) { $ok = $true } }
        if ($ok) { $script:nextOk++ } else {
            $script:nextFail++
            if ($script:nextFail -le 2) {
                $diag = Eval $cws "(() => { const p = window.__probe; const n = document.querySelector('[data-testid=notice]'); const rows = [...document.querySelectorAll('[data-testid=items] [role=option]')].map((r) => (r.dataset.active === 'true' ? 'A' : '-') + (r.dataset.cursor === 'true' ? 'C' : '-')); return JSON.stringify({ ended: p.ended, failures: p.failures, notice: n ? n.textContent : null, rows }); })()"
                Write-Host ("    diagnostico de «seguir»: " + $diag) -ForegroundColor Yellow
            }
        }
        Wait-Op $StepSeconds
        # c) pista de audio en bucle (suena a poco volumen), pausa, reanudar y buscar
        Click-Row 3; Press $cws "Enter"; Wait-Op $StepSeconds
        Send-Command $cws "media.pause" @{ target = "track" }; Wait-Op 1
        Send-Command $cws "media.resume" @{ target = "track" }; Wait-Op 2
        Send-Command $cws "media.seek" @{ target = "track"; positionMs = 1500 }; Wait-Op 2
        # «Silencio» (la misma orden que el atajo global): la pista queda en PAUSA y la aplicacion queda en silencio de verdad (medidor de picos por sesion); luego se reanuda como el operador.
        Send-Command $cws "media.stopAll" @{}; Wait-Op 1.5
        $afterSilence = Ask $cws "audio.getState" @{}
        $silencePeak = [double][PeakMeter]::SessionPeak("", (Get-OakPids))
        if ($afterSilence -and $afterSilence.track -and $afterSilence.track.phase -eq "paused" -and $silencePeak -le 0.005) { $script:silenceOk++ } else { $script:silenceFail++ }
        Send-Command $cws "media.resume" @{ target = "track" }; Wait-Op 1
        # d) Negro y de vuelta (la pista NO se corta)
        Send-Command $cws "output.setMaster" @{ master = "black" }; Wait-Op 2
        Send-Command $cws "output.setMaster" @{ master = "live" }; Wait-Op 1
        # e) video con «volver»: al terminar se quita solo y se descubre lo de debajo
        Click-Row 4; Press $cws "Enter"
        $gone = $false; $waitEnd = (Get-Date).AddSeconds(25); Wait-Op 2
        while ((Get-Date) -lt $waitEnd -and -not $gone) { Wait-Op 1; if ([int](& $fg) -eq 0) { $gone = $true } }
        if ($gone) { $script:backOk++ } else { $script:backFail++ }
        # f) limpiar: Esc quita el texto y detener la pista
        Press $cws "Esc"; Send-Command $cws "media.stop" @{ target = "track" }; Wait-Op 2
        if ([int](& $fg) -ne 0) { Send-Command $cws "media.stop" @{ target = "foreground" }; Wait-Op 1.5 }
        # Tras detener la pista y quitar el video NO debe sonar nada (el fondo va silenciado).
        if ([double][PeakMeter]::SessionPeak("", (Get-OakPids)) -le 0.005) { $script:quietOk++ } else { $script:quietFail++ }
    }
    Sample-Now
    $logAll = Log-Text
    $leak = ($logAll -match "SECRETO-OPERADOR") -or ($logAll -match "testimonio") -or ($logAll -match "anuncio")
    $defaultAfter = [PeakMeter]::DefaultId()
}
catch {
    Write-Host ("ERROR: " + $_.Exception.Message) -ForegroundColor Red
    $fails.Add("la prueba se interrumpio: " + $_.Exception.Message)
}
finally {
    # Lo PRIMERO: cerrar la aplicacion que lanzo este script (solo su PID), pase lo que pase con lo demas del finally.
    try { if ($proc -and -not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue } } catch { }
    try { $ows.Dispose(); $cws.Dispose() } catch { }
    if ($proc -and -not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Seconds 2
    Get-CimInstance Win32_Process -Filter "Name = 'msedgewebview2.exe'" -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -match [regex]::Escape($data) } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    if (-not $KeepData) { Start-Sleep -Seconds 2; Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue }
}

# ───────── 5. Veredicto ─────────
# Pendientes por regresion tras descartar el calentamiento (tools\SoakVerdict.ps1, probado con tools\soak-verdict-test.ps1): no se deja tapar por un pico del arranque ni engañar por una muestra atipica.
$verdict = Get-SoakVerdict -Rows $script:rows.ToArray() -SilenceFail $script:silenceFail -QuietFail $script:quietFail
if ($script:rows.Count -ge 2) {
    Write-Host "`nTendencias (recta por minimos cuadrados sobre todas las muestras tras el calentamiento):" -ForegroundColor Cyan
    $verdict.Trends | Format-Table -AutoSize | Out-String | Write-Host
    foreach ($n in $verdict.Notes) { Write-Host "  AVISO: $n" -ForegroundColor Yellow }
    foreach ($f in $verdict.Fails) { $fails.Add($f) }
    $last = $script:rows[-1]
    if (($script:rows | Where-Object { $_.fg -gt 1 }).Count -gt 0) { $fails.Add("hubo mas de un video en primer plano montado a la vez") }
    if (($script:rows | Where-Object { -not $_.same }).Count -gt 0) { $fails.Add("el video de fondo cambio de nodo (se remonto) durante la prueba") }
    if ($last.failed -gt 0) { $fails.Add("hubo $($last.failed) comandos fallidos (command.failed) durante la prueba") }
    if ($last.longOver100 -gt 0) { $fails.Add("el panel tuvo $($last.longOver100) tareas largas de 100 ms o mas") }
    if ($script:nextFail -gt 0) { $fails.Add("«seguir con el siguiente» fallo $($script:nextFail) de $($script:nextOk + $script:nextFail) veces") }
    if ($script:backFail -gt 0) { $fails.Add("«volver» no quito el video $($script:backFail) de $($script:backOk + $script:backFail) veces") }
    if (($script:rows | Where-Object { -not $_.unchanged }).Count -gt 0 -or ($defaultAfter -and $defaultAfter -ne $defaultBefore)) { $fails.Add("el dispositivo predeterminado de Windows CAMBIO durante la prueba (la aplicacion no debe cambiarlo; ¿lo cambio Windows al conectar un dispositivo?)") }
    if ($last.logErrors -gt 0) { $fails.Add("el registro tiene $($last.logErrors) lineas de error") }
    if ($leak) { $fails.Add("el registro contiene nombres de archivo del operador") }
    Write-Host ("Ciclos: {0} · «seguir» {1}/{2} · «volver» {3}/{4} · Silencio {5}/{6} · silencio tras detener {7}/{8} · concluyente: {9} · CSV: {10}" -f $script:cycle, $script:nextOk, ($script:nextOk + $script:nextFail), $script:backOk, ($script:backOk + $script:backFail), $script:silenceOk, ($script:silenceOk + $script:silenceFail), $script:quietOk, ($script:quietOk + $script:quietFail), $verdict.Conclusive, $Out)
}
else { $fails.Add("no se tomaron muestras suficientes") }
if ($fails.Count -eq 0) { Write-Host "FALLOS: ninguno" -ForegroundColor Green; exit 0 }
Write-Host "FALLOS:" -ForegroundColor Red; $fails | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
exit 1

# Fundido entre modos maestros (v20) sobre la app REAL (Debug): mide en la salida la duracion efectiva de cada par de modos y comprueba que
# los atajos globales (pulsaciones REALES de Ctrl+Alt+Shift+B/L/C) y output.setMaster sin "fade" siguen cortando (1 fotograma, 0 intermedios).
# La salida se abre en ventana NORMAL (nunca en el proyector), los datos van a una carpeta temporal y NO suena nada (no reproduce medios).
# Uso:  powershell -File tools\mode-fade-test.ps1 [-BaseMs 300] [-Runs 5] [-KeepData]
# Mide con requestAnimationFrame y estilos calculados (opacidad de cortinas y capas): es la duracion del fundido en el compositor, no una captura de pantalla.
# Requisito: `npm run build` en frontend/ y DESPUES `dotnet build` (el script lo comprueba: un panel viejo daria medidas de un panel viejo).
param(
    [int]$BaseMs = 300,
    [int]$Runs = 5,
    [switch]$KeepData
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$protoV = [regex]::Match((Get-Content (Join-Path $root "frontend\src\ipc\protocol.ts") -Raw), 'PROTOCOL_VERSION\s*=\s*(\d+)').Groups[1].Value
if (-not $protoV) { throw 'No se pudo leer PROTOCOL_VERSION de frontend\src\ipc\protocol.ts' }
$exe = Get-ChildItem (Join-Path $root "backend\src\OakProyektor.App\bin\Debug") -Recurse -Filter OakProyektor.App.exe | Select-Object -First 1
if (-not $exe) { throw "Compila en Debug primero (npm run build en frontend/ y dotnet build)." }
$distIndex = Join-Path $root "frontend\dist\index.html"
if (-not (Test-Path $distIndex)) { throw "Falta frontend\dist: ejecuta npm run build en frontend/ y despues dotnet build." }
$srcNewest = (Get-ChildItem (Join-Path $root "frontend\src") -Recurse -File | Sort-Object LastWriteTime -Descending | Select-Object -First 1).LastWriteTime
if ((Get-Item $distIndex).LastWriteTime -lt $srcNewest) { throw "frontend\dist es MAS VIEJO que las fuentes: ejecuta npm run build en frontend/ y despues dotnet build." }
$distJs = Get-ChildItem (Join-Path $root "frontend\dist\assets") -Filter "output-*.js" | Select-Object -First 1
if (-not (Test-Path (Join-Path $exe.DirectoryName ("wwwroot\assets\" + $distJs.Name)))) { throw "La app no tiene la salida actual ($($distJs.Name)): ejecuta dotnet build despues de npm run build." }

$data = Join-Path $env:TEMP ("oak-modes-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory $data | Out-Null
$env:OAK_DATA_DIR = $data; $env:OAK_NO_DIALOG = "1"
$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = "--remote-debugging-port=0"

function Get-PortFor($which) { $dir = if ($which -eq "output") { "WebView2-output" } else { "WebView2" }; $f = Join-Path $data "cache\$dir\EBWebView\DevToolsActivePort"; if (Test-Path $f) { [int](Get-Content $f | Select-Object -First 1) } else { 0 } }
function Get-Targets($which) { $p = Get-PortFor $which; if ($p -eq 0) { return @() }; try { Invoke-RestMethod "http://127.0.0.1:$p/json" -TimeoutSec 2 } catch { @() } }
function Connect-Cdp($url) { $ws = New-Object System.Net.WebSockets.ClientWebSocket; $ws.ConnectAsync([Uri][string]($url | Select-Object -First 1), [Threading.CancellationToken]::None).Wait(5000) | Out-Null; return $ws }
$script:cdpId = 0
function Invoke-Cdp($ws, $method, $params = @{}, $timeoutMs = 8000) {
    $script:cdpId++; $id = $script:cdpId
    $json = @{ id = $id; method = $method; params = $params } | ConvertTo-Json -Depth 10 -Compress
    $ws.SendAsync([ArraySegment[byte]][Text.Encoding]::UTF8.GetBytes($json), [System.Net.WebSockets.WebSocketMessageType]::Text, $true, [Threading.CancellationToken]::None).Wait(5000) | Out-Null
    $deadline = [DateTime]::UtcNow.AddMilliseconds($timeoutMs); $buffer = New-Object byte[] 262144
    while ([DateTime]::UtcNow -lt $deadline) {
        $sb = New-Object Text.StringBuilder
        do { $left = [int]($deadline - [DateTime]::UtcNow).TotalMilliseconds; if ($left -le 0) { return $null }
            $cts = New-Object Threading.CancellationTokenSource($left)
            try { $r = $ws.ReceiveAsync([ArraySegment[byte]]$buffer, $cts.Token).GetAwaiter().GetResult() } catch { return $null }
            [void]$sb.Append([Text.Encoding]::UTF8.GetString($buffer, 0, $r.Count)) } while (-not $r.EndOfMessage)
        $msg = $sb.ToString() | ConvertFrom-Json
        if ($msg.id -eq $id) { return $msg }
    }
    return $null
}
function Eval($ws, $expr, $timeoutMs = 8000) {
    $expr = $expr.Replace('@@V@@', $protoV)
    $r = Invoke-Cdp $ws "Runtime.evaluate" @{ expression = $expr; awaitPromise = $true; returnByValue = $true } $timeoutMs
    if ($null -eq $r) { return $null }
    if ($r.result.exceptionDetails) { throw ("Error en la pagina: " + ($r.result.exceptionDetails | ConvertTo-Json -Depth 4 -Compress)) }
    return $r.result.result.value
}
function Send-Command($ws, [string]$type, $payload) {
    $json = $payload | ConvertTo-Json -Depth 8 -Compress
    [void](Eval $ws ("window.external.sendMessage(JSON.stringify({v:@@V@@,id:crypto.randomUUID(),kind:'command',type:'$type',payload:$json}));true"))
}
function Query($ws, [string]$type, $payload) {
    $json = $payload | ConvertTo-Json -Depth 8 -Compress
    $r = Eval $ws ("(async () => { const id = crypto.randomUUID(); return await new Promise((resolve) => { window.external.receiveMessage((raw) => { const m = JSON.parse(raw); if (m.id === id) resolve(JSON.stringify(m.payload)); }); window.external.sendMessage(JSON.stringify({ v:@@V@@, id, kind: 'query', type: '$type', payload: $json })); }); })()") 15000
    if ($r) { return ($r | ConvertFrom-Json).result } else { return $null }
}
Add-Type -Namespace Probe -Name Keys -MemberDefinition '[DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);'
function Press-Hotkey([byte]$vk) {
    foreach ($m in 0x11, 0x12, 0x10) { [Probe.Keys]::keybd_event($m, 0, 0, [UIntPtr]::Zero) }
    [Probe.Keys]::keybd_event($vk, 0, 0, [UIntPtr]::Zero); [Probe.Keys]::keybd_event($vk, 0, 2, [UIntPtr]::Zero)
    foreach ($m in 0x10, 0x12, 0x11) { [Probe.Keys]::keybd_event($m, 0, 2, [UIntPtr]::Zero) }
}

$fails = New-Object System.Collections.Generic.List[string]
function Check([bool]$ok, [string]$what) { if ($ok) { Write-Host "  ok    $what" } else { Write-Host "  FALLA $what" -ForegroundColor Red; $script:fails.Add($what) } }

$theme = @{ fontFamily = "Arial"; fontSize = 80; color = "#FFFFFF"; outlineWidth = 2; outlineColor = "#000000"; shadowBlur = 4; shadowOffset = 2; shadowColor = "#000000"; align = "center"; verticalAlign = "middle"; lineHeight = 1.2; marginTop = 60; marginRight = 60; marginBottom = 60; marginLeft = 60; autoFit = $true; minFontSize = 40 }
# Muestrea CADA fotograma: opacidad calculada de las dos cortinas y de la capa de contenido, y su visibilidad; solo anota cuando algo cambia.
$sampler = @'
window.__log = []; let last = '';
const q = (s) => document.querySelector(s);
const r2 = (v) => (+v).toFixed(2);
function frame() {
  const b = getComputedStyle(q('[data-layer=black]')), l = getComputedStyle(q('[data-layer=logo]')), c = getComputedStyle(q('[data-layer=content]'));
  const s = [r2(b.opacity), b.visibility, r2(l.opacity), l.visibility, r2(c.opacity), c.visibility].join('|');
  if (s !== last) { last = s; window.__log.push([performance.timeOrigin + performance.now(), s]); }
  requestAnimationFrame(frame);
}
requestAnimationFrame(frame); true
'@

function Measure-Change($cws, $ows, [scriptblock]$trigger, [int]$settleMs) {
    [void](Eval $ows "window.__log.length = 0; true")
    $t0 = [double](Eval $cws "Date.now()")
    & $trigger
    Start-Sleep -Milliseconds $settleMs
    $log = (Eval $ows "JSON.stringify(window.__log)") | ConvertFrom-Json
    if (-not $log -or $log.Count -eq 0) { return [pscustomobject]@{ lat = -1; span = -1; changes = 0; inter = 0 } }
    $first = [double]$log[0][0]; $last = [double]$log[$log.Count - 1][0]
    $inter = 0
    foreach ($e in $log) { $p = $e[1].Split('|'); foreach ($i in 0, 2, 4) { if ($p[$i] -ne '0.00' -and $p[$i] -ne '1.00') { $inter++; break } } }
    [pscustomobject]@{ lat = $first - $t0; span = $last - $first; changes = $log.Count; inter = $inter }
}
function Median($values) { $s = @($values | Sort-Object); $s[[int][math]::Floor($s.Count / 2)] }

$proc = $null
try {
    $proc = Start-Process $exe.FullName -PassThru
    Remove-Item Env:\WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS -ErrorAction SilentlyContinue
    $control = $null
    for ($i = 0; $i -lt 40 -and -not $control; $i++) { Start-Sleep -Milliseconds 500; $control = Get-Targets "control" | Where-Object { $_.type -eq "page" -and $_.url -match "index\.html" } | Select-Object -First 1 }
    if (-not $control) { throw "No aparecio el panel" }
    $cws = Connect-Cdp $control.webSocketDebuggerUrl
    Start-Sleep -Seconds 2
    $list = Query $cws "display.list" @{}
    $panelId = ($list.displays | Where-Object { $_.hostsPanel } | Select-Object -First 1).id
    Send-Command $cws "output.open" @{ displayId = $panelId }
    $output = $null
    for ($i = 0; $i -lt 40 -and -not $output; $i++) { Start-Sleep -Milliseconds 500; $output = Get-Targets "output" | Where-Object { $_.type -eq "page" -and $_.url -match "output\.html" } | Select-Object -First 1 }
    if (-not $output) { throw "No aparecio la salida" }
    $ows = Connect-Cdp $output.webSocketDebuggerUrl
    Start-Sleep -Seconds 2
    Send-Command $cws "settings.setModeFade" @{ fadeMs = $BaseMs }
    Send-Command $cws "output.setMaster" @{ master = "live" }
    Send-Command $cws "output.setBackground" @{ kind = "color"; path = $null; color = "#1E3A8A"; muted = $true; transitionMs = 0 }
    Send-Command $cws "output.showContent" @{ blocks = @("Texto sintetico de prueba"); theme = $theme; transitionMs = 0 }
    Start-Sleep -Milliseconds 1500
    $status = Query $cws "output.getState" @{}
    Check ($status.window.modeFadeMs -eq $BaseMs) "el panel recibe del backend la duracion confirmada: modeFadeMs = $($status.window.modeFadeMs)"
    [void](Eval $ows $sampler)
    Start-Sleep -Milliseconds 500

    # Duraciones esperadas (derivadas de la base): una cortina contra Live/Texto limpio = base; Live<->Texto limpio y Logo<->Negro = 2/3.
    $short = [int][math]::Round($BaseMs * 2.0 / 3.0)
    $pairs = @(
        @("live", "black", $BaseMs), @("black", "live", $BaseMs), @("live", "logo", $BaseMs), @("logo", "live", $BaseMs),
        @("live", "clearText", $short), @("clearText", "live", $short), @("logo", "black", $short), @("black", "logo", $short))
    Write-Host "== Botones del panel (output.setMaster con fade:true), base $BaseMs ms, $Runs repeticiones por par =="
    $rows = @()
    foreach ($p in $pairs) {
        $from = $p[0]; $to = $p[1]; $expected = [int]$p[2]
        $samples = @()
        1..$Runs | ForEach-Object {
            Send-Command $cws "output.setMaster" @{ master = $from }; Start-Sleep -Milliseconds ($BaseMs + 500)
            $samples += Measure-Change $cws $ows { Send-Command $cws "output.setMaster" @{ master = $to; fade = $true } } ($BaseMs + 600)
        }
        $span = [math]::Round((Median ($samples.span)), 0); $lat = [math]::Round((Median ($samples.lat)), 0); $inter = ($samples.inter | Measure-Object -Maximum).Maximum
        $rows += [pscustomobject]@{ par = "$from->$to"; esperadoMs = $expected; medidoMs = $span; latenciaMs = $lat; intermedios = $inter }
        # Logo<->Negro es una sola cortina que se quita de golpe al final: el "intermedio" es el retardo, no un fundido. Se comprueba la duracion total.
        Check ([math]::Abs($span - $expected) -le 60) "$from->$to dura ${span} ms (esperado $expected +-60)"
    }
    $rows | Format-Table -AutoSize | Out-String -Width 200 | Write-Host

    Write-Host "== Corte inmediato: output.setMaster SIN fade y atajos globales REALES (Ctrl+Alt+Shift+B/L/C) =="
    $cuts = @(
        @("sin fade live->black", { Send-Command $cws "output.setMaster" @{ master = "black" } }, "live"),
        @("sin fade black->live", { Send-Command $cws "output.setMaster" @{ master = "live" } }, "black"),
        @("atajo B (live->black)", { Press-Hotkey 0x42 }, "live"),
        @("atajo B (black->live)", { Press-Hotkey 0x42 }, "black"),
        @("atajo L (live->logo)", { Press-Hotkey 0x4C }, "live"),
        @("atajo L (logo->live)", { Press-Hotkey 0x4C }, "logo"),
        @("atajo C (live->clear)", { Press-Hotkey 0x43 }, "live"),
        @("atajo C (clear->live)", { Press-Hotkey 0x43 }, "clearText"))
    foreach ($c in $cuts) {
        Send-Command $cws "output.setMaster" @{ master = $c[2] }; Start-Sleep -Milliseconds ($BaseMs + 500)
        $m = Measure-Change $cws $ows $c[1] 900
        Check ($m.changes -eq 1 -and $m.inter -eq 0 -and $m.span -eq 0) "$($c[0]): corte en 1 fotograma, 0 intermedios (cambios=$($m.changes), intermedios=$($m.inter), duracion=$([math]::Round($m.span,0)) ms)"
    }
    Write-Host "== Ajuste en 0 = corte tambien desde el boton =="
    Send-Command $cws "settings.setModeFade" @{ fadeMs = 0 }; Start-Sleep -Milliseconds 300
    Send-Command $cws "output.setMaster" @{ master = "live" }; Start-Sleep -Milliseconds 600
    $m = Measure-Change $cws $ows { Send-Command $cws "output.setMaster" @{ master = "black"; fade = $true } } 900
    Check ($m.changes -eq 1 -and $m.inter -eq 0) "con el ajuste en 0 ms el boton corta (cambios=$($m.changes), intermedios=$($m.inter))"
    Write-Host "== Ultima orden gana: Live -> Negro y, a mitad, Live otra vez =="
    Send-Command $cws "settings.setModeFade" @{ fadeMs = 1000 }; Start-Sleep -Milliseconds 300
    Send-Command $cws "output.setMaster" @{ master = "live" }; Start-Sleep -Milliseconds 1500
    [void](Eval $ows "window.__log.length = 0; true")
    Send-Command $cws "output.setMaster" @{ master = "black"; fade = $true }; Start-Sleep -Milliseconds 400
    Send-Command $cws "output.setMaster" @{ master = "live"; fade = $true }; Start-Sleep -Milliseconds 1600
    $log = (Eval $ows "JSON.stringify(window.__log)") | ConvertFrom-Json
    $blackOps = @($log | ForEach-Object { [double]($_[1].Split('|')[0]) })
    $max = ($blackOps | Measure-Object -Maximum).Maximum
    $jump = $false; for ($i = 1; $i -lt $blackOps.Count; $i++) { if ([math]::Abs($blackOps[$i] - $blackOps[$i - 1]) -gt 0.25) { $jump = $true } }
    Check ($max -lt 0.95 -and $blackOps[-1] -eq 0) "a mitad del fundido (400 ms de 1000) la cortina no llego a opaca (max $max) y termina en 0"
    Check (-not $jump) "la opacidad de la cortina no da saltos al invertir el fundido (pasos de muestra: $($blackOps.Count))"
}
finally {
    if ($proc -and -not $proc.HasExited) { try { [void]$proc.CloseMainWindow(); Start-Sleep 2; if (-not $proc.HasExited) { $proc.Kill() } } catch {} }
    Start-Sleep 1
    if (-not $KeepData) { Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue }
}
if ($fails.Count -gt 0) { Write-Host "`nFALLOS: $($fails.Count)" -ForegroundColor Red; $fails | ForEach-Object { Write-Host " - $_" -ForegroundColor Red }; exit 1 }
Write-Host "`nTODO CORRECTO"

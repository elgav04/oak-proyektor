# Prueba del VEREDICTO de la resistencia (tools\SoakVerdict.ps1) con series SINTETICAS: no abre la aplicacion, no suena nada, tarda un segundo.
#   powershell -File tools\soak-verdict-test.ps1        (codigo de salida 0 = todo correcto)
# Comprueba que el veredicto atrapa lo que el antiguo («3 primeras contra 3 ultimas con limite fijo») dejaba pasar y que no se deja engañar por el ruido.
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "SoakVerdict.ps1")

$script:failures = New-Object System.Collections.Generic.List[string]
function Check([string]$name, [bool]$condition, [string]$detail = "") {
    if ($condition) { Write-Host "  ok   $name" -ForegroundColor Green } else { Write-Host "  FALLA $name $detail" -ForegroundColor Red; $script:failures.Add($name) }
}

$rng = New-Object System.Random 12345
function Noise([double]$amp) { ($rng.NextDouble() * 2 - 1) * $amp }

# Serie de una hora, una muestra cada 30 s (121 filas). Cada metrica es base + pendiente·horas + ruido; las que no se indican quedan planas.
function New-Series([hashtable]$over = @{}, [int]$seconds = 3600, [int]$step = 30) {
    $rows = New-Object System.Collections.Generic.List[object]
    for ($t = 0; $t -le $seconds; $t += $step) {
        $h = $t / 3600.0
        $row = [ordered]@{ t = $t; appMB = 300 + (Noise 6); panelMB = 400 + (Noise 8); outputMB = 650 + (Noise 10); outHeap = 12 + (Noise 0.8); nodes = 400 + [math]::Round((Noise 6)); handles = 900 + [math]::Round((Noise 15)); threads = 60 + [math]::Round((Noise 2)); dropped = [math]::Floor($t / 60.0) * 2 }
        foreach ($k in $over.Keys) { $row[$k] = & $over[$k] $t $h $row[$k] }
        $rows.Add([pscustomobject]$row)
    }
    return $rows.ToArray()
}
function Has-Fail($v, [string]$pattern) { @($v.Fails | Where-Object { $_ -match $pattern }).Count -gt 0 }

Write-Host "Sin fuga: ruido normal -> no falla"
$v = Get-SoakVerdict -Rows (New-Series)
Check "serie plana con ruido: concluyente y sin fallos" ($v.Conclusive -and $v.Fails.Count -eq 0) ($v.Fails -join " | ")

Write-Host "Fuga LENTA que el veredicto antiguo dejaba pasar (limite fijo de 150 MB)"
$v = Get-SoakVerdict -Rows (New-Series @{ appMB = { param($t, $h, $x) $x + 48 * $h } })        # 48 MB/hora: el antiguo veia +48 < 150 y pasaba
Check "48 MB/hora en la aplicacion se detecta" (Has-Fail $v '^appMB crece') ($v.Fails -join " | ")
$v = Get-SoakVerdict -Rows (New-Series @{ outputMB = { param($t, $h, $x) $x + 70 * $h } })
Check "70 MB/hora en la salida se detecta" (Has-Fail $v '^outputMB crece') ($v.Fails -join " | ")
$v = Get-SoakVerdict -Rows (New-Series @{ outHeap = { param($t, $h, $x) $x + 15 * $h } })
Check "15 MB/hora del monton de JS se detecta" (Has-Fail $v '^outHeap crece') ($v.Fails -join " | ")

Write-Host "Handles e hilos (el antiguo los recogia pero no los juzgaba)"
$v = Get-SoakVerdict -Rows (New-Series @{ handles = { param($t, $h, $x) $x + 300 * $h } })
Check "fuga de handles se detecta" (Has-Fail $v '^handles crece') ($v.Fails -join " | ")
$v = Get-SoakVerdict -Rows (New-Series @{ threads = { param($t, $h, $x) $x + 20 * $h } })
Check "fuga de hilos se detecta" (Has-Fail $v '^threads crece') ($v.Fails -join " | ")

Write-Host "Un pico del principio NO tapa una fuga ni la inventa"
$spike = { param($t, $h, $x) if ($t -lt 240) { $x + 500 } else { $x } }                        # arranque: +500 MB que luego baja (calentamiento)
$v = Get-SoakVerdict -Rows (New-Series @{ appMB = $spike })
Check "pico de arranque sin fuga: no falla" ($v.Fails.Count -eq 0) ($v.Fails -join " | ")
$v = Get-SoakVerdict -Rows (New-Series @{ appMB = { param($t, $h, $x) $base = if ($t -lt 240) { $x + 500 } else { $x }; $base + 60 * $h } })
Check "pico de arranque MAS fuga real: la fuga se detecta (el antiguo la tapaba)" (Has-Fail $v '^appMB crece') ($v.Fails -join " | ")

Write-Host "El ruido no decide"
$v = Get-SoakVerdict -Rows (New-Series @{ panelMB = { param($t, $h, $x) if ($t -eq 1800) { $x + 60 } else { $x } } })   # UNA muestra atipica de +60 MB
Check "un valor atipico aislado no cuenta como fuga" (-not (Has-Fail $v '^panelMB crece') -and -not (Has-Fail $v '^panelMB salto')) ($v.Fails -join " | ")
$v = Get-SoakVerdict -Rows (New-Series @{ appMB = { param($t, $h, $x) 300 + (Noise 25) } })                       # ruido grande y plano
Check "ruido grande y plano no falla" ($v.Fails.Count -eq 0) ($v.Fails -join " | ")

Write-Host "Respaldo: un salto tardio"
$v = Get-SoakVerdict -Rows (New-Series @{ appMB = { param($t, $h, $x) if ($t -ge 3300) { $x + 400 } else { $x } } })
Check "un salto de +400 MB al final falla aunque no sea una recta" (Has-Fail $v '^appMB salto') ($v.Fails -join " | ")

Write-Host "Fotogramas perdidos"
$v = Get-SoakVerdict -Rows (New-Series @{ dropped = { param($t, $h, $x) [math]::Floor($t / 60.0) * 60 } })       # 60 por minuto
Check "60 fotogramas perdidos por minuto fallan" (Has-Fail $v 'fotogramas por minuto') ($v.Fails -join " | ")
$v = Get-SoakVerdict -Rows (New-Series @{ dropped = { param($t, $h, $x) -1 } })
Check "contador no disponible (-1) se ignora" (-not (Has-Fail $v 'fotogramas')) ($v.Fails -join " | ")

Write-Host "Silencio real"
$v = Get-SoakVerdict -Rows (New-Series) -SilenceFail 2
Check "«Silencio» que no calla falla" (Has-Fail $v 'Silencio') ($v.Fails -join " | ")
$v = Get-SoakVerdict -Rows (New-Series) -QuietFail 1
Check "sonido despues de detener falla" (Has-Fail $v 'SIGUIO sonando') ($v.Fails -join " | ")

Write-Host "Corrida corta (humo): no concluyente, no falla por tendencias"
$v = Get-SoakVerdict -Rows (New-Series @{ appMB = { param($t, $h, $x) $x + 5000 * $h } } -seconds 180 -step 10)
Check "3 minutos con una pendiente enorme: se avisa que no es concluyente" ((-not $v.Conclusive) -and $v.Notes.Count -ge 1) ($v.Notes -join " | ")
Check "y no falla por pendiente (solo el salto duro, si lo hubiera)" (-not (Has-Fail $v 'crece')) ($v.Fails -join " | ")
$v = Get-SoakVerdict -Rows @()
Check "sin muestras falla" ($v.Fails.Count -eq 1)

Write-Host ""
if ($script:failures.Count -eq 0) { Write-Host "TODO CORRECTO" -ForegroundColor Green; exit 0 }
Write-Host ("FALLARON {0}: {1}" -f $script:failures.Count, ($script:failures -join "; ")) -ForegroundColor Red
exit 1

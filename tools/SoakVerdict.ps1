# Veredicto de la prueba de RESISTENCIA (tools\media-soak-test.ps1), separado de ella para poder probarlo SIN abrir la aplicacion (tools\soak-verdict-test.ps1).
#
# Por que no basta «promedio de las 3 primeras muestras contra el de las 3 ultimas con un limite fijo» (hallazgo I6 de docs\REVISION_MEDIOS.md):
#   - una fuga LENTA pasa (2 MB/min son 120 MB en una hora, bajo un limite de 150 MB);
#   - un pico del principio (se acaba de generar e importar el material, el JIT y las cachés se calientan) sube el «inicio» y TAPA una fuga real;
#   - un calentamiento normal da falsos positivos, y un solo valor atipico puede decidirlo todo.
# Aqui: (1) se DESCARTA el calentamiento; (2) se ajusta una RECTA (minimos cuadrados) a todas las muestras que quedan y se juzga la PENDIENTE por hora; (3) la pendiente solo cuenta si la recta
# explica los datos (r2) y el crecimiento ajustado es mayor que el ruido: asi un solo valor atipico no decide; (4) quedan como respaldo el limite duro del maximo (un salto tardio) y la tasa de
# fotogramas perdidos del fondo; (5) tambien se juzgan los handles y los hilos del proceso (una fuga de WASAPI o Media Foundation se ve ahi) y el silencio real tras detener y tras «Silencio».
# Una corrida CORTA (humo) no es concluyente: se dice, y no falla por tendencias.

# Metrica -> limite de crecimiento por HORA, crecimiento ajustado minimo para contarlo y salto duro del maximo sobre el comienzo (unidades de la metrica).
$script:SoakLimits = [ordered]@{
    appMB    = @{ perHour = 30;  minGrowth = 10; hardJump = 150 }
    panelMB  = @{ perHour = 30;  minGrowth = 10; hardJump = 150 }
    outputMB = @{ perHour = 40;  minGrowth = 15; hardJump = 150 }
    outHeap  = @{ perHour = 10;  minGrowth = 4;  hardJump = 20 }
    nodes    = @{ perHour = 30;  minGrowth = 20; hardJump = 50 }
    handles  = @{ perHour = 150; minGrowth = 100; hardJump = 1000 }
    threads  = @{ perHour = 6;   minGrowth = 5;  hardJump = 60 }
}

function Get-LinearTrend {
    # Recta y = a + b·x por minimos cuadrados con x en HORAS. Devuelve la pendiente por hora, r2 y el crecimiento ajustado a lo largo de la ventana.
    param([double[]]$T, [double[]]$Y)
    $n = $T.Count
    if ($n -lt 2) { return [pscustomobject]@{ slope = 0.0; r2 = 0.0; growth = 0.0; n = $n } }
    $x = $T | ForEach-Object { $_ / 3600.0 }
    $mx = ($x | Measure-Object -Average).Average; $my = ($Y | Measure-Object -Average).Average
    $sxx = 0.0; $sxy = 0.0; $syy = 0.0
    for ($i = 0; $i -lt $n; $i++) { $dx = $x[$i] - $mx; $dy = $Y[$i] - $my; $sxx += $dx * $dx; $sxy += $dx * $dy; $syy += $dy * $dy }
    if ($sxx -le 0) { return [pscustomobject]@{ slope = 0.0; r2 = 0.0; growth = 0.0; n = $n } }
    $slope = $sxy / $sxx
    $r2 = if ($syy -le 0) { 0.0 } else { ($slope * $slope * $sxx) / $syy }
    $span = ($x | Measure-Object -Maximum).Maximum - ($x | Measure-Object -Minimum).Minimum
    [pscustomobject]@{ slope = $slope; r2 = $r2; growth = $slope * $span; n = $n }
}

function Get-SoakVerdict {
    <#
      $Rows: objetos con t (segundos desde el inicio) y las metricas de $SoakLimits, mas dropped (fotogramas perdidos ACUMULADOS del fondo; -1 = no disponible).
      Devuelve { Fails (lista de textos), Conclusive, Trends (tabla), Notes }.
    #>
    param(
        [object[]]$Rows,
        [double]$WarmupSeconds = -1,
        [int]$SilenceFail = 0, [int]$QuietFail = 0,
        [double]$MinSpanSeconds = 600, [int]$MinSamples = 8,
        [double]$DroppedPerMinuteLimit = 20
    )
    $fails = New-Object System.Collections.Generic.List[string]
    $notes = New-Object System.Collections.Generic.List[string]
    $trends = New-Object System.Collections.Generic.List[object]
    if ($Rows.Count -lt 2) { $fails.Add("no se tomaron muestras suficientes"); return [pscustomobject]@{ Fails = $fails; Conclusive = $false; Trends = $trends; Notes = $notes } }

    $total = ($Rows | Measure-Object -Property t -Maximum).Maximum
    if ($WarmupSeconds -lt 0) { $WarmupSeconds = [math]::Min(300.0, 0.2 * $total) }   # los primeros 5 min (o el 20 % de una corrida corta) no cuentan
    $kept = @($Rows | Where-Object { $_.t -ge $WarmupSeconds })
    if ($kept.Count -lt 2) { $kept = @($Rows) ; $notes.Add("casi todo fue calentamiento: se juzga con todas las muestras") }
    $span = ($kept | Measure-Object -Property t -Maximum).Maximum - ($kept | Measure-Object -Property t -Minimum).Minimum
    $conclusive = ($span -ge $MinSpanSeconds -and $kept.Count -ge $MinSamples)
    if (-not $conclusive) { $notes.Add(("corrida corta ({0:N0} s y {1} muestras tras el calentamiento): las tendencias NO son concluyentes; sirve como humo, no como prueba de resistencia" -f $span, $kept.Count)) }

    foreach ($name in $script:SoakLimits.Keys) {
        $lim = $script:SoakLimits[$name]
        $t = [double[]]@($kept | ForEach-Object { [double]$_.t })
        $y = [double[]]@($kept | ForEach-Object { [double]$_.$name })
        $fit = Get-LinearTrend -T $t -Y $y
        $head = @($y | Select-Object -First ([math]::Min(3, $y.Count)) | Sort-Object)
        $base = $head[[int][math]::Floor(($head.Count - 1) / 2)]               # mediana del comienzo (ya sin calentamiento)
        $maxv = ($y | Measure-Object -Maximum).Maximum
        $trends.Add([pscustomobject]@{ metrica = $name; pendiente_por_hora = [math]::Round($fit.slope, 1); r2 = [math]::Round($fit.r2, 2); crecimiento_ajustado = [math]::Round($fit.growth, 1); salto_maximo = [math]::Round($maxv - $base, 1) })
        if ($conclusive -and $fit.slope -gt $lim.perHour -and $fit.r2 -ge 0.3 -and $fit.growth -ge $lim.minGrowth) {
            $fails.Add(("{0} crece {1:N1}/hora (limite {2}; r2 {3:N2}, {4:N1} en la ventana): posible fuga; mira el CSV" -f $name, $fit.slope, $lim.perHour, $fit.r2, $fit.growth))
        }
        if ($maxv - $base -gt $lim.hardJump) {   # respaldo: un salto tardio o enorme falla aunque no sea una recta
            $fails.Add(("{0} salto {1:N1} sobre el comienzo (limite {2}) en algun momento de la prueba" -f $name, ($maxv - $base), $lim.hardJump))
        }
    }

    # Fotogramas perdidos del fondo: tasa por minuto (el contador es acumulado).
    $withDropped = @($kept | Where-Object { $null -ne $_.dropped -and $_.dropped -ge 0 })
    if ($conclusive -and $withDropped.Count -ge 2) {
        $dm = (($withDropped | Select-Object -Last 1).t - ($withDropped | Select-Object -First 1).t) / 60.0
        if ($dm -gt 0) {
            $rate = (($withDropped | Select-Object -Last 1).dropped - ($withDropped | Select-Object -First 1).dropped) / $dm
            if ($rate -gt $DroppedPerMinuteLimit) { $fails.Add(("el video de fondo pierde {0:N1} fotogramas por minuto (limite {1})" -f $rate, $DroppedPerMinuteLimit)) }
        }
    }

    if ($SilenceFail -gt 0) { $fails.Add("«Silencio» no dejo callada la pista (o siguio sonando) $SilenceFail veces") }
    if ($QuietFail -gt 0) { $fails.Add("tras detener la pista y el video SIGUIO sonando la aplicacion $QuietFail veces") }
    [pscustomobject]@{ Fails = $fails; Conclusive = $conclusive; Trends = $trends; Notes = $notes }
}

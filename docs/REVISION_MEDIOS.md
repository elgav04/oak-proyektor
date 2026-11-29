# Revisión del módulo de medios y audio (protocolo v19, migraciones 13–14)

Revisión de SOLO LECTURA (2026-11-29) de la biblioteca de medios, el audio (NAudio), Silencio, el elemento MEDIA en las listas, el fondo por canción y el protocolo v19. Hasta `cd96a10`, el código no tenía cambios sin guardar.
Marcas: **[VERIFICADO]** = lo comprobé leyendo el código o ejecutando algo; **[A PROBAR]** = hipótesis que pide hardware o una prueba manual.
No ejecuté ningún `tools\*.ps1` (todos lanzan la aplicación). No hay letras, ni texto bíblico, ni medios de terceros en este informe.

## Resumen (5 líneas)

1. **Un hallazgo CRÍTICO de pérdida de datos**: al arrancar, el mantenimiento de la biblioteca BORRA para siempre todo archivo de `media\files` que no tenga fila en la BD. Restaurar un respaldo de la BD anterior a unas importaciones, o copiar la carpeta `media` a otra instalación (el respaldo manual que recomienda CLAUDE.md), borra esos medios sin avisar.
2. Está bien hecho: la importación (SHA-256, parciales, duplicados, disco lleno), las URL `file://`, el dispositivo por id (nunca salta a otro), Silencio (pausa, nunca reanuda, no toca alertas), la migración 14 y el fondo por canción.
3. Hay cuatro riesgos IMPORTANTES en vivo. «Seguir con el siguiente» puede pisar una orden del operador recién dada. Reanudar una pista puede abrir el dispositivo en el carril EN VIVO. Un fallo pasajero al enumerar dispositivos se toma por «dispositivo perdido» y pausa la pista. El audio se «verifica» con el decodificador de Chromium, pero suena con el de Media Foundation.
4. Los scripts de `tools\` lanzan la aplicación ANTES de su `try`, y la instancia única es por carpeta de datos. Una instancia de prueba huérfana puede convivir con la real y quedarse con los atajos globales (Ctrl+Alt+Shift+M/B/S…). Eso explica bien los dos `OakProyektor.App` simultáneos.
5. Recomendación: **todavía no ensayar un culto completo con medios reales importados**. Primero corregir el crítico (C1) y el de «seguir» (I1), o al menos no restaurar respaldos ni copiar `media` hasta entonces. Después sí ensayar, con la lista de pruebas manuales de abajo.

## Aviso aparte (no es del módulo de medios): una prueba de C# falla por un error mío anterior

`TextFileIntegrityTests.No_versioned_text_file_contains_stray_control_characters` falla: «Caracteres de control en archivos de texto: CLAUDE.md:272 (0x0C)». **[VERIFICADO]**

- Lo introduje yo en el commit `0be9f58` (la reducción de CLAUDE.md de esta misma sesión). Escribí los resúmenes nuevos con una cadena de PowerShell entre comillas dobles.
- Por eso, en las líneas 272–284 de CLAUDE.md:
  - `` `f`` de `` `frontend`` se convirtió en un salto de página (0x0C);
  - las comillas invertidas de código (`` `Core/Songs` ``, etc.) desaparecieron.
- Los `docs/REF_*.md` están bien: el texto se movió sin interpretar.
- No lo corregí porque esta tarea prohíbe editar otros archivos.
- **Arreglo (1 minuto)**: reescribir esos cuatro párrafos de resumen con sus comillas de código y sin el 0x0C, y volver a correr `dotnet test`.

---

## Hallazgos por severidad

### CRÍTICO

**C1. El mantenimiento borra medios «huérfanos» sin preguntar: pérdida de datos al restaurar la BD o copiar `media`**

- **Dónde**:
  - `backend/src/OakProyektor.App/Media/MediaLibraryMaintenance.cs:24-32`: `VerifyAsync` lee TODAS las filas y borra todo archivo de `files\` y `thumbs\` que no esté entre ellas.
  - Corre en cada arranque (`ApplicationHost.cs:287`) y con «Verificar biblioteca».
  - **[VERIFICADO]** en código.
- **Escenario**:
  - (a) El operador sigue el procedimiento documentado: `--restore-backup` con una copia de ayer, y hoy había importado tres videos. Al abrir la aplicación, los tres archivos se borran (no hay fila que los «conozca»).
  - (b) Se pierde o se rehace la BD (se crea vacía), o se copia la carpeta `media` respaldada a mano a un equipo nuevo. Al arrancar se borra **toda** la biblioteca.
  - (c) Un fallo raro de la BD hace que `AllAsync` devuelva menos filas: el mismo efecto.
  - CLAUDE.md dice que la red de seguridad de `media` es copiarla a mano. Con este código, esa copia se destruye al primer arranque si la BD no coincide.
- **Arreglo propuesto**:
  - (1) No borrar nunca automáticamente: mover a `media\quarantine\` y registrar solo el conteo.
  - (2) Mejor aún, «readoptar»: el nombre del archivo ES su SHA-256, así que se puede recrear la fila (`Name` = «Recuperado AAAA-MM-DD», estado `PENDING`) y el verificador del panel la vuelve a sondear.
  - (3) Si se quiere seguir borrando, solo lo que se sabe que es de una importación cortada. Por ejemplo, un marcador `tmp\<sha>.moving` escrito antes del `File.Move` y borrado tras el `INSERT`.
  - Añadir un test: «restaurar una BD sin la fila ⇒ el archivo NO se pierde».
- [A PROBAR] reproducirlo en una carpeta de datos temporal (pasos en la lista manual, §P1).

### IMPORTANTE

**I1. «Seguir con el siguiente» (video) puede pisar una orden del operador dada en el último instante**

- **Dónde**: `frontend/src/control/lists/controller.ts:633-640`.
  - Para `target: "foreground"`, la guarda solo mira si el `origin` del video sigue en el estado confirmado.
  - No mira `requested`, es decir, lo que el operador acaba de pedir.
  - **[VERIFICADO]** en código.
- **Escenario**:
  - El video (al terminar: seguir) llega al final.
  - Justo antes, el operador pulsa Enter sobre otra canción X, o Ctrl+→ dos veces para saltarse un elemento.
  - Su `media.stop` y su `output.showContent` van en camino, pero el `media.ended` ya está en la cola de salida. El panel lo recibe con el estado aún mostrando el video.
  - El panel proyecta el elemento siguiente al video y tapa a X: el operador ve algo que no pidió.
  - La ventana de tiempo es corta (decenas de ms), pero el gesto es muy natural («ya termina, paso a lo siguiente»).
- **Arreglo**:
  - Exigir además que no haya una petición más nueva para otro elemento: `!(r && r.itemId !== p.origin.itemId && r.at > momentoDeActivarElVideo)`.
  - O, más simple: `get().requested?.itemId === p.origin.itemId` (lo último que pidió el operador ES ese video, sin importar cuánto hace).
  - Test: Enter sobre otra fila y, a continuación, `media.ended` con el estado viejo ⇒ no se proyecta nada nuevo.
- **Menor relacionado**: `OutputController.Foreground.cs:129-134` publica `media.ended` aunque `ForegroundEngine.Ended` no haya aplicado nada (video ya reemplazado, informe repetido tras recargar la salida). Publicarlo solo si el estado cambió.

**I2. Reanudar una pista puede abrir el dispositivo y el archivo en el carril EN VIVO**

- **Dónde**:
  - `media.resume` va por el carril en vivo (`IpcPriority.cs:57`, caso por defecto).
  - Con la pista terminada, con error o con `deviceLost`, `AudioEngine.Resume` llama a `ReopenAndPlay` y este a `_backend.Open(...)` (`AudioEngine.cs:157-176`): WASAPI + `MediaFoundationReader`, que lee el disco.
  - Ocurre en el hilo del carril, de forma síncrona.
  - **[VERIFICADO]** en código.
- **Escenario**:
  - Una pista perdió la interfaz USB. El operador la reconecta y pulsa ▶ en la pista.
  - Si abrir el dispositivo tarda (USB o Bluetooth recién enumerado; se conocen aperturas WASAPI de segundos), los versículos y las diapositivas que se proyectan mientras tanto esperan en el mismo carril.
  - Lo mismo, en menor grado: `audio.getState`, `audio.setDevice` y la publicación de `audio.stateChanged` enumeran dispositivos COM (`AudioService.GetState`) en ese carril.
  - Contradice la regla de CLAUDE.md: «un handler de este carril solo toca memoria o consultas cortas».
- **Arreglo**:
  - Si `Resume` necesita reabrir, hacerlo en el pool (como ya hace la reanudación automática, `AudioEngine.cs:274`) y volver al instante.
  - O enviar `media.resume` con `target: track` al carril lento.
  - Para `GetState`, cachear la lista de dispositivos (el enumerador ya la calcula cada 2 s para la firma).
- [A PROBAR] cuánto tarda de verdad abrir el USB de la mezcladora recién conectado.

**I3. Un fallo pasajero al enumerar dispositivos se toma por «dispositivo perdido» y pausa la pista**

- **Dónde**:
  - `NAudioDeviceEnumerator.GetActiveDevices` devuelve una lista VACÍA ante cualquier excepción COM (`NAudioDeviceEnumerator.cs:81-85`).
  - `AudioEngine.OnDevicesChanged` lo interpreta como que el dispositivo abierto no está (`AudioEngine.cs:266`, `IsActive`) y llama a `MarkLostLocked`: pausa y libera.
  - **[VERIFICADO]** en código.
- **Escenario**:
  - Música de fondo sonando por la mezcladora. Windows tarda o falla una enumeración (pasa al conectar otro USB o un auricular Bluetooth): la firma cambia, llega `Changed` y la pista se pausa.
  - Con `resumeOnDeviceReturn` apagado (por defecto), queda callada hasta que el operador lo note.
  - También pausa con un parpadeo de milisegundos del propio USB (sin antirrebote). Eso es lo que dice el diseño, pero conviene dejarlo explícito.
- **Arreglo**:
  - Que el enumerador distinga «no pude leer» (`null`) de «no hay ninguno», y no marcar la pérdida por un fallo de lectura.
  - Usar como señal principal la del propio flujo (`AUDCLNT_E_DEVICE_INVALIDATED` en `OnStopped`, ya implementada).
  - Antirrebote de ≈ 1 s para la vía de la lista.
- [A PROBAR] con el USB real: conectar y desconectar OTRO dispositivo durante una pista.

**I4. El audio se «verifica» con el decodificador equivocado**

- **Dónde**:
  - La verificación de reproducibilidad de los AUDIOS la hace el `<audio>` de Chromium en el panel (`frontend/src/control/media/verifier.ts:110-135`, `canplay`).
  - Las pistas las reproduce Media Foundation en C# (`NAudioBackend.cs:127`).
  - **[VERIFICADO]** en código.
- **Escenario**:
  - Un archivo que Chromium abre pero Media Foundation no (o al revés: un WAV ADPCM o de 24 bits, un M4A con un códec raro) queda «OK» (o «no soportado») sin serlo.
  - El primer aviso real es «No se pudo reproducir» en pleno culto.
- **Relacionado** (`NAudioBackend.cs:134-137`):
  - El estéreo hacia un dispositivo de más de 2 canales (HDMI de 6/8 canales) pasa sin convertir.
  - Se confía en que WASAPI compartido lo acepte.
  - [A PROBAR] con un dispositivo HDMI o 5.1.
- **Arreglo**:
  - Al importar o verificar un audio, abrir `MediaFoundationReader` en el backend, leer unos milisegundos (sin dispositivo) y guardar ese resultado como el estado del audio.

**I5. Dos procesos `OakProyektor.App` a la vez: instancia única por carpeta de datos + scripts que pueden dejar huérfanos**

- **Instancia única** (`SingleInstance.cs:21-26`):
  - El candado es `Local\Oak-Proyektor-<hash de la carpeta de datos>`. **[VERIFICADO]**
  - Por diseño, dos carpetas distintas conviven: instalada + desarrollo, o cualquier prueba con `OAK_DATA_DIR` temporal.
  - Las órdenes de consola de solo lectura (`--list-bibles`, `--show-verse`, `--verify-bible`) tampoco lo toman.
  - Cualquiera de esos casos explica dos procesos simultáneos. El candado NO se salta con la misma carpeta: eso está probado (`SingleInstanceTests`).
- **Atajos globales**:
  - Los atajos son del primero que los registra (`GlobalHotkeys.cs:41`).
  - Si una instancia de prueba (o una huérfana) está viva cuando se abre la real, Ctrl+Alt+Shift+M/B/C/L/R/A/S van a la de PRUEBA: la pausa de emergencia pausaría la ventana equivocada.
  - El panel real sí avisa de qué atajos no se pudieron registrar (`App.tsx:419-424`), incluido Silencio. **[VERIFICADO]**
- **Scripts**:
  - Los 12 scripts que lanzan la aplicación hacen `Start-Process` ANTES de su `try` (p. ej. `media-soak-test.ps1:37` frente al `try` de la línea 238; los demás, igual). **[VERIFICADO]**
  - Un error en ese tramo (un `-Out` inválido en `Set-Content`, `Add-Type` de `AudioMeter.cs`) deja la aplicación viva, con su salida y los atajos registrados.
  - Cerrar la ventana de la consola (en vez de Ctrl+C) no ejecuta el `finally`. [A PROBAR]
  - Además, si un script se ejecuta con `. .\tools\x.ps1` (en la misma sesión), `OAK_DATA_DIR` queda puesto: el siguiente `dotnet run` usaría una carpeta temporal que el script borra al terminar.
- **Arreglo**:
  - (1) `Start-Process` dentro del `try`.
  - (2) Cada script se niega a empezar si ya hay un `OakProyektor.App.exe` en ejecución.
  - (3) Restaurar `OAK_DATA_DIR` en el `finally`.
  - (4) Opcional en la aplicación: un segundo mutex global `Local\Oak-Proyektor-any` para AVISAR en el panel «hay otra instancia de Oak-Proyektor abierta (otra carpeta de datos)».

**I6. El veredicto de la prueba de resistencia es débil y se puede engañar**

- **Dónde**: `tools/media-soak-test.ps1:361-384`. **[VERIFICADO]**
- **Promedio de 3 contra 3**:
  - Compara el promedio de las 3 primeras muestras con el de las 3 últimas, con límites fijos de 150 MB (aplicación, panel, salida), 20 MB (montón) y 50 nodos.
  - Una fuga lenta pasa: 2 MB/min son 120 MB en una hora.
  - Un pico al principio (la generación del material y la importación acaban de ocurrir) sube el «inicio» y TAPA una fuga.
  - El calentamiento (JIT, cachés de WebView2) puede dar falsos positivos.
- **Recoge pero NO juzga**:
  - `app_handles` y `app_threads`: una fuga de handles o hilos de WASAPI/Media Foundation se vería ahí.
  - `bg_dropped_frames`.
  - Los fotogramas del video en primer plano: no se miden.
  - `session_peak`: ¿hay silencio de verdad tras Esc + detener?
- **No ejercita**: Silencio, cambio de dispositivo, borrar un medio, recargar el panel ni Freeze.
- **Huérfanos**: ver I5.
- **Arreglo**:
  - Descartar los primeros 5 minutos.
  - Pendiente por regresión lineal de todas las muestras, con límite por hora (p. ej. < 30 MB/h por proceso), además del máximo.
  - Juzgar handles e hilos (pendiente ≈ 0) y fotogramas perdidos del fondo (tasa).
  - Medir silencio real tras detener (pico de la sesión = 0).
  - Añadir Silencio y Freeze al ciclo.

### MENOR

- **M1. La validación de la fuente de importación no tiene tope de tiempo** (`MediaImportService.cs:73`):
  - `ImportSourceValidator.Validate` → `Probe` (abre el archivo con `FinalPathResolver`) corre antes del vigilante de 15 s.
  - Una ruta UNC caída puede colgar la importación minutos: «Cancelar» no responde y cualquier otra importación da `media.importBusy`.
  - Solo afecta a importar, no al culto.
  - Arreglo: meter la validación bajo el mismo vigilante. **[VERIFICADO]**
- **M2.** `MediaImportService.cs:126`: si el archivo final ya existe, se reutiliza sin comprobar su tamaño. Un archivo final dañado (disco) se aceptaría. Arreglo: comparar tamaño o hash. **[VERIFICADO]**
- **M3. Borrar un medio en uso como video en primer plano o como pista** (`MediaHandlers.cs:119-125`):
  - Solo se comprueba el FONDO. Se puede borrar el video o la pista que suenan.
  - Una pista mantiene el archivo abierto (`File.Delete` falla y queda un huérfano que C1 luego borraría).
  - Arreglo: `media.inUse` también si es el primer plano o la pista actual. **[VERIFICADO]**
- **M4. El origen de la pista se fija antes de que el motor acepte la orden** (`AudioService.cs:151`):
  - `PlayTrack` fija `_trackOrigin` antes de saber si el motor aceptará o fallará: un «reproducir» descartado (anterior a un Silencio) o fallido deja el origen de OTRA pista.
  - `AudioEngine.Play` libera la pista anterior antes de decidir (`AudioEngine.cs:97`) y, si se descarta, no llama a `Raise()` (línea 131): el panel sigue mostrando una pista que ya no existe.
  - Arreglo: fijar el origen solo si se instaló y publicar siempre. **[VERIFICADO]**
- **M5. El motor de audio enumera dispositivos con su candado tomado** (`AudioEngine.cs:263-267`, `IsActive` bajo `_gate`):
  - `StopAllNow` (el hilo de los atajos) y `media.pause` (carril de prioridad) esperan esa enumeración.
  - El hilo de los atajos es UNO para todos: un Silencio retenido así retrasa también Ctrl+Alt+Shift+M.
  - Arreglo: leer la lista fuera del candado y solo comparar dentro. **[VERIFICADO]** en código; [A PROBAR] si se nota.
- **M6. «Pausar el fondo» puede mostrar un fotograma congelado** (`frontend/src/output/foreground/cover.ts:9-13,29`):
  - Se pausa el fondo pasado `fadeInMs + 80 ms` desde que llega el estado, NO desde que el video decodificó su primer fotograma.
  - Si el video tarda en cargar (hasta 15 s antes de darlo por atascado), se ve el fondo CONGELADO a través de la caja transparente.
  - Solo con el ajuste activo (apagado por defecto).
  - Arreglo: que el reproductor exponga «ya se ve» y condicionar la pausa a eso. **[VERIFICADO]**
- **M7. Un único `try` protege todo el arranque de fondo** (`ApplicationHost.cs:247-278`):
  - Cubre ajustes, audio, vigilante del panel, atajos globales y sondeo de monitores.
  - Si resolver `AudioService` lanzara, no se registrarían los atajos NI arrancaría la política de seguridad de monitores.
  - Hoy los constructores capturan todo, pero es frágil. Arreglo: un `try` por servicio. **[VERIFICADO]**
- **M8. Privacidad en los registros**:
  - `OutputController.cs:206` registra `{FileName}` del fondo que falla. Para fondos de la biblioteca es el NOMBRE que el operador dio al medio (`MediaHandlers.cs:274` pasa `item.Name`). Contradice «los registros llevan solo ids».
  - `AudioEngine.cs:114` registra la excepción de apertura: el mensaje puede incluir la ruta de la copia, que contiene el nombre de usuario de Windows.
  - Arreglo: registrar el `mediaId` y el tipo de la excepción. **[VERIFICADO]** en código (no lo vi en un registro real).
- **M9. El nombre del mutex no sigue enlaces** (`SingleInstance.cs:23`):
  - Usa `GetFullPath` en minúsculas: dos rutas distintas a la MISMA carpeta (unión, `subst`, enlace) dan dos candados y dos escritores en la misma BD.
  - Poco probable en producción (`%LOCALAPPDATA%`). Arreglo: resolver la ruta final. **[VERIFICADO]**

---

## Lo que está bien (por punto pedido)

1. **Biblioteca**:
   - Copia a `tmp\*.partial` con `FileMode.CreateNew`, SHA-256 incremental, `Flush(true)` y renombrado al nombre = hash. **[VERIFICADO]**
   - Duplicado por contenido con índice único `IX_MediaItems_Sha256` y traducción a `media.duplicate`. **[VERIFICADO]**
   - Cancelar y abandono por bloqueo borran el parcial cuando vuelve el hilo, y los parciales restantes se borran al arrancar. **[VERIFICADO]**
   - Espacio libre antes y cada 64 MiB; tope de 4 GiB; códigos de disco lleno. **[VERIFICADO]**
   - Sin permiso para escribir: `UnauthorizedAccessException` → `media.sourceInvalid`. **[VERIFICADO]**
   - Validación de rutas: red y dispositivos (`\\?\`, `\\.\`, CON/NUL…), flujos alternativos y ruta final (`GetFinalPathNameByHandle`). **[VERIFICADO]**
   - `ToFileUrl` escapa cada segmento con `Uri.EscapeDataString` (`%`→`%25`, `#`→`%23`, espacios, tildes en UTF-8); hay test de `#`. Además los archivos guardados se llaman por su hash, así que solo la carpeta de datos (nombre de usuario de Windows con espacios o tildes) necesita el escape. **[VERIFICADO]**
   - Borrar: rechaza si es el fondo actual o el fondo de alguna canción (dentro de la transacción). Los elementos de listas quedan faltantes (`ON DELETE SET NULL` + `IsMissing`). **[VERIFICADO]**
   - Archivo desaparecido: queda `MISSING`; `media.play` y `media.setBackground` lo rechazan con un mensaje claro y la lista lo salta. **[VERIFICADO]**
2. **Audio**:
   - El dispositivo de la iglesia se usa por id y, si falta, `media.deviceNotFound` sin caer al predeterminado (`AudioEngine.ResolveDevice`, `NAudioPlayback.ResolveDevice`). **[VERIFICADO]**
   - En modo predeterminado, una pista abierta guarda el id con el que se abrió: un cambio del predeterminado no la mueve; si ese dispositivo desaparece, se pausa. **[VERIFICADO]**
   - Reanudación automática solo con el MISMO id y el ajuste activo. **[VERIFICADO]**
   - Liberación: `Stop` hace un fundido y luego `Dispose` (WASAPI, lector y `MMDevice`); el dispositivo perdido se libera fuera del candado. **[VERIFICADO]**
   - Carreras: el número de generación y `TransportOrder` impiden instalar una apertura vieja. **[VERIFICADO]**
   - Aviso de discrepancia con el predeterminado de Windows (`AudioRoutePolicy`) y aviso del cambio del predeterminado durante el servicio. **[VERIFICADO]**
3. **Silencio**:
   - PAUSA (no detiene) el video y la pista, con un fundido de ≈ 100 ms; nunca reanuda ni es un interruptor. **[VERIFICADO]**
   - No toca las alertas: `Silence.Run` solo llama a audio y primer plano. **[VERIFICADO]**
   - Toma su número de llegada al pulsarse. **[VERIFICADO]**
   - Si el registro falla, se registra en el log y el panel lo avisa con su nombre («Silencio…»). **[VERIFICADO]**
   - Respaldo en la página de salida con `e.code === "KeyS"`: con AltGr, Windows informa Ctrl+Alt y `e.code` no depende de la distribución, así que debería funcionar. [A PROBAR] con es-ES.
4. **Video en primer plano**:
   - Detecta errores 2/3/4, atascos (5 s sin avanzar con la ventana visible) y la carga que no llega (15 s), y cae a «nada en primer plano» con aviso. **[VERIFICADO]**
   - Terminado + «reanudar» reinicia con un `seekSeq` nuevo, así que el fin se vuelve a informar. **[VERIFICADO]**
   - `NEXT` sin panel = se queda (la salida trata `next` como `stay`). **[VERIFICADO]**
   - Faltante o sin soporte: `projectable = false`, se salta con aviso. **[VERIFICADO]**
   - «Pausar el fondo» solo con `backdrop = black`, leído al cargar cada video (`ForegroundEngine.Play`), y reanudación en su sitio (`setSuspended`: mismo elemento, `currentTime` intacto). **[VERIFICADO]**
5. **Migración 14**:
   - Copia TODAS las columnas de la 11 con su `Id` y `SequenceIndex` (el orden), y recrea los 3 índices + 1 nuevo y los dos triggers ampliados.
   - Reconstruye con «crear nueva → copiar → DROP → renombrar la nueva», como manda CLAUDE.md.
   - El runner pone `foreign_keys = OFF` antes del `BEGIN`, hace `foreign_key_check` antes del `COMMIT`, una transacción por migración, copia `VACUUM INTO` previa y reactivación siempre.
   - Hash fijado (`MigrationHashTests` [14]). Ninguna migración tiene más de un commit: no se editó ninguna publicada.
   - Si falla a mitad, se revierte entera y la copia queda. No es «idempotente» en sí, ni hace falta: `user_version` impide repetirla.
   - Todo **[VERIFICADO]**.
6. **Fondo por canción**:
   - Una canción sin fondo no manda nada (`applyBackground` vuelve si no hay `bg`). **[VERIFICADO]**
   - Medio de la biblioteca por `media.setBackground { mediaId }` (nunca una ruta). **[VERIFICADO]**
   - Un medio inexistente al guardar → NULL por la subconsulta. **[VERIFICADO]**
   - El fondo antiguo por ruta no se toca ni se convierte. **[VERIFICADO]**
   - Borrar un medio que es fondo de una canción se rechaza. **[VERIFICADO]**
7. **Protocolo v19**:
   - Una constante en cada lado (`IpcTypes.cs:157`, `protocol.ts:35`). Los fixtures de JS la toman de `tests/protocol-version.mjs` y los scripts de `protocol.ts` (`$protoV`). Las únicas versiones escritas a mano son las ANTIGUAS a propósito (`v: 1`, `v: 2`, `v: 99` en los tests de rechazo). **[VERIFICADO]**
   - Carriles: `media.pause/stop/stopAll` Prioridad; `media.play`, `media.setBackground` y `audio.test` Lento; `media.ended` es un evento (sin carril). El atajo de Silencio no pasa por IPC. **[VERIFICADO]**
   - Panel congelado: Prioridad tiene su propio consumidor y los atajos su hilo. **[VERIFICADO]** en código.
   - Excepción: `media.resume` de pista (I2).
8. **Privacidad y legal**:
   - Ningún medio binario versionado (`git ls-files` sin `.mp4/.wav/.jpg/…`). **[VERIFICADO]**
   - `/data/` en `.gitignore` cubre `data\media`. **[VERIFICADO]**
   - Material de prueba generado (MediaRecorder, WAV sintético, `SyntheticMedia.cs`). **[VERIFICADO]**
   - Registros con ids y conteos, salvo M8. **[VERIFICADO]**
9. **Resistencia**: limpia al terminar y con Ctrl+C mata la aplicación y sus `msedgewebview2` por la carpeta de datos, y borra la carpeta. Pero ver I5 e I6.
10. **Estabilidad en vivo**:
    - Todos los callbacks de audio capturan sus excepciones (enumerador, temporizadores, `OnStopped`, `OnEnded`, continuaciones de fundido). **[VERIFICADO]**
    - La miniatura ya se codifica fuera del hilo principal (commit `9efc330`).
    - No encontré bucles largos nuevos en el panel; solo lo revisé leyendo el código y con los tests.

---

## Pruebas manuales [A PROBAR] (pasos simples)

Usa una carpeta de datos de prueba salvo donde diga lo contrario: en PowerShell, `$env:OAK_DATA_DIR="C:\oak-prueba"` antes de `dotnet run --project backend/src/OakProyektor.App`. Cierra la aplicación real antes.

- **P1. C1, borrado de medios**:
  1. Abre la app, importa 2 videos y ciérrala.
  2. `dotnet run --project backend/src/OakProyektor.App -- --list-backups`; si no hay copia anterior a esas importaciones, copia antes `oak-proyektor.db` a mano.
  3. Restaura la copia anterior (`--restore-backup <nombre>`) y abre la app.
  4. Mira si `C:\oak-prueba\media\files` sigue teniendo los 2 archivos. Esperado con el código actual: **desaparecen**.
- **P2. Desconectar el USB de la mezcladora con una pista sonando**:
  1. Elige el USB como dispositivo de la iglesia y reproduce una pista.
  2. Desconecta el USB.
  3. Esperado: la pista queda en pausa con «se perdió el dispositivo» y NO suena por los altavoces del portátil.
  4. Reconecta y pulsa ▶: debe seguir donde iba. Mientras pulsas ▶, proyecta un versículo para ver si tarda (I2).
- **P3. Enchufar otro dispositivo durante la pista (I3)**: con la pista sonando por el USB, conecta y desconecta unos auriculares USB o Bluetooth. Esperado: la pista NO debería pausarse.
- **P4. Cambio del predeterminado**: reproduce una pista en modo «predeterminado de Windows» y cambia el predeterminado en la configuración de sonido. Esperado: la pista sigue por el anterior y el panel avisa del cambio.
- **P5. Silencio con teclado español**:
  1. En es-ES (y en es-419), con un video y una pista sonando, pulsa Ctrl+Alt+Shift+S y luego AltGr+Shift+S.
  2. Esperado: ambos callan; un segundo pulso no reanuda.
  3. Pulsa Ctrl+Alt+Shift+S con la ventana de salida enfocada.
  4. Escribe AltGr+Shift+S en el Bloc de notas con la app abierta: comprueba que no te «roba» ningún carácter que uses.
- **P6. Atajo ocupado**: abre una instancia de prueba (con `OAK_DATA_DIR` temporal) y después la aplicación real. Esperado: el panel real avisa de que M/B/C/L/R/A/S no se registraron. Ciérralo todo.
- **P7. Procesos huérfanos**:
  1. Lanza `tools\media-library-test.ps1` y cierra la ventana de la consola con la X a mitad.
  2. Después: `Get-Process OakProyektor.App, msedgewebview2 -ErrorAction SilentlyContinue`.
  3. Si queda alguno, I5 está confirmado; ciérralo con `Stop-Process`.
- **P8. Dos procesos vistos antes**: cuando vuelvas a ver dos, ejecuta `Get-CimInstance Win32_Process -Filter "Name='OakProyektor.App.exe'" | Select ProcessId, CommandLine, CreationDate` para saber si uno es de una prueba o una orden de consola.
- **P9. Audio «OK» que no suena (I4)**: importa un WAV de 24 bits o ADPCM generado (por ejemplo con Audacity, de una señal sintética) y un M4A, y comprueba que lo que la biblioteca marca OK suena de verdad como pista.
- **P10. Salida HDMI de 6/8 canales**: si la iglesia usa audio por HDMI hacia un receptor, elige ese dispositivo y reproduce una pista estéreo.
- **P11. «Seguir» bajo presión (I1)**: lista con video (al terminar: seguir) → canción A → canción B. En el último segundo del video pulsa Enter sobre B. Esperado: queda B. Repítelo 10 veces.
- **P12. Pausar el fondo (M6)**: activa el ajuste y reproduce un video grande desde un disco lento. Mira si el fondo se ve congelado antes de que aparezca el video.
- **P13. Resistencia real**: `powershell -File tools\media-soak-test.ps1 -Minutes 60` (suena a poco volumen) y revisa en el CSV `app_handles`, `app_threads` y `bg_dropped_frames`, que el veredicto no mira.
- **P14. Proyector físico y mezcladora**: todo lo de «No verificado» en CLAUDE.md («Reproducción y audio» y «Listas con medios»).

---

## Recomendación

**No está listo todavía para ensayar un servicio completo con la biblioteca real del operador.**

- **Antes del ensayo**:
  - (1) Corregir **C1**: que el mantenimiento nunca borre medios sin fila (cuarentena o readopción), con su test.
  - (2) Corregir **I1** (la guarda de «seguir»).
  - (3) Corregir **I5** en los scripts (o, como mínimo, no ejecutar ninguno con la aplicación real abierta y comprobar con `Get-Process` que no quedó nada).
  - (4) Arreglar el carácter de control de CLAUDE.md (el aviso de arriba), para que `dotnet test` quede en verde.
- **Con eso hecho, sí se puede ensayar**, siguiendo P2–P5 y P11.
- I2, I3 e I4 conviene corregirlas antes del primer culto real con pistas de audio. Mientras tanto, en el ensayo:
  - deja el USB de la mezcladora conectado desde antes de empezar;
  - no conectes otros dispositivos de audio durante el servicio;
  - prueba cada pista una vez antes del culto.

---

## Qué verifiqué y qué no

**Verificado (ejecutando)**:
- `dotnet test backend/Oak-Proyektor.sln`: **1842 correctas, 1 fallida, 2 omitidas**. La fallida es el carácter de control que metí en CLAUDE.md (ver el aviso), no el módulo de medios.
- Los 37 archivos de `frontend/tests` uno a uno (`node --max-old-space-size=768 --test-timeout=60000 --test-reporter=tap --test …`): **569 correctas, 0 fallidas**.
- `npm run typecheck` y `npm run lint`: sin errores.
- `git ls-files` (sin medios binarios), `.gitignore`, versión del protocolo (sin números a mano salvo los de rechazo), historial de las migraciones (un commit cada una), posición del `Start-Process` frente al `try` en los 12 scripts.

**Verificado (leyendo código)**: lo marcado [VERIFICADO] arriba, en los archivos citados.

**No verificado**:
- No ejecuté ningún script de `tools\`: no abrí la aplicación, no hice sonar nada ni registré atajos.
- Ningún comportamiento con hardware real: USB, Bluetooth, HDMI, proyector, teclado es-ES.
- No reproduje C1, I1, I3 ni M6 en vivo (son conclusiones del código; P1, P11, P3 y P12 los confirman).
- No revisé línea a línea todo el JS del panel de medios ni de la barra de reproducción: me fié de los tests para las tareas largas.
- No revisé el código interno de NAudio 3.3.0 (en qué hilos lanza `PlaybackStopped`, si `WasapiPlayer` convierte canales en modo compartido).

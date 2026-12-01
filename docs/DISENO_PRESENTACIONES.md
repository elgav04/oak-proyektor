# Diseño del módulo de presentaciones (decisiones del usuario incorporadas; spikes S1–S5 ejecutados; sin código de producto todavía)

Estado: **DECISIONES APROBADAS (2026-11-29) y SPIKES S1–S5 EJECUTADOS el mismo día; pendiente de que apruebes empezar las etapas** (§9). Los spikes (código de medición, fuera de la solución) están en `tools/spikes/presentaciones/` y sus resultados en «Resultados de los spikes». Reglas del repo que aplican: ningún medio ni documento de terceros en el repositorio, los tests, el instalador ni la documentación (los PDF de prueba se GENERAN por código con bytes sintéticos; los `.ppt`/`.pptx` de prueba se generan por código con PowerPoint por COM y nunca se versionan); los registros llevan solo ids y conteos (nunca nombres de archivo, títulos ni rutas del operador); ningún texto con derechos de autor (una presentación suele traer letras de canciones: viven SOLO en la carpeta de datos local del operador); estabilidad en vivo por encima de funciones. Este documento NO toca la política de monitores, la pausa, los atajos globales ni el motor de audio: una diapositiva es una imagen que viaja por la capa de contenido que ya existe.

Objetivo: proyectar en un culto las diapositivas de una presentación (PowerPoint o PDF) **sin que PowerPoint, Office ni ningún conversor participen EN VIVO**: todo se convierte a imágenes al importar y en vivo solo se muestran imágenes locales, con el mismo comportamiento de fundido, Freeze, Negro, Texto limpio, Logo, alerta y pausa que el texto. **La aplicación nunca depende de PowerPoint para arrancar ni para proyectar.**

---

## Decisiones del usuario (2026-11-29; no se reabren)

1. **Proceso hijo (`RenderWorker`) para las dos rutas: aprobado.**
2. **Rutas de importación, AMBAS en la primera versión:**
   - **a. `.ppt` y `.pptx` directos con PowerPoint por COM: es la ruta que más se usará (ruta principal).** Ya no es posponible: entra en la misma etapa que el hijo. Reglas de seguridad: tiempo límite; cierre forzado SOLO del `POWERPNT` que la aplicación arrancó; detección de huérfanos por PID y hora de inicio; sin ventanas visibles; macros desactivadas; abrir en solo lectura; **rechazar la importación si PowerPoint ya está abierto**, con un mensaje claro que diga qué hacer.
   - **b. PDF con `Windows.Data.Pdf` como respaldo** (y también para importar un PDF directamente). Si PowerPoint no está instalado o la conversión falla, el mensaje es: «Exporta la presentación a PDF desde PowerPoint (Archivo → Exportar → PDF) e impórtala».
   - La aplicación nunca depende de PowerPoint para arrancar ni para proyectar. **En vivo solo se proyectan imágenes.**
3. **Relación de aspecto: manda la de la propia presentación**, no la del proyector. Al proyectar, la imagen se ajusta a la salida **sin recortar**; si no coincide, franjas negras. **Sin opción de recortar.**
4. **Resolución: no depende del proyector.** Cada diapositiva se renderiza conservando su aspecto con el **lado largo a 1920 px** (16:9 → 1920×1080; 4:3 → 1920×1440). **Configurable.**
5. **El archivo original (`.ppt`, `.pptx` o `.pdf`) SÍ se conserva**, oculto en la biblioteca, con su SHA-256, compatible con la cuarentena y «Verificar biblioteca», para poder re-renderizar sin volver a importarlo.
6. **Diapositivas ocultas: se omiten, con aviso.**
7. **Guarda de orden de contenido: aprobada, con pruebas que fallen si se quita la guarda.**
8. **Tamaño típico: hasta 15 diapositivas, algunas con imágenes.** Topes con margen (**100 diapositivas y 100 MiB**); el tiempo límite según lo medido en S2 y S3. Una presentación de 15 diapositivas con fotos debe importarse en pocos segundos.
9. LibreOffice descartado. Fuera de la v1: animaciones, transiciones, video incrustado y texto editable.

### Respuestas del usuario a las preguntas abiertas (2026-11-29, segunda ronda; tampoco se reabren)

1. **Versión de PowerPoint de la iglesia: Microsoft Office 2019**, la misma de los spikes (16.0.19127). Se diseña y se prueba para esa versión. **La versión detectada (`Application.Version` y `Build`, solo números) se guarda en el registro de CADA importación** (sin rutas ni nombres), para poder explicar un fallo ligado a una actualización de Office.
2. **Se importa en el mismo equipo que proyecta.** No hace falta soportar importar en un equipo y copiar `media\` a otro (esa copia sigue funcionando por la cuarentena y «Verificar biblioteca», pero no se diseña para ella).
3. **Espera de ≈ 2,5 s** a que salga el `POWERPNT` propio: aprobada.
4. **Topes (100 diapositivas, 100 MiB) y tiempos límite provisionales: aprobados.** Se esperan pocas decenas de presentaciones de unas 15 diapositivas (≈ 1–3 GB como mucho con los originales).
5. **Las decisiones propias del §8** (PDF con contraseña sin pedir clave, transición de 200 ms, etc.): aprobadas.
6. **Mensaje con PowerPoint abierto, exactamente:** «Cierra PowerPoint (guarda tus cambios) y vuelve a importar». **Nunca se cierra por el operador.**

## Decisiones de diseño derivadas

| # | Decisión | Por qué |
|---|---|---|
| D1 | **Las dos rutas corren en un proceso hijo aparte** (`OakProyektor.RenderWorker.exe`, `net10.0-windows10.0.19041.0`), supervisado por la aplicación. | `Windows.Data.Pdf` es código nativo y PowerPoint es una aplicación entera: un archivo hostil, un cuelgue o un diálogo no pueden tumbar la aplicación ni bloquear un hilo suyo. Evita cambiar el `TargetFramework` de la aplicación (S1). |
| D2 | **PowerPoint es la ruta principal y el PDF el respaldo**; ambas entregan las mismas imágenes y se guardan igual. | Decisión 2. |
| D3 | **Cada diapositiva es una fila de `MediaItems`** (`Kind = IMAGE`, `Source = 'PRESENTATION'`, oculta) y **el original es otra fila** (`Kind = DOCUMENT`, `Source = 'PRESENTATION'`). `PresentationSlides` apunta a las imágenes y `Presentations` al original. | Reutiliza SHA-256, almacenamiento, `MediaPathValidator`, «Verificar biblioteca» y cuarentena SIN tocar el mantenimiento (decisión 5). Las diapositivas idénticas se guardan una vez. Exige reconstruir `MediaItems` (S4, variante C). |
| D4 | **La diapositiva viaja en la capa de CONTENIDO** (`Slide` con una imagen en vez de bloques de texto). | Hereda crossfade sin huecos, Freeze, Texto limpio / Negro / Logo, alerta encima, `Esc`, `origin`. |
| D5 | **`contain` con franjas negras opacas; sin opción de recortar** (decisión 3). | Un 4:3 recortado perdería el texto de los bordes. |
| D6 | **Protocolo v20 y migración 15.** | §4 y §6. |
| D7 | **`ContentOrderGuard`**, aprobada (decisión 7). | §5.4 y §7. |
| D8 | **El hijo vigila las ventanas de SU `POWERPNT`: cualquier ventana visible durante la importación = el hijo la cierra (mata esa instancia) y la importación falla con un mensaje claro.** | S3: un `.pptx` o `.ppt` con contraseña abre un diálogo visible y PowerPoint no responde a `Open` hasta que alguien lo cierre. |
| D9 | **Todo se convierte desde una copia local** (`tmp\`), y esa copia, una vez convertida con éxito, pasa a ser el original conservado. | Retirar un USB a mitad no rompe la conversión; un fallo no deja nada. |

---

## Resultados de los spikes S1–S5 (2026-11-29)

**Equipo de medición** (este equipo, no el de la iglesia): Windows 11 Pro 10.0.26200, 12 hilos lógicos, 32 GB; **PowerPoint 16.0.19127.20936 (Office 2019 ProPlus, Click-to-Run, x64)**, comprobado **de verdad** (se lanzó por COM y exportó diapositivas, no solo que la clase estuviera registrada); WebView2 / Edge 158.0.4370.45; SDK de .NET 10.0.404. Material **sintético**: PDF generados por un escritor mínimo y presentaciones generadas con PowerPoint por COM. Ningún spike tocó la aplicación, su base ni su carpeta de datos; **ningún `POWERPNT` del operador estaba abierto** (se comprobó antes de cada prueba y los comandos se niegan a empezar si lo hay); las pruebas con «PowerPoint ya abierto» usaron una instancia que arrancó el propio spike y cerró por su PID.

### S1 — el proyecto hijo dentro de la solución (hecho en un `git worktree` temporal, ya borrado)

- **Funciona sin cambiar el `TargetFramework` de nada más.** `OakProyektor.RenderWorker` (`net10.0-windows10.0.19041.0`, ejecutable, referencia a `OakProyektor.Core` que es `net10.0`: permitido).
- **Una referencia de proyecto normal FALLA** («un proyecto con `net10.0-windows10.0.19041.0` como destino no puede ser referenciado por `.NETCoreApp,Version=v10.0`»). Se resuelve con `<ProjectReference … ReferenceOutputAssembly="false" SkipGetTargetFrameworkProperties="true" />` (solo para que MSBuild lo construya antes) **más dos destinos de MSBuild** en `OakProyektor.App.csproj`: uno `AfterTargets="Build"` que copia la salida del hijo a `<salida>\worker\` y otro `AfterTargets="ComputeResolvedFilesToPublishList"` que añade esos archivos a `publish`.
- Verificado: `dotnet build` de la solución; `dotnet build` de **solo** `App` desde cero (construye el hijo solo); el hijo arranca desde `bin\Debug\net10.0\worker\` y desde la carpeta de `dotnet publish -c Release` (`worker\` con 9 archivos), y carga `Windows.Data.Pdf` y `OakProyektor.Core`. `dotnet test` de toda la solución con el hijo incluido: **1862 correctas, 2 omitidas, 1 fallida** (`ApplicationPathsTests.The_real_resolution_in_this_test_run_is_the_development_one…`), que **también falla en el worktree sin el hijo**: es de la ubicación temporal del worktree, no del hijo (en el repositorio real son 1863 y 0).
- **Coste: el hijo pesa ≈ 25 MiB** (`Microsoft.Windows.SDK.NET.dll` ≈ 24 MiB, la proyección de WinRT) y se copia dos veces (build y publish). Aceptable; no se intentó reducirlo.
- No se probaron `dotnet run` de la aplicación entera ni `CheckFrontendBuild` en Release (el worktree no tiene `frontend\dist`; se usó `-p:FrontendCheck=false`); el hijo no cambia ninguno de los dos.

### S2 — PDF con `Windows.Data.Pdf` (PDF de 15 páginas generados por código, 16:9 y 4:3, con y sin imágenes grandes)

| Caso (lado largo 1920 px, un proceso por conversión) | Resultado |
|---|---|
| **15 págs 16:9 sin imágenes** | PNG: 0,94 s total (1,16 MiB); JPEG: 0,27 s (2,0 MiB) |
| **15 págs 16:9 con fotos 3000×2000** | PNG: 2,3 s (**6,1 MiB**, 152 ms/pág); JPEG: 1,4 s (2,4 MiB) |
| **15 págs 4:3 (1920×1440) con fotos** | PNG: 2,8 s (10,6 MiB); JPEG: 1,4 s (3,5 MiB). **Proceso nuevo (frío) incluido: 3,0 s en total** |
| 15 págs con imagen de 6000×4000 (24 MP) | PNG: 4,0 s (5,6 MiB), 263 ms/pág; pico de memoria 330 MiB |
| **100 págs con fotos** (el tope) | PNG: 15,0 s (41 MiB); memoria **plana** (173 → 232 MiB; sin fugas) |
| Calidad «alta» lado 3840 (15 págs con fotos) | 5,7 s; 26 MiB; pico 397 MiB |

- **Una presentación de 15 diapositivas con fotos se convierte en ≈ 3 s** (la decisión 8 se cumple con margen). Memoria típica del hijo: 150–180 MiB, pico 330 MiB con una imagen de 24 MP.
- `PdfPageRenderOptions` **permite elegir el codificador** (`BitmapEncoderId`: PNG por omisión, JPEG funciona) y el color de fondo (blanco). `PdfPage.Size` viene en **DIP de 96 ppp** (una página de 960 pt sale como 1280): sirve para la proporción, y el tamaño de destino sale del cuadro pedido, no de la página.
- **Casos extremos** (todos acotados, ninguno cuelga): una página con `Rotate 90` sale ya girada; una `MediaBox` de 14 400 × 14 400 pt sale a 1920 × 1920 sin desbordar; 100 páginas sin fugas. **Archivos defectuosos: fallan al CARGAR en < 100 ms con un `COMException` y un `HRESULT` distinto por causa**: contraseña requerida `0x8007052B`; truncado `0x80004005`; sin `xref` `0x80048018`; no es PDF `0x80048014`; vacío `0x8004808E`. Un PDF truncado al 60 % **no abre nada** (no hay páginas recuperables). `IsPasswordProtected` no se llegó a leer porque la carga ya lanza. **El PDF con contraseña se detecta por el `HRESULT` `0x8007052B`.**
- La calidad se vio en una imagen renderizada (texto nítido, imagen correcta); no se probó con PDF reales (limitación declarada, riesgo R1).

### S3 — PowerPoint por COM (la ruta principal)

**Mecánica** (COM de enlace tardío con `dynamic`, sin ensamblados interop ni paquetes): `Type.GetTypeFromProgID("PowerPoint.Application")` → `Activator.CreateInstance` → `DisplayAlerts = 1` → `AutomationSecurity = 3` (`msoAutomationSecurityForceDisable`; se lee de vuelta y vale 3) → `Presentations.Open(ruta, ReadOnly: -1, Untitled: -1, WithWindow: 0)` → `Slide.Export(ruta, "PNG", ancho, alto)` por diapositiva → `Close()` → `Quit()`.

| Medida | Resultado |
|---|---|
| **Presentación de 15 diapositivas con fotos (14 exportadas + 1 oculta)** | creación de PowerPoint 0,7 s + `Open` 0,2–0,3 s + exportación **1,2 s** (74 ms/diapositiva, máx 253 ms) → **datos listos a los ≈ 2,7 s**; `Quit` tarda otros **2,4 s** → **5,3 s en total** (proceso frío) |
| 15 diapositivas 4:3 (1920×1440, con fotos) | exportación 1,3 s (78 ms/diapositiva); 7,5 MiB; total 5,4 s |
| `.ppt` antiguo (97-2003), 15 diapositivas | **funciona igual**: `Open` 0,6 s, exportación 1,7 s (113 ms/diapositiva), 14 PNG, 5,7 MiB; total ≈ 6,5 s |
| **100 diapositivas con fotos** | exportación 7,8 s (64 ms/diapositiva); 35,7 MiB; total 12,3 s |
| Lado largo 3840 (15 diapositivas) | exportación 3,2 s; 21,6 MiB |
| Diapositivas ocultas | `SlideShowTransition.Hidden` se lee bien en `.pptx` y `.ppt`; se omiten (1 de 15) |
| Tamaño del PNG | ≈ 0,4 MiB por diapositiva con fotos 16:9 (las imágenes sintéticas son degradados; **con fotos reales el PNG pesará más**: el hijo recodifica a JPEG las que pasen de 3 MiB) |

**Ventanas y archivo:**
- **Sin ventanas en una importación normal**: un observador del hijo, cada 10 ms, **no vio ninguna ventana visible** de `POWERPNT` en ninguna importación correcta (sí con `WithWindow:=0`; no se probó `Visible = true`). `Windows` = 0 y `Presentations` = 1 durante la importación.
- **PowerPoint informa `ReadOnly = 0`** aunque se pidió solo lectura, porque `Untitled: -1` abre una **copia sin título**: **el archivo original no se modifica** (SHA-256 idéntico antes y después) y **no queda bloqueado**.
- **Un archivo con la marca de internet** (`Zone.Identifier`, zona 3) **se abre y exporta igual** (la automatización no usa la vista protegida).
- **Un archivo abierto por el PowerPoint del operador se puede COPIAR y abrir en lectura** (`FileShare.Read`): copiar la fuente a `tmp\` no falla por eso.
- **PID de la instancia propia**: `Application.HWND` NO se pudo leer con `dynamic` (`0x80131512`). Se identifica comparando los `POWERPNT` existentes antes y después de crear el objeto (funcionó siempre). Sirve porque la regla es **negarse si ya había alguno**.

**Defectos de archivo (con un tiempo límite sin progreso de 25 s):**

| Archivo | Qué pasó |
|---|---|
| **`.pptx` con contraseña** | **`Open` NO vuelve: PowerPoint abre un diálogo VISIBLE** (clase `NUIDialog`, 350×132, en el centro de la pantalla) y espera. Matado por el supervisor a los 25 s (PID + hora de inicio). **Se detecta ANTES, sin llamar a PowerPoint: un `.pptx` cifrado empieza con la firma de documento compuesto `D0 CF 11 E0`, no con `PK\x03\x04`.** |
| **`.ppt` con contraseña** | Igual (diálogo visible, 629×132). **No se puede detectar por la firma** (todo `.ppt` es `D0 CF 11 E0`): hace falta el vigilante de ventanas. |
| **Con el vigilante de ventanas (D8)** | El diálogo se detecta a los ≈ 0,2 s de empezar `Open` y el hijo mata esa instancia (el diálogo estuvo visible ≈ 35–200 ms): error `0x800706BE` de COM y salida limpia en 3 s. **Probado con `.pptx` y `.ppt`.** |
| `.pptx` truncado / con cabecera ZIP rota | `Open` falla al instante con `0x80CB4001`. **PowerPoint NO sale con `Quit()` en 8 s tras ese error** (en el truncado): hay que **matarlo por PID**. |
| Archivo que no es `.pptx` (texto) | `Open` falla con `0x80CB4000`; PowerPoint sale solo (2,4 s). |

**Supervisión, tiempo límite y huérfanos (supervisor prototipo):**
- **Cuelgue simulado** (`POWERPNT` suspendido con `NtSuspendProcess` justo antes de `Open`): el hijo se queda bloqueado; a los 8 s sin progreso el supervisor mata el hijo y **el `POWERPNT` propio por PID + hora de inicio**; no quedó ningún `POWERPNT` ni hijo.
- **Muerte inesperada de la aplicación** (el supervisor muere de golpe a mitad de la importación de 100 diapositivas): con un **Job de Windows `KILL_ON_JOB_CLOSE`** el hijo muere con ella (**verificado**); **el `POWERPNT` NO muere** (es un servidor COM lanzado por el sistema, no hijo de nadie). Se recupera con el **barrido del siguiente arranque**: lee `powerpoint.pid` (PID + hora de inicio) y mata ese proceso solo si coinciden. **Verificado.** (La primera versión del Job estaba mal por la disposición de la estructura nativa; con la estructura correcta funciona: hay que probarlo en las pruebas reales.)
- **Con PowerPoint ya abierto** (una instancia propia de prueba con un documento): (1) **la regla del diseño funciona**: el hijo se niega («RESULT busy») sin tocar nada, código de salida 10; (2) **si usara la instancia abierta**, COM se engancha a ELLA (`Presentations = 2`, sin proceso nuevo) y exporta bien; (3) **el peligro es real: `Quit()` sobre esa instancia la cierra entera**, con el documento del operador dentro. Por eso la regla es negarse, y `Quit()` solo si el `POWERPNT` es nuestro.

### S4 — la migración 15 con el `MigrationRunner` real, sobre una base v14 con datos

- **El problema previsto se confirmó**: reconstruir `Presentations` sin más falla en el `RENAME` con **«error in trigger PlaylistItems_bu: no such table: main.Presentations»** (SQLite 3.53.3), porque los triggers de `PlaylistItems` nombran las tablas.
- **Solución validada (variante C)**: soltar `PlaylistItems_bi` y `PlaylistItems_bu` antes, reconstruir **`MediaItems`** (el `CHECK` de `Kind` admite `'DOCUMENT'`; columna `Source`) y **`Presentations`** (`SourceType` admite `'PDF'` y `'PPT'`; `SourceMediaId`; `LongSidePx`…), añadir `PresentationSlides.MediaId`, y recrear los triggers con el texto **exacto** de la migración 14. La prueba (borrador en `tools/spikes/presentaciones/migracion/`) pasa con el runner real: no se pierde nada (un medio con su SHA-256 y su fondo de canción; una presentación con 2 diapositivas y su elemento en una lista; elementos `SONG`/`PRESENTATION`/`MEDIA`), `foreign_key_check` limpio, copia previa hecha, versión 14 → 15, los dos triggers vigentes y funcionando (un elemento de presentación sin presentación sigue siendo rechazado), `Sha256` sigue siendo único, `Kind = 'DOCUMENT'` se inserta, un `Kind` inválido se rechaza, borrar la presentación deja el elemento «faltante» y borra sus diapositivas.
- **Coste**: reconstruir `MediaItems` (la tabla de la biblioteca) es una migración más delicada que la de `Presentations` sola, y NO es opcional (guardar el original, decisión 5, exige `Kind = 'DOCUMENT'`). Queda cubierta por la copia previa y el `foreign_key_check` del runner.

### S5 — decodificar y mostrar imágenes de diapositivas en el Chromium de WebView2 (Edge 158 headless con perfil temporal; **no** es la ventana de salida real)

| Medida | Resultado |
|---|---|
| Decodificar PNG 1920×1080 (de PowerPoint) | mediana 14 ms (la primera, en frío, 336 ms) |
| Decodificar PNG 1920×1440 | mediana 20 ms, máx 41 ms |
| Decodificar PNG 3840×2160 | mediana 53 ms, máx 78 ms |
| Decodificar JPEG 1920×1080 | mediana 10 ms |
| **300 cambios de diapositiva** (dos nodos, fundido de 120 ms, liberando con `src = ''`) | decodificación mediana 22 ms, máx 73 ms; **cero fotogramas > 33 ms** de 2 758 (p99 17,0 ms, máx 19,6 ms); 1 imagen viva al final |
| Fugas | montón de JS 0,6 → 0,9 MB; nodos 369 → 366; **memoria del renderizador plana** (≈ 960 → 790 → 660 MiB, sin tendencia creciente; el nivel absoluto es el del Edge headless, no el de la salida) |

Conclusión: decodificar **antes** del fundido (`img.decode()`) cuesta una fracción de un fotograma en la práctica y la liberación con `src = ''` funciona. Las medidas reales en la ventana de salida (con el fondo animado debajo) siguen pendientes (PR-C, §7).

### Qué cambia del diseño por los spikes

1. **Vigilante de ventanas en el hijo (D8)** y **detección de `.pptx` cifrado por firma**: nuevos, por S3.
2. **Barrido de huérfanos por `powerpoint.pid`**: ya estaba; S3 demuestra que es necesario (el Job mata al hijo pero no a `POWERPNT`).
3. **Esperar a que el `POWERPNT` propio salga** (≈ 2,5 s tras `Quit`, máx 8 s, si no se mata) antes de liberar la puerta de la biblioteca: si no, una segunda importación inmediata vería «PowerPoint abierto» (el nuestro agonizando). Total para 15 diapositivas: **≈ 5–6 s** (PDF: ≈ 3 s).
4. **Tiempos límite medidos** (§1.3): con mucho margen sobre lo medido.
5. **El PID de `POWERPNT` se obtiene por diferencia de procesos**, no por `Application.HWND`.
6. **La migración 15 reconstruye `MediaItems` y `Presentations` y suelta/recrea los triggers** (§4).
7. **Una imagen que pase de 3 MiB en PNG se recodifica a JPEG** (el hijo tiene los codificadores de WinRT); con fotos reales el PNG pesará más que las sintéticas.
8. **PDF con contraseña: `HRESULT 0x8007052B`** (no hace falta pedir la contraseña; mensaje claro).
9. Nada de lo medido contradice las decisiones del usuario.

---

## 0. Qué existe y qué falta

**Existe (se reutiliza):**

| Pieza | Estado |
|---|---|
| Tablas `Presentations` y `PresentationSlides` (migración 1) | Existen y NADIE las escribe (`IPresentationRepository` solo lee). `Presentations.SourceType` solo admite `CUSTOM` y `PPTX`: hay que reconstruirla (§4). |
| `PlaylistItems`: tipo `PRESENTATION` + `PresentationId` (clave foránea `ON DELETE SET NULL`), `IsMissing`, triggers y `CHECK` de forma | **Ya preparado** (migraciones 3, 11 y 14): las listas no necesitan reconstruirse (solo se sueltan y recrean sus dos triggers en la migración 15). |
| Biblioteca de medios: `MediaStorage`, `MediaImportService` (copia en bloques, SHA-256, espacio libre, vigilancia de 15 s, una importación a la vez con `storage.Gate`), `ImportSourceValidator`, `MediaLibraryMaintenance` (cuarentena, faltantes), `MediaLimits`, `IFreeSpaceProvider`, `MediaPathValidator` | Se reutilizan. Sus reglas «nunca borrar de `files\`» y «solo ids en los registros» aplican tal cual. |
| Capa de contenido: `Slide`, crossfade de dos búferes, `freeze.ts`, `ContentValidator`, `OutputState.schemaVersion` | Se extiende `Slide` con una imagen (§5). |
| Listas EN VIVO: `activeFromOutput` por `origin`, `onItemEnd`, saltos, faltantes con aviso, `createLatestSender`; `SlideOrigin.ItemType` (`song`, `passage`, `media`) | Se añade `presentation` (`Position` = índice de la diapositiva). |
| Entrada con tres carriles, `OrderClock`, `TransportOrder`, `Every_catalog_message_has_a_deliberate_lane` | Se reutilizan; mensajes nuevos con carril deliberado (§6). |
| Aviso del panel por `settings.getStatus` | Sin mensajes nuevos para avisos de arranque. |

**Falta de verdad:**

1. Convertir (`.ppt`/`.pptx` con PowerPoint y PDF) a imágenes, en un proceso aparte, con progreso, cancelación, tiempos límite y limpieza de huérfanos.
2. Importar y guardar la presentación (filas, imágenes, miniaturas y original) con reimportación y re-renderizado seguros.
3. Mostrar una imagen en la capa de contenido (con decodificación antes del fundido y precarga de las vecinas).
4. Navegar diapositiva a diapositiva en vivo (teclado, clics, saltos) y reflejarlo en la lista.
5. Pestaña «Presentaciones» del panel (importar, revisar miniaturas, re-renderizar, borrar) y elemento `PRESENTATION` en el modo EDITAR de las listas.
6. Protocolo v20 y migración 15.

---

## 1. Flujo de importación

### 1.1 Qué se importa

| Entrada | Ruta | Condición |
|---|---|---|
| **`.pptx`, `.ppt`** | **Principal**: PowerPoint por COM en el proceso hijo. | PowerPoint instalado (comprobación barata del registro, sin lanzarlo). Si no: «Este equipo no tiene PowerPoint. **Exporta la presentación a PDF desde PowerPoint (Archivo → Exportar → PDF) e impórtala.**» |
| **`.pdf`** | **Respaldo**: `Windows.Data.Pdf` en el proceso hijo. | Windows 10 1809 o más nuevo (todo Windows 11). Sin Office. |
| `.pptm`, `.pps`, `.ppsx`, `.potx`, `.odp`, `.key`, `.docx`… | **Rechazadas** con el mensaje de «Exporta la presentación a PDF…». | `.pptm` (con macros) se rechaza siempre. |

Lista cerrada v1: `.pdf`, `.ppt` y `.pptx`. La ruta se pega COMPLETA en el formulario, igual que la importación de medios (la página no obtiene la ruta real de un selector de archivos).

**Regla de mensajes**: cuando PowerPoint no está, está ocupado, se cuelga, pide atención o falla, el mensaje dice la causa **y** termina con «Exporta la presentación a PDF desde PowerPoint (Archivo → Exportar → PDF) e impórtala». La aplicación no cambia de ruta por sí sola (un `.pptx` no se puede convertir sin PowerPoint).

### 1.2 Piezas

```
Panel ──presentation.import──▶ PresentationImportService (App, hilo propio, UNA a la vez, toma storage.Gate)
                                   │  1 validar fuente → 2 copiar a tmp + SHA-256 → 3 decidir (¿misma? ¿versión nueva?)
                                   │  4 lanzar RenderWorker (supervisado) ─▶ stdout: líneas JSON de progreso
                                   │  5 recibir imágenes en tmp\ → 6 mover a files\ + original, y alta (UNA transacción)
                                   ▼
                          OakProyektor.RenderWorker.exe  (proceso hijo; net10.0-windows10.0.19041.0; carpeta worker\ junto al ejecutable)
                              --pptx <copia local>  <carpeta tmp de salida> <opciones>   (PowerPoint, COM tardío, sin ensamblados interop)
                              --pdf  <copia local>  <carpeta tmp de salida> <opciones>   (Windows.Data.Pdf)
```

- **El hijo es un proyecto aparte** y se construye y se copia como validó S1: referencia con `ReferenceOutputAssembly="false" SkipGetTargetFrameworkProperties="true"` y dos destinos de MSBuild (`build` y `publish`) que lo copian a `worker\`. La aplicación, `Core`, `Data`, `Ipc` y los tests no cambian de `TargetFramework`. Pesa ≈ 25 MiB (la proyección de WinRT).
- **Sin dependencias nuevas**: ni NuGet ni binarios de terceros. Para PowerPoint, `Type.GetTypeFromProgID("PowerPoint.Application")` y `dynamic`, sin `Microsoft.Office.Interop.PowerPoint`, así no depende de la versión de Office (S3 se hizo así con Office 2019).
- **Contrato del hijo** (tipos compartidos por enlace de archivo con `Core`, sin referencia de ensamblado): `progress {phase, done, total}`, `slide {index, file, width, height, bytes}`, `warning {code, count}`, `powerpoint {pid, startedByUs, startTicks}`, `done {slides}`, `error {code, hresult?}`. **Nunca** lleva nombres de archivo, títulos ni texto de diapositivas: solo códigos y números.
- **El hijo no toma la instancia única, no abre ventanas ni toca la base de datos ni `media\`**: solo lee su copia local y escribe en una carpeta temporal que la aplicación le da. La aplicación es la única que da de alta y mueve a `files\`.
- **El hijo muere con la aplicación**: un objeto Job de Windows con `KILL_ON_JOB_CLOSE` (verificado en S3: el hijo muere) y, además, comprobación del proceso padre en el hijo cada segundo. **El `POWERPNT` NO muere con el hijo** (S3): lo cubre el barrido de §1.5.
- Los scripts de `tools\` lo cierran en el `finally` como el resto (lección del hallazgo I5).

### 1.3 Pasos, límites y tiempos

Todo va por el carril LENTO; el handler de `presentation.import` solo valida lo mínimo, arranca el hilo y vuelve (como `media.import`). Una sola importación a la vez, compartida con la de medios y con el mantenimiento (`storage.Gate`): si hay otra, `media.importBusy`.

1. **Validar la fuente** (`PresentationSourceValidator`, hermana de `ImportSourceValidator`; función pura con sistema de archivos falso): ruta absoluta canónica; se admiten unidades extraíbles y de red (se lee una vez); no rutas de dispositivo (`\\.\…`), flujos alternativos ni nombres reservados; extensión de la lista; archivo regular no vacío; **tamaño ≤ 100 MiB** (`presentation.tooLarge`; configurable en `settings.json`). **Firma del archivo**, sin interpretar su contenido: `.pdf` empieza con `%PDF-` en los primeros 1 024 bytes; `.pptx` con `PK\x03\x04`; `.ppt` con `D0 CF 11 E0`. **Un «`.pptx`» que empieza con `D0 CF 11 E0` está cifrado con contraseña** (o es un `.ppt` renombrado) → `presentation.passwordProtected`, sin abrir PowerPoint (S3: abrirlo deja un diálogo visible). Un `.pptx` con otra firma → `presentation.corrupt`.
2. **Espacio en disco**: antes de copiar, libre ≥ `tamaño del original + estimación de las imágenes + reserva` (reserva = `max(1 GiB, 5 %)`, la de medios; estimación = `slides × 4 MiB` si se conocen, si no `10 × el tamaño del archivo` con un tope de 600 MiB). Si no: `media.diskFull` con cuánto falta, sin tocar nada. Se vuelve a comprobar **antes de cada imagen** que el hijo entrega, con el mismo `IFreeSpaceProvider` inyectable. Un fallo de escritura borra la carpeta temporal.
3. **Copia local con SHA-256** (en bloques de 1 MiB, vigilancia de 15 s sin avance → `media.sourceStalled`, abandono del hilo colgado y limpieza al volver; es la maquinaria de `MediaImportService`, extraída a una pieza común): **se convierte siempre desde la copia en `tmp\`, nunca desde el USB o la red**. S3 comprobó que un archivo abierto por PowerPoint se puede copiar. Si todo sale bien, **esa copia pasa a ser el original conservado** (§3), sin copiar dos veces.
4. **Decidir** (§3.4): misma presentación ya importada (mismo SHA-256 del original) → fin con aviso o «regenerar»; otra versión del mismo archivo → el panel pregunta antes de convertir. Todo esto ocurre en segundos, antes de la parte lenta.
5. **Convertir** (el hijo; §1.4 y §1.5). La aplicación recibe las imágenes en `tmp\pres-<guid>\` y vigila (valores **provisionales, con margen de 10 a 20 veces sobre lo medido** en S2 y S3; se ajustan tras las pruebas en el equipo de la iglesia):

   | Vigilancia | PowerPoint | PDF | Medido |
   |---|---|---|---|
   | Sin progreso, fase de arranque y apertura | **45 s** | 20 s | PowerPoint: arranque 0,7–1,5 s + `Open` 0,2–0,6 s (la primera vez tras arrancar el equipo o con activación de Office puede ser más: por eso 45 s); PDF: carga < 0,1 s |
   | Sin progreso, por diapositiva | **20 s** | 20 s | PowerPoint ≤ 0,28 s; PDF ≤ 0,3 s (24 MP: 0,26 s) |
   | Total | `60 s + 5 s × diapositivas`, tope 10 min | `30 s + 3 s × páginas`, tope 5 min | 15 diapositivas: PowerPoint 5–6 s, PDF 3 s; 100: PowerPoint 12 s, PDF 15 s |
   | Esperar a que salga el `POWERPNT` propio tras `Quit` | 8 s y luego se mata | — | 2,4–2,7 s |

   Además: **tope de diapositivas 100** (`presentation.tooManyPages`, configurable); se decide ANTES de convertir en cuanto el hijo conoce el número (PDF: `PageCount` al abrir; PowerPoint: `Slides.Count`) y se aborta sin haber generado nada. Sin progreso → `presentation.convertStalled`; total agotado → `presentation.convertTimeout`.
6. **Alta** (`PresentationImportService`): por cada imagen, SHA-256; si ya hay una fila con ese SHA-256 se reutiliza (diapositivas repetidas, y entre presentaciones); si no, se mueve a `files\<2 hex>\<sha256><ext>` (renombrado atómico) y se prepara su fila. Se mueve también el original a `files\` (fila `DOCUMENT`). **Una única transacción diferida** da de alta (o actualiza) la presentación, sus filas de imagen, el original y `PresentationSlides`; la primera sentencia es una escritura, como el resto de repositorios. Si la transacción falla, los archivos recién movidos que ninguna fila use se borran. Las miniaturas del hijo (320×180, JPEG) se mueven a `thumbs\<id>.jpg` tras el alta (si alguna falla, esa celda muestra un marcador; no es un error).
7. **Limpieza** de `tmp\pres-<guid>\` y de la copia local en el `finally`. Al arrancar, `tmp\` se limpia como ya se hace con los `.partial` (se amplía a las carpetas `pres-*`) y se hace el barrido de `POWERPNT` huérfano (§1.5).

**Cancelación** (`presentation.cancelImport`, carril PRIORITY: solo activa una bandera, nunca espera): la aplicación avisa al hijo por su entrada estándar, espera 2 s y, si no terminó, lo MATA con todo su árbol y mata también su `POWERPNT` propio (§1.5); borra lo temporal y publica `presentation.cancelled` («Importación cancelada. No se cambió nada»). Nada queda a medias en la base ni en `files\` porque el alta es el último paso y es una transacción.

**Progreso** (eventos `presentation.importProgress { importId, phase, done, total }`, solo ids y conteos): `validando → copiando (bytes) → convirtiendo (diapositivas) → guardando (diapositivas)`. El panel muestra «Convirtiendo diapositiva 12 de 48».

### 1.4 Ruta PDF (`--pdf`, respaldo y PDF directos)

- Abre el PDF desde la copia local con `PdfDocument.LoadFromFileAsync`. **Los fallos de carga se clasifican por `HRESULT`** (S2): `0x8007052B` → `presentation.passwordProtected` («Este PDF está protegido con contraseña. Quita la protección (o imprímelo a un PDF nuevo) e impórtalo otra vez.»); `0x80004005`, `0x80048018`, `0x80048014` y `0x8004808E` → `presentation.corrupt` («El PDF está dañado o incompleto»); cualquier otro → `presentation.corrupt` con el código numérico en el registro. **No se pide la contraseña en la v1.**
- Por cada página, una a una (nunca en paralelo): `GetPage(i)` → proporción (`Size`, que viene en DIP de 96 ppp: solo sirve la proporción; la rotación ya viene aplicada) → **tamaño de destino con el lado largo a `longSidePx`** (§2) → `RenderToStreamAsync` con `PdfPageRenderOptions { DestinationWidth, DestinationHeight, BackgroundColor = blanco }` → se escribe a la carpeta temporal → se libera la página. Una página que falla (`presentation.pageFailed`) NO tumba el resto: se sustituye por una imagen gris con el número de página y se avisa; si fallan más de 3 o la mitad, se aborta.
- **Formato**: PNG por omisión; si una imagen pasa de **3 MiB** se recodifica a JPEG de calidad 92 con los codificadores de WinRT del hijo (S2: JPEG 1920×1080 pesa 2,4 MiB frente a 6,1 de PNG en 15 páginas con fotos; las dos extensiones ya están en la lista de imágenes de la biblioteca).
- Texto, anotaciones y formularios: `Windows.Data.Pdf` pinta el contenido de página, no los campos de formulario interactivos ni algunas anotaciones. Es una limitación honesta (riesgo R1).

### 1.5 Ruta PowerPoint (`--pptx`, `.ppt` y `.pptx`) — la principal

Todo en el hijo, en un hilo STA propio, con COM de enlace tardío. **Reglas** (todas verificadas en S3 salvo que se indique):

1. **Detección sin lanzar nada**: `presentation.getCapabilities` lee el registro (`HKCR\PowerPoint.Application\CLSID` → `LocalServer32` → que `POWERPNT.EXE` exista; la versión sale de la versión del ejecutable) una vez en segundo plano al arrancar. Es solo una pista: lo que decide es el intento real. «Instalado» no garantiza que funcione (activación de Office, licencia): para eso están el vigilante (regla 4) y los tiempos límite.
2. **Si ya hay un `POWERPNT` en ejecución, la importación SE RECHAZA** (`presentation.powerPointBusy`) antes de crear nada: «PowerPoint está abierto. **Cierra PowerPoint (guarda tus cambios) y vuelve a importar.**» (Si no se ve ninguna ventana, el mensaje añade: «Si no ves ninguna ventana, finaliza Microsoft PowerPoint desde el Administrador de tareas».) **La aplicación NUNCA lo cierra por el operador:** no se usa esa instancia, no se cierra y no se mata nada (S3: COM se engancha a la instancia abierta y `Quit()` la cierra entera con los documentos del operador). Solo se arranca una instancia propia cuando no hay ninguna, y solo esa se cierra.
3. **Solo lectura, sin ventanas y sin macros**: `Application.AutomationSecurity = 3` (se lee de vuelta) y `DisplayAlerts = 1` ANTES de abrir; `Presentations.Open(ruta, ReadOnly: -1, Untitled: -1, WithWindow: 0)`; nunca `Visible = true`. Se abre una **copia sin título** (PowerPoint informa `ReadOnly = 0` por eso): el original no se modifica ni queda bloqueado (verificado por SHA-256). La automatización no usa la vista protegida: un archivo de internet se abre igual (verificado).
4. **Vigilante de ventanas (D8)**: un hilo del hijo mira cada 10 ms si el `POWERPNT` propio tiene alguna ventana visible. Si aparece una (diálogo de contraseña, de reparación, de activación…), **mata esa instancia** y la importación falla con `presentation.powerPointNeedsAttention` («PowerPoint necesita atención (contraseña, reparación del archivo o activación) y no se puede importar. Exporta la presentación a PDF… e impórtala»). Verificado con `.pptx` y `.ppt` con contraseña: el diálogo estuvo visible ≈ 35–200 ms. Una importación correcta nunca muestra ventanas.
5. **Exportar**: por cada diapositiva `Slide.Export(ruta, "PNG", ancho, alto)` con el tamaño de §2 (no `Presentation.Export` de todo, para tener progreso y poder abandonar entre diapositivas). **Las diapositivas ocultas** (`SlideShowTransition.Hidden`) **se omiten** y se informa «Se omitieron 3 diapositivas ocultas» (decisión 6; `SkippedHidden` en la base). Si TODAS están ocultas → `presentation.emptyPresentation`.
6. **Cierre**: `Presentation.Close()`, `Application.Quit()` solo si la instancia es nuestra; liberar los objetos COM. Se espera a que el `POWERPNT` propio salga (≈ 2,5 s); **si no sale en 8 s se mata por PID** (S3: tras un error de `Open`, `Quit()` no salió en 8 s).
7. **Supervisión y huérfanos**: el hijo anuncia `powerpoint {pid, startedByUs, startTicks}` en cuanto crea el objeto (el PID sale de comparar los `POWERPNT` antes y después de crearlo, no de `Application.HWND`, que no se pudo leer). La **aplicación** (no el hijo, que puede estar colgado) escribe `tmp\pres-<guid>\powerpoint.pid` con PID y hora de inicio, y ante tiempo límite, cancelación o cierre forzado del hijo mata **ese** proceso SOLO si su PID y su hora de inicio coinciden (nunca por nombre). **Barrido en el siguiente arranque**: lee los `powerpoint.pid` que queden y mata ese `POWERPNT` solo si coincide; un `POWERPNT` del operador no puede alcanzarse. Verificado en S3 (cuelgue simulado, cierre inesperado de la aplicación y barrido).
8. **Mensajes**: no instalado (`presentation.powerPointMissing`), ocupado (`presentation.powerPointBusy`), necesita atención (`presentation.powerPointNeedsAttention`), no se pudo abrir (`presentation.powerPointFailed`: archivo dañado `0x80CB4000/0x80CB4001`, etc.), se colgó (`presentation.convertStalled`). TODOS terminan con la salida del PDF.
9. Las fuentes que no estén instaladas en ESTE equipo se sustituyen al exportar (el PDF lleva las suyas incrustadas): se avisa en la ayuda, no se puede detectar (riesgo R5).

### 1.6 Qué pasa en cada caso

| Caso | Qué pasa |
|---|---|
| Archivo inexistente, vacío, directorio o ruta de dispositivo | `presentation.sourceInvalid` con el motivo; nada se toca. |
| Extensión no admitida (`.pptm`, `.odp`…) | Rechazo con el mensaje de «Exporta la presentación a PDF…». |
| `.pdf` que no empieza con `%PDF-` | `presentation.notPdf` («Este archivo no es un PDF válido»). |
| PDF **dañado o truncado** | El hijo no logra abrirlo (en < 100 ms, S2): `presentation.corrupt`. Nunca cuelga la aplicación (otro proceso, con tiempo límite). |
| PDF **con contraseña** | `0x8007052B` → `presentation.passwordProtected`. |
| `.pptx` **cifrado** | Se detecta por la firma y se rechaza antes de llamar a PowerPoint. |
| `.ppt` **cifrado** o cualquier archivo que abra un diálogo | El vigilante de ventanas cierra la instancia en ≈ 0,2 s: `presentation.powerPointNeedsAttention`. |
| `.pptx` o `.ppt` **dañado** | `Open` falla al instante (`0x80CB4001`/`0x80CB4000`): `presentation.powerPointFailed`; si PowerPoint no sale, se mata el propio por PID. |
| **PowerPoint ya abierto** | `presentation.powerPointBusy` con el mensaje de qué hacer; no se toca nada. |
| **PowerPoint no instalado** | `presentation.powerPointMissing` al instante con el mensaje del PDF (un PDF se importa normalmente). |
| **Enorme**: > 100 MiB o > 100 diapositivas | `presentation.tooLarge` / `presentation.tooManyPages` con el límite, antes de convertir. |
| **Disco lleno** | Antes (estimación) o durante (comprobación por imagen): `media.diskFull`, se borra lo temporal, nada en la base. |
| **USB retirado** a mitad de la copia | `media.sourceStalled` a los 15 s; después de la copia local ya no importa. |
| El hijo **se cae** (código de salida ≠ 0, sin `done`) | `presentation.workerCrashed`, temporales borrados, `POWERPNT` propio matado por PID; la aplicación sigue viva. Se registra el código de salida (número). |
| Cierre inesperado de la aplicación durante la importación | El Job mata al hijo; al arrancar se limpian `tmp\` y se hace el barrido del `POWERPNT` propio (§1.5). La base no tiene filas a medias. Si ocurrió entre mover los archivos y el alta, quedan imágenes sin fila: la cuarentena existente las recoge (§3.5). |
| Se pide importar mientras otra importación o el mantenimiento corre | `media.importBusy`. |
| Salida abierta y proyectando durante la importación | La importación no toca la salida ni la capa de contenido; corre en un hilo del carril lento con un hijo de prioridad `BelowNormal` y afinidad a un núcleo lógico por defecto, para que renderizar no quite CPU al video de fondo (a medir en PR-C). PowerPoint (ya mide ≈ 0,3 GB) se arranca sin ventana; **si el operador está usando PowerPoint se rechaza (regla 2), así que nunca compiten.** |

---

## 2. Resolución y relación de aspecto

- **Manda la proporción de la propia presentación** (decisión 3): cada diapositiva conserva la suya. PowerPoint la da (`PageSetup.SlideWidth/SlideHeight`) y el PDF por página.
- **Resolución (decisión 4)**: el **lado largo a `longSidePx` (1920 por defecto)**, independiente del proyector. Una 16:9 sale de **1920×1080**, una 4:3 de **1920×1440**, una 16:10 de 1920×1200, una A4 vertical de 1357×1920. Se calcula en una función pura (`SlideImagePlanner`): `ancho = round(lado × w / max(w,h))`, `alto = round(lado × h / max(w,h))`, mínimo 1 px. **Configurable**: `settings.json` → `presentations.longSidePx` (por defecto 1920, rango 960–3840) como valor por omisión de las importaciones nuevas, y **por presentación** (`Presentations.LongSidePx`), que se cambia con «Volver a convertir» (§3.4) sin pedir el archivo otra vez. Medido (S2/S3, lado 3840: 15 diapositivas con fotos en 3,2–5,7 s, 22–26 MiB) y S5 (decodificar 4K: mediana 53 ms).
- **Al proyectar la imagen se ajusta a la salida sin recortar** (`object-fit: contain` en el lienzo virtual de 1920×1080): una 4:3 a 1920×1440 se reduce a 1440×1080 y deja dos **franjas negras opacas** de 240 px; una 16:9 llena el lienzo. **No hay opción de recortar** (decisión 3). El negro es opaco: el fondo animado no se asoma por las franjas (una diapositiva es un documento autónomo).
- **Páginas mezcladas** (una presentación con diapositivas de proporciones distintas, o un PDF con páginas horizontales y verticales): cada una conserva su proporción y se centra. Al terminar la importación el panel resume «48 diapositivas: 40 en 16:9, 8 en 4:3» y, si la mayoría NO es 16:9 (p. ej. un PDF vertical A4), **avisa**: «Estas diapositivas son verticales: se verán con franjas grandes».
- **Memoria de la salida**: una imagen decodificada ocupa `ancho × alto × 4` bytes (1920×1080 = 8 MiB; 1920×1440 = 11 MiB; 3840×2160 = 33 MiB). La precarga (§5.1) usa un **presupuesto de ≈ 96 MiB decodificados** (la actual, la que sale y hasta 3 vecinas, menos si son grandes), no un número fijo de imágenes.
- **Miniaturas**: 320×180 máximo (ajustadas a su proporción), JPEG, las genera el hijo del mismo renderizado (no el panel). La biblioteca verifica y saca miniaturas de uno en uno desde el navegador del panel; 100 diapositivas ahí serían minutos de trabajo en el hilo del panel.
- **Escala distinta entre el panel y el proyector**: no aplica. Las diapositivas son imágenes de lienzo; el problema del texto que se reordena (hallazgo H3 de la Biblia) no existe aquí.

---

## 3. Almacenamiento

### 3.1 Dónde viven

**Todo en la misma `media\files\<2 hex>\<sha256>.<ext>` de la biblioteca** y las miniaturas en `media\thumbs\<id>.jpg`; no hay carpeta nueva. Las imágenes son `.png` o `.jpg`; **el original conservado** (`.pdf`, `.ppt` o `.pptx`) vive también en `files\` con su SHA-256 como nombre (decisión 5). El original sirve para **re-renderizar** (otra resolución, o después de corregir un defecto del convertidor) sin volver a importar ni pedir el archivo.

### 3.2 Reutilización de `MediaItems` y SHA-256

- Cada imagen distinta es una fila de `MediaItems` con `Kind = 'IMAGE'` y la columna nueva **`Source = 'PRESENTATION'`** (migración 15; el valor por omisión `'IMPORT'` deja intactas todas las filas existentes). `Status = 'OK'` desde el alta (la verificó la propia conversión: no se encola nada al reproductor oculto del panel), `HasThumbnail` según se pudo, `Width`/`Height` conocidos, `Name = 'Diapositiva'`.
- **El original es una fila `Kind = 'DOCUMENT'`, `Source = 'PRESENTATION'`**, con su nombre original (para reconocer una versión nueva), `Bytes` y `Sha256`. `Kind = 'DOCUMENT'` exige reconstruir `MediaItems` (S4). `MediaItemKind` gana `Document`; **un documento no se sirve a la salida ni se verifica en el navegador**: solo lo ve la importación de presentaciones.
- **Se ocultan en la biblioteca**: `media.list` y las búsquedas filtran `Source = 'IMPORT'`; `media.get`, `media.rename`, `media.move` y `media.delete` rechazan una fila de presentación (`media.managedByPresentation`). Así el operador no puede borrar a mano una diapositiva suelta ni verla mezclada con sus fondos.
- **`Sha256` es UNICO en `MediaItems`**: la misma imagen no se guarda dos veces. Una diapositiva en blanco o un logo repetido en 40 diapositivas ocupa un archivo y 40 filas de `PresentationSlides` que apuntan a la misma `MediaId`. Una imagen de presentación y un medio importado a mano con el mismo contenido también se funden (la fila conserva el `Source` del primero; el borrado de una presentación **nunca** borra una fila `Source = 'IMPORT'`, §3.6).
- Servir a la salida: igual que `media.setBackground`, **por id y nunca por ruta**: el backend resuelve la fila, valida con `MediaPathValidator` (existe, local, no extraíble) y entrega la URL `file:///` validada.

### 3.3 Verificar biblioteca

«Verificar biblioteca» (`MediaLibraryMaintenance`) **no cambia**: ya recorre todas las filas de `MediaItems`, incluidas las diapositivas y los originales. Un archivo que desapareció pasa a `Missing` como cualquier medio. La novedad es DERIVADA: `presentation.list/get` calcula `missingSlides` (diapositivas cuyo medio es `Missing` o `NULL`) y `originalMissing`; el panel muestra «Faltan 3 diapositivas» y el elemento de la lista queda con `presentationProblem`. **Las diapositivas faltantes se saltan con aviso** al navegar (como un medio faltante), sin romper la lista. Arreglo: **«Volver a convertir»** desde el original conservado (§3.4); si también falta el original, reimportar el archivo.

### 3.4 Reimportar, volver a convertir y versiones nuevas

La identidad es el **SHA-256 del original**, no el nombre. Tras la copia local (paso 3 de §1.3):

| Situación | Qué pasa |
|---|---|
| Mismo SHA-256 que una presentación existente **y está completa** | No se convierte nada: «Ya está importada como «X»» (el nombre solo viaja en la respuesta al panel) con «Mostrarla». |
| Mismo SHA-256 y **le faltan diapositivas** | Se ofrece **«Volver a convertir»**; se convierte desde el original conservado (o desde la copia que se acaba de leer, si falta el original) y se reemplazan las diapositivas. |
| Otro SHA-256 pero **mismo nombre de archivo** (sin distinguir mayúsculas, con o sin sufijos como « (1)» o « v2») o mismo título | El import termina antes de convertir con `presentation.needsDecision { existingId, kind: "similar" }` y el panel pregunta: **«Actualizar «X» (se conserva en tus listas)»** o **«Importar como una nueva»**. Nada se convierte hasta decidir. |
| Otro SHA-256 y otro nombre | Presentación nueva. |

- **«Volver a convertir»** (`presentation.rerender { id, expectedRevision, longSidePx? }`, carril lento): hace el mismo trabajo de importación pero con el **original conservado** como fuente (se copia a `tmp\` para no mantener bloqueado `files\`), con otra resolución si se pide; no pide el archivo. Es la razón de conservar el original. Si el original falta (`originalMissing`), responde `presentation.originalMissing` («Falta el archivo original; impórtalo de nuevo»).
- **Actualizar** (`presentation.import { replaceId, expectedRevision }`) conserva el `Id` de la presentación: **los elementos `PRESENTATION` de las listas siguen apuntando a ella** (sin tocar `PlaylistItems`). La transacción de alta cambia el original, `SourceSha256`, `SlideCount`, `SkippedHidden`, la fecha y sube `Revision`, borra las filas viejas de `PresentationSlides` y escribe las nuevas; el original anterior y las imágenes que nadie use se recolectan (§3.6). Si la revisión cambió, `presentation.conflict`. **Una diapositiva que se está proyectando ahora no se rompe**: sus imágenes viejas no se borran mientras sean la diapositiva o la precarga actual. Si la presentación nueva tiene menos diapositivas y la lista apuntaba a una posición más allá, la navegación se queda en la última («FIN»).

### 3.5 Cuarentena y «restaurar una base anterior»

- La **cuarentena** de `MediaLibraryMaintenance` no cambia: imágenes y originales son filas de `MediaItems`, así que mientras exista su fila no se tocan. Si se restaura un respaldo de la base ANTERIOR a unas importaciones de presentaciones (`--restore-backup`), los archivos de `files\` (imágenes **y originales**) quedan sin fila y se MUEVEN a `quarantine\<sello>\files\…`; el panel avisa cuántos; no se borra nada. Es un caso a PROBAR con presentaciones (PA-8).
- **Aviso del texto**: el aviso actual habla de «archivos de la biblioteca de medios». Se amplía el texto («…de la biblioteca de medios o de presentaciones…») sin cambiar el mecanismo.
- La ventana entre mover los archivos a `files\` y el alta (§1.3 paso 6) es de milisegundos; si la aplicación muriera ahí, el siguiente arranque los manda a la cuarentena con el aviso. Se acepta: no se pierde nada (el original queda entre ellos).
- Los **respaldos diarios NO incluyen `media\`** (también las diapositivas y los originales): se documenta en `CLAUDE.md`. Con los originales conservados, una presentación cuyas imágenes se perdieron se puede regenerar sin el archivo del operador; si se pierde **toda** la carpeta `media\`, se pierde el original también: copiar `media\` a mano sigue siendo del operador.

### 3.6 Borrar una presentación y recolección

- `presentation.delete { id, expectedRevision }` (carril lento): borra la presentación y sus `PresentationSlides` (cascada) en una transacción; los elementos de listas que la usaban quedan **«faltantes»** (`SET NULL`, como una canción borrada); la respuesta dice cuántos. No se bloquea el borrado por estar en una lista (igual que las canciones).
- **Recolección** (`SlideImageCollector`, pura + E/S inyectable): tras borrar o reemplazar, se buscan las filas `Source = 'PRESENTATION'` que **ninguna** `PresentationSlides` (imágenes) ni `Presentations.SourceMediaId` (original) referencia; sus filas y archivos (y miniaturas) se borran, **excepto** las que la salida muestra o precarga ahora (el controlador entrega el conjunto de URL en uso). También corre al arrancar (cubre un cierre entre el borrado y la recolección). Es una eliminación EXPLÍCITA de datos que el usuario pidió, no una limpieza silenciosa de `files\`: el mantenimiento sigue sin borrar nunca nada (regla C1).
- Una fila `Source = 'IMPORT'` jamás entra en la recolección.

---

## 4. Modelo de datos y migración 15

### 4.1 Esquema (migración 15, `0015_Presentations.sql`; las publicadas 1 a 14 NO se editan)

El borrador **validado con el `MigrationRunner` real sobre una base v14** (S4) está en `tools/spikes/presentaciones/migracion/0015_Presentations.borrador.sql`. Resumen de lo que hace, en este orden:

```sql
-- 1) Se SUELTAN los dos triggers de PlaylistItems (nombran MediaItems y Presentations; SQLite falla el RENAME si no existe la tabla que nombran) y se recrean AL FINAL
--    con el texto EXACTO de la migración 14.
DROP TRIGGER PlaylistItems_bi;  DROP TRIGGER PlaylistItems_bu;

-- 2) MediaItems se RECONSTRUYE: Kind admite 'DOCUMENT' (el original) y nace Source ('IMPORT' = lo importó el operador; 'PRESENTATION' = diapositiva u original, oculto).
CREATE TABLE MediaItems_new ( ...mismas columnas..., Kind TEXT NOT NULL CHECK (Kind IN ('VIDEO','AUDIO','IMAGE','DOCUMENT')),
                              ..., Source TEXT NOT NULL DEFAULT 'IMPORT' CHECK (Source IN ('IMPORT','PRESENTATION')) );
-- copia de TODAS las filas, DROP, RENAME de la nueva; se recrean IX_MediaItems_Sha256 (UNICO), IX_MediaItems_Folder_Name, IX_MediaItems_Kind y IX_MediaItems_Source.

-- 3) Presentations se RECONSTRUYE (patrón de las migraciones 3, 4, 11 y 14).
CREATE TABLE Presentations_new (
    Id INTEGER PRIMARY KEY, Title TEXT NOT NULL CHECK (length(Title) BETWEEN 1 AND 120),
    SourceType TEXT NOT NULL CHECK (SourceType IN ('CUSTOM','PDF','PPT','PPTX')),
    SourceMediaId INTEGER NULL REFERENCES MediaItems (Id) ON DELETE SET NULL,     -- el ORIGINAL conservado (fila DOCUMENT)
    SourceSha256 TEXT NULL CHECK (SourceSha256 IS NULL OR length(SourceSha256) = 64),
    OriginalFileName TEXT NULL, SourceBytes INTEGER NULL,
    SlideCount INTEGER NOT NULL DEFAULT 0 CHECK (SlideCount >= 0),
    SkippedHidden INTEGER NOT NULL DEFAULT 0,                                    -- diapositivas ocultas que se omitieron
    LongSidePx INTEGER NOT NULL DEFAULT 1920,                                    -- resolución con la que se convirtió
    Revision INTEGER NOT NULL DEFAULT 1, CreatedAt TEXT NOT NULL DEFAULT (...), UpdatedAt TEXT NOT NULL DEFAULT (...)
);
-- copia de lo existente (la tabla nadie la escribe hoy; igual se conserva TODO), DROP, RENAME; índice UNICO parcial sobre SourceSha256 y uno por Title.

-- 4) PresentationSlides: la imagen es una fila de MediaItems (ON DELETE SET NULL: si desaparece, la diapositiva queda «faltante»).
ALTER TABLE PresentationSlides ADD COLUMN MediaId INTEGER NULL REFERENCES MediaItems (Id) ON DELETE SET NULL;
CREATE UNIQUE INDEX IX_PresentationSlides_Unique ON PresentationSlides (PresentationId, SlideIndex);   -- + índice por MediaId

-- 5) Se recrean PlaylistItems_bi y PlaylistItems_bu (texto exacto de la migración 14).
```

- **`PlaylistItems` no se reconstruye**: el tipo `PRESENTATION`, `PresentationId` con `ON DELETE SET NULL`, `IsMissing`, `CK_PlaylistItems_Shape` y los triggers ya existen (migración 14). La migración solo suelta y recrea los dos triggers, con el texto idéntico.
- `PresentationSlides.ImagePath` y `ContentJson` (migración 1) se dejan como están: sin uso en la v1 (`ContentJson` queda reservado para un editor de texto futuro).
- El runner ya hace `PRAGMA foreign_keys = OFF` fuera de la transacción, copia previa con `VACUUM INTO` y `foreign_key_check` antes del `COMMIT`. `MigrationHashTests` fija el hash de la 15. **Una migración de DATOS: ninguna** (las filas existentes de `MediaItems` quedan como `IMPORT`). La prueba definitiva (`PresentationMigrationTests`) parte del borrador validado y añade: varias filas de cada tipo, una canción con fondo de la biblioteca y una lista con elementos `SONG`, `PASSAGE`, `NOTE`, `MEDIA` y `PRESENTATION` (con faltantes).
- **Faltante derivado**: no hay columna `IsMissing` en `PresentationSlides`; se calcula en la consulta con `LEFT JOIN MediaItems` (`MediaId IS NULL OR Status = 'MISSING'`).
- **Configuración** (no en la BD): `settings.json` → `presentations` (carga por bloque con aviso, como `audio` y `playlistDisplay`): `longSidePx` (1920; 960–3840), `transitionMs` (200; 0–5000), `maxSourceMiB` (100), `maxSlides` (100). El fin de la presentación sigue a `playlistDisplay.onItemEnd` (`stay` / `next` / `clear`), sin ajuste nuevo.
- Tamaño en el disco por presentación: `SUM(Bytes)` de las diapositivas (con reutilización) más el original, visible en la pestaña.

---

## 5. Uso en vivo

### 5.1 La capa: una diapositiva es un `Slide` con imagen

`Slide(Id, Blocks, Theme, Origin, Image?)`. Una diapositiva de presentación tiene `Blocks = []`, un tema por defecto (no se usa) y `Image = { Url, Preload: string[] }`: la URL `file:///` ya validada de SU imagen y hasta 3 URL de las diapositivas vecinas para precargar. `OutputState.SchemaVersion` pasa a **5** (cambia el significado de «slide»). El backend, no el panel, resuelve y valida todo (la salida sigue «tonta»).

En la salida (`ContentLayer`/`ContentSlot`): si el slide trae imagen, el búfer pinta un `<img>` de lienzo completo (`object-fit: contain`, negro opaco detrás) en vez del texto. Reglas que se añaden al contrato del crossfade:

1. **No se muestra hasta que decodifica** (`img.decode()` con un tope de 3 s): el fundido empieza cuando la imagen NUEVA está lista, y mientras tanto sigue el slide anterior (sin hueco, sin negro, sin destello). Si llega otra diapositiva durante la espera, gana la última (la regla actual de ráfagas).
2. **Si no decodifica** (archivo borrado, corrupto, memoria): se queda el slide anterior y la salida manda **`output.reportContentFailure { slideId, reason }`** (código, sin nombres); el backend lo ignora si ya no es el slide actual y publica `output.contentFailed` al panel con el texto en español («No se pudo mostrar la diapositiva 7: el archivo no está o está dañado»). Sin esto el operador creería que la diapositiva está en pantalla.
3. **Precarga**: la salida mantiene decodificadas la actual, la que sale y las vecinas de `Preload` dentro de un **presupuesto de ≈ 96 MiB** (una 1920×1080 son 8 MiB, una 1920×1440 11 MiB, una 3840×2160 33 MiB: con imágenes grandes se precargan menos) y **libera DE VERDAD las demás** (`src` vacío, quitar el nodo; S5: funciona, 300 cambios sin crecer). **[A PROBAR PR-C]** que 300 navegaciones no suben la memoria ni los nodos (como el `-Mode switch` de `media-test.ps1`).
4. El `OutputErrorBoundary`, la validación en el render del snapshot que trae el slide (`assertRenderableSlide`) y el principio de «un fallo de render conserva lo último pintado» valen igual para la imagen.

Qué hace cada control con una diapositiva (todo heredado de que está en la capa de contenido):

| Control | Efecto sobre la diapositiva |
|---|---|
| **Texto limpio**, **Negro**, **Logo** | La ocultan (el slide sigue en el estado); volver a Live la devuelve. |
| **Freeze** | La congela como al texto: lo que esté pintado se queda; navegar mientras tanto solo actualiza `latest` y al salir se aplica el último. |
| **Alerta rápida** | Se dibuja ENCIMA (capa 3), legible sobre cualquier imagen; no la afecta, y no cambia la diapositiva. |
| **Fondo animado / de canción** | No se toca ni se reinicia; queda tapado por el negro opaco de la imagen (una diapositiva en 16:9 tapa todo, una 4:3 deja las franjas negras). El video de fondo sigue decodificando debajo (coste aceptado en la v1; pausarlo reutilizaría el ajuste «pausar el fondo» de los videos: decisión mía n.º 2 del §8). |
| **Silencio** (`Ctrl+Alt+Shift+S`) | No hace nada (las diapositivas no tienen audio); no oculta ni cambia la diapositiva. Las pistas de audio de una lista siguen su propio camino. |
| **Emergencia / pausa de la salida** (`Ctrl+Alt+Shift+M`, monitor desaparecido, etc.) | Igual que con el texto: la ventana se minimiza, el estado (incluida la diapositiva) vive en C#; al reanudar, la diapositiva sigue ahí. No toca `OutputPauseState`, `OutputSafety` ni el sondeo de monitores. |
| **`Esc`** | `output.clearContent`: quita la diapositiva (queda el fondo). |
| **Cambiar a una canción o un pasaje** | `output.showContent` reemplaza la diapositiva con crossfade (texto ↔ imagen). El fondo de la canción se manda como siempre. |

### 5.2 El elemento `PRESENTATION` en las listas

- **Modo EDITAR**: «Añadir presentación» con el buscador de la pestaña (`PresentationPicker`, hermano de `LibraryPicker`: título, número de diapositivas, miniatura de la primera); una presentación con 0 diapositivas disponibles no se ofrece. Duplicar, mover y borrar usan los comandos pequeños existentes. `PlaylistNewItemDto` gana `presentationId`; `PlaylistItemDto` gana `presentationId`, `slideCount` y `presentationProblem` (`missingSlides` / `missingPresentation`).
- **Faltante**: si la presentación se borra, el elemento queda «faltante» con su título (política `SET NULL`), `projectable = false`, se salta con el aviso «Falta: …»; si solo faltan diapositivas, el elemento es proyectable y **las diapositivas faltantes se saltan** al navegar con el aviso «Se omitió la diapositiva 7 (falta el archivo)».
- **Elemento activo derivado**: `SlideOrigin { PlaylistId, ItemId, ItemType: "presentation", Position: índice }`, validado por `ContentValidator.ValidateOrigin` (que hoy admite `song`, `passage`, `media`). El panel deriva el elemento y la diapositiva activos del `origin` del slide confirmado por el backend (nunca de una marca propia) y, tras recargar el panel, se recupera sola.
- **Activar** (Enter / clic en la fila / `Ctrl+→` que llega a él): proyecta la **diapositiva 1** (siempre la primera; decisión mía n.º 3 del §8) con `presentation.show` (§6).

### 5.3 Navegación entre diapositivas

Con el elemento activo de tipo presentación (se amplía el mapa único `control/shortcuts.ts`; sin Ctrl/Alt, así que no chocan con los atajos globales; un test lo comprueba como los demás):

| Acción | Tecla / gesto |
|---|---|
| Diapositiva siguiente / anterior | `→` o `Av Pág` / `←` o `Re Pág` (las mismas teclas que las canciones: un control remoto «de presentador» que envía Av Pág / Re Pág funciona si el panel tiene el foco) |
| Primera / última | `Inicio` / `Fin` |
| Ir a la diapositiva N | `G` abre «Ir a la diapositiva» (número + Enter) |
| Saltar a una cualquiera | **clic** en su miniatura de la tira (proyecta de inmediato, como la Biblia; decisión mía n.º 4 del §8) |
| Siguiente / anterior **elemento** de la lista | `Ctrl+→` / `Ctrl+←` (igual que hoy) |
| Quitar | `Esc` |

- **Al final de la presentación**, `→` sigue `playlistDisplay.onItemEnd`: `stay` (por defecto) → «FIN · siguiente: …» sin proyectar nada; `next` → la primera del siguiente elemento proyectable; `clear` → quita la diapositiva. Al principio `←` no hace nada.
- **Navegación rápida**: las órdenes de `goto` pasan por `createLatestSender` (como mucho una cada 60 ms; la ÚLTIMA siempre llega; Enter va directo), igual que la Biblia. El crossfade de la salida ya reduce una ráfaga al primero y al último.
- **Miniaturas en el panel**: la tarjeta del elemento activo muestra la diapositiva actual y las dos siguientes (miniaturas del hijo, `thumbnailUrl` local como en la biblioteca); la pestaña «Presentaciones» muestra la tira completa virtualizada (≤ 300 celdas; solo se pintan las visibles). La insignia EN VIVO se DERIVA del estado confirmado (como la de la Biblia): EN VIVO solo si el `origin` del slide actual es esa diapositiva, la salida está abierta, sin pausa y en Live; si no, «OCULTO · Negro / Texto limpio / Logo / Congelado / Salida en pausa» o «LISTO».

### 5.4 Cómo viajan las órdenes (y la carrera con `Esc`)

- `presentation.show { presentationId, index, origin?, transitionMs? }` (carril **LENTO**): resuelve la presentación en la BD, **valida los archivos de TODAS sus diapositivas una vez** (`MediaPathValidator`, toca disco: por eso no puede ir por el carril en vivo), guarda en memoria una **sesión** `{ presentationId, revision, urls[] }` y proyecta la diapositiva `index`.
- `presentation.goto { presentationId, index, origin? }` (carril **EN VIVO**): solo memoria; usa la sesión ya validada (nunca disco) y proyecta. Si no hay sesión de esa presentación o su `revision` cambió, responde `presentation.notLoaded` y el panel manda `presentation.show` (una sola vez). Un `media.changed` o «Verificar biblioteca» invalida la sesión. Resultado: avanzar diapositivas cuesta lo mismo que avanzar versículos y nunca espera detrás de un fondo lento (la razón de ser de los tres carriles).
- **`ContentOrderGuard`** (nuevo, pura, hermana de `TransportOrder`): todo cambio del contenido (`output.showContent`, `output.clearContent`, `presentation.show`, `presentation.goto`) lleva su número de llegada (`OrderClock`) y el controlador aplica solo el de número más alto: un `presentation.show` numerado antes de una `Esc` y procesado después **se ignora**; así «pulsé Enter y enseguida Esc» deja la pantalla limpia, como espera el operador. Los comandos que van por el MISMO carril siempre llegan en orden, así que para ellos la guarda no cambia nada: **es el único cambio a la ruta en vivo existente** y por eso lleva una prueba específica (que `output.showContent` y `clearContent` se comportan igual que antes) y mutación (quitar la guarda hace fallar la prueba de la carrera).
- La diapositiva se proyecta como `output.stateChanged` normal con el `seq` global; no hay mensaje de salida nuevo salvo `output.reportContentFailure` (§5.1).

---

## 6. Protocolo IPC: versión nueva (**v20**)

| Mensaje | Dirección | Carril | Notas |
|---|---|---|---|
| `presentation.list` (query) | panel → C# | Live | `{ query? }` → título, `slideCount`, `missingSlides`, `originalMissing`, `sourceType`, bytes, `longSidePx`, `revision`, miniatura de la primera; tope de 500. |
| `presentation.get` (query) | panel → C# | Live | `{ id }` → diapositivas (`index`, `mediaId`, `thumbnailUrl`, `width`, `height`, `missing`), avisos (`skippedHidden`, proporciones). |
| `presentation.getCapabilities` (query) | panel → C# | Live | `{ pdf: bool, powerPoint: { state: "available" \| "notInstalled", version? }, longSidePx, maxSourceMiB, maxSlides }` (datos ya calculados al arrancar; NO lanza PowerPoint). |
| `presentation.import` | panel → C# | **Slow** | `{ path, title?, longSidePx?, replaceId?, expectedRevision?, asNew? }`; vuelve AL INSTANTE (hilo de fondo, una a la vez). |
| `presentation.rerender` | panel → C# | **Slow** | `{ id, expectedRevision, longSidePx? }`: «Volver a convertir» desde el original conservado. Igual que `import`: devuelve al instante y avisa por los mismos eventos. |
| `presentation.cancelImport` | panel → C# | **Priority** | Solo activa una bandera: nunca espera (distinto de `media.cancelImport`, que va por el lento; el hijo se mata dentro del hilo de importación). |
| `presentation.rename`, `presentation.delete` | panel → C# | **Slow** | Con `expectedRevision` (revisión caducada → `presentation.conflict`); `delete` responde cuántos elementos de listas quedan faltantes. |
| `presentation.show` | panel → C# | **Slow** | §5.4. |
| `presentation.goto` | panel → C# | **Live** | §5.4. Solo memoria. |
| `output.reportContentFailure` | salida → C# | Live | `{ slideId, reason }`; el backend lo ignora si ya no es el slide actual. |
| `presentation.importProgress`, `presentation.importFinished`, `presentation.changed` | C# → panel | — | Solo ids y conteos (`importFinished`: `{ ok, errorCode, errorMessage, presentationId, slideCount, warnings[], decision? }`; `warnings` son códigos y números: ocultas omitidas, páginas sustituidas, proporción dominante). |
| `output.contentFailed` | C# → panel | — | Texto en español, con la posición de la diapositiva (sin nombres). |

- **En la v20 `Document` entra al enum `MediaItemKind` de forma limpia** (decisión del usuario, 2026-11-30): la v19 no se toca; hasta entonces el original sale como `Image` con `IsDocument = true` y nunca viaja al panel. Al subir `v` se añade `document` a la unión de TypeScript, se fija la huella v20 y se quita el `IsDocument` provisional.
- **Cambios de formato**: `Slide.image` (opcional) en `output.stateChanged`; `OutputState.schemaVersion = 5`; `SlideOrigin.itemType` admite `presentation`; `PlaylistItemDto` (+ `presentationId`, `slideCount`, `presentationProblem`), `PlaylistNewItemDto` (+ `presentationId`), `settings` (`presentations`). `ProtocolContractTests` y `ProtocolFormatTests` con la huella fijada de la v20; `Every_catalog_message_has_a_deliberate_lane` actualizado; los scripts de `tools\` y los fixtures de JS toman la versión de su constante única (`protocol.ts`, `tests/protocol-version.mjs`).
- Errores esperados (códigos estables, texto en español puesto por el backend): `presentation.sourceInvalid`, `presentation.notPdf`, `presentation.tooLarge`, `presentation.tooManyPages`, `presentation.passwordProtected`, `presentation.corrupt`, `presentation.pageFailed` (aviso), `presentation.powerPointMissing`, `presentation.powerPointBusy`, `presentation.powerPointNeedsAttention`, `presentation.powerPointFailed`, `presentation.convertStalled`, `presentation.convertTimeout`, `presentation.workerCrashed`, `presentation.needsDecision`, `presentation.conflict`, `presentation.notFound`, `presentation.notLoaded`, `presentation.originalMissing`, `presentation.emptyPresentation`; se reutilizan `media.diskFull`, `media.sourceStalled`, `media.importBusy`, `media.cancelled` y `media.managedByPresentation` (nuevo). **Los mensajes de PowerPoint (no instalado, ocupado, necesita atención, falló, se colgó) terminan siempre con «Exporta la presentación a PDF desde PowerPoint (Archivo → Exportar → PDF) e impórtala».**
- **Privacidad**: los nombres de archivo y de presentación viajan solo en las consultas y respuestas que los necesitan; eventos, errores y registros llevan ids y conteos. La ruta de origen viaja una vez (el comando) y no se registra. El hijo solo escribe códigos y números (códigos `HRESULT` incluidos). El `RenderWorker` no tiene acceso a la base.
- `settings.getStatus` ya sirve de canal de avisos de arranque (p. ej. «se movieron N archivos…»): sin mensaje nuevo.

---

## 7. Plan de pruebas

### 7.1 Automáticas (C#, sin PowerPoint ni Office)

- **Validación de la fuente** (`PresentationSourceValidatorTests`, sistema de archivos falso): extensiones permitidas y rechazadas (`.pptm`, `.odp`), ruta de dispositivo, flujo alternativo, nombre reservado, vacío, directorio, tamaño límite exacto y límite+1, firmas (`%PDF-`, `PK\x03\x04`, `D0 CF 11 E0`), **`.pptx` con firma de documento compuesto = cifrado**, `.ppt` con la firma correcta.
- **Planificador de tamaños** (`SlideImagePlannerTests`, pura): 16:9 → 1920×1080, 4:3 → 1920×1440, 16:10, A4 vertical, página enorme y diminuta, rotación, otros `longSidePx` (960 y 3840); nunca supera el lado largo, conserva la proporción, mínimo de 1 px.
- **Servicio de importación** (`PresentationImportServiceTests`, hijo FALSO `IRenderWorker` que reproduce un guion de líneas; el mismo servicio para las dos rutas): progreso y orden de fases; **cancelación** a mitad (se mata el hijo y su `POWERPNT` propio, se borra todo, nada en la base); **vigilancia sin progreso** (el hijo falso se queda mudo → `convertStalled`, hijo matado); **tope total**; el hijo **se cae** → `workerCrashed`, aplicación viva; **disco lleno** antes y a mitad (`IFreeSpaceProvider` falso, parciales borrados); USB retirado en la copia (`sourceStalled`, como la prueba de medios); **tope de diapositivas** y de tamaño; página fallida sustituida; demasiadas fallidas → aborta; diapositivas idénticas reutilizan fila y archivo; **alta atómica** (un fallo de la transacción no deja filas ni archivos) y **el original conservado queda en `files\` con su fila `DOCUMENT`**; ocultas omitidas con aviso y `emptyPresentation` si todas lo están; reimportación: mismo SHA-256 completo («ya está»), mismo SHA-256 con faltantes («volver a convertir»), versión nueva con nombre parecido (`needsDecision`), actualizar conserva el `Id` y los elementos de las listas, menos diapositivas que antes; **volver a convertir** con otro `longSidePx` desde el original sin pedir el archivo, y con el original faltante (`originalMissing`); una sola importación a la vez (`media.importBusy`) con la de medios.
- **Supervisor de PowerPoint** (`PowerPointSupervisorTests`, con un hijo y un detector de procesos FALSOS): **solo mata el PID anunciado con `startedByUs` y cuya hora de inicio coincide**, y NUNCA otro (hijo falso que anuncia `startedByUs: false` → no se mata nada; un PID reutilizado con otra hora de inicio → no se mata); mata al `POWERPNT` propio ante tiempo límite, cancelación y caída del hijo; **si hay un `POWERPNT` en ejecución, la importación se rechaza con `powerPointBusy` ANTES de crear nada**; barrido de `powerpoint.pid` tras un cierre inesperado (coincide → mata; no coincide → no toca; archivo corrupto → lo ignora y lo borra); `.pptx` cifrado rechazado sin llamar al hijo; mensajes de PowerPoint terminan con la salida del PDF; el vigilante de ventanas (con una fuente de ventanas falsa) provoca `powerPointNeedsAttention`.
- **Repositorio y migración** (`PresentationRepositoryTests`, `PresentationMigrationTests`): **migración 14→15 sobre una base v14 real** (partiendo del borrador validado de S4): no se pierde nada de `MediaItems` (ids, SHA-256, fondos de canción), `Presentations`, `PresentationSlides` ni `PlaylistItems`; los triggers vuelven a estar y funcionan; `foreign_key_check` limpio; copia previa; idempotente; `MigrationHashTests` con el hash de la 15; crear con diapositivas repetidas, listar, borrar con elementos de listas (quedan faltantes), recolección (no borra lo que muestra la salida; no toca `Source = 'IMPORT'`; recolecta al arrancar tras un cierre entre el borrado y la recolección).
- **Biblioteca existente intacta**: `media.list` no muestra diapositivas ni originales; `media.delete/rename/move` los rechazan; **«Verificar biblioteca» marca faltante una diapositiva o el original** y la presentación lo refleja; un archivo de diapositiva u original sin fila → **cuarentena** y aviso; **restaurar una base anterior** (`--restore-backup`) con presentaciones importadas: nada se borra, todo a cuarentena (la prueba clave de la regla C1).
- **Guarda de orden de contenido** (`ContentOrderGuardTests`, `OutputControllerContentOrderTests`). **Diseñadas para FALLAR si se quita la guarda:**
  1. Prueba unitaria de la guarda pura (un número menor que el último aplicado se ignora; iguales, mayores y el primero se aplican; sin reloj ni hilos).
  2. **La carrera completa con el controlador real**: `presentation.show` numerado N y procesado DESPUÉS de una `output.clearContent` numerada N+1 → la pantalla queda limpia (y al revés: el `show` más nuevo gana); lo mismo con `output.showContent` de otro tipo; en los dos órdenes de proceso. Sin la guarda, esa prueba deja la diapositiva en pantalla y falla.
  3. **Prueba de cableado con un espía**: una guarda falsa que registra cada consulta; todas las rutas que cambian el contenido (`showContent`, `clearContent`, `presentation.show`, `presentation.goto`) la consultan. Si alguien quita la guarda de una ruta, el espía lo delata.
  4. **Mutación documentada en el commit** (quitar la guarda y ver las pruebas 1–3 fallar), como se hizo con `TransportOrder`.
  5. **`output.showContent` y `output.clearContent` se comportan exactamente como antes** para los comandos que ya llegaban en orden (el resto de las pruebas de la ruta en vivo, sin cambios).
- **Contenido**: `Slide` con imagen se valida (URL local de la biblioteca, sin bloques, tema por defecto, `Preload` ≤ 3 y todas locales); `goto` sin sesión → `notLoaded`; sesión invalidada por `media.changed`; `reportContentFailure` de un slide viejo se ignora; Texto limpio / Negro / Logo / Freeze / alerta / pausa de la salida con una diapositiva.
- **IPC y contratos**: `PresentationIpcTests` de extremo a extremo con la BD real y el hijo falso; `ProtocolContractTests`, `ProtocolFormatTests` (huella v20), carriles (`presentation.cancelImport` en Priority, `goto` en Live, `show`, `import` y `rerender` en Slow), `SourceRulesTests` (nada de `INSERT OR REPLACE` ni `new SqliteConnection`), ajustes (`presentations` por bloque, valores inválidos vuelven a su valor por defecto con aviso).
- **Privacidad**: una prueba de registro como la de medios: tras importar, mostrar y borrar con un título y un nombre de archivo reconocibles, el registro NO los contiene (solo ids y conteos); el hijo no escribe nada que no sea un código o un número.

### 7.2 Automáticas con el hijo REAL (Windows; no abren la aplicación)

- **PDF** (`RenderWorkerPdfTests`; **PDF sintéticos GENERADOS por código**: el escritor de S2 pasa al proyecto de pruebas, con rectángulos de colores, la fuente estándar Helvetica con texto inventado e imágenes JPEG generadas; nunca un PDF de terceros): N páginas → N imágenes del tamaño esperado; 16:9, 4:3 y vertical; página de tamaño absurdo; **PDF truncado**, sin `xref`, vacío y que no es PDF → `corrupt` sin colgar y con los `HRESULT` de S2; **PDF con contraseña** (el PDF cifrado sintético de S2) → `passwordProtected`; 100 y 101 páginas (el límite); **15 páginas con fotos en menos de 10 s** (S2: 3 s); el hijo no deja procesos y muere si el padre muere (Job + comprobación); análisis de píxeles (colores esperados en puntos conocidos).
- **PowerPoint** (`RenderWorkerPowerPointTests`, **con PowerPoint REAL; solo si `OAK_TEST_POWERPOINT=1`** y **nunca si ya hay un `POWERPNT` en ejecución**: la prueba se OMITE, no se fuerza; no corren en un `dotnet test` normal para no lanzar PowerPoint por sorpresa): las presentaciones las **genera la propia prueba con PowerPoint por COM** (el código del spike `pp-gen`: 15 diapositivas, 16:9 y 4:3, con imágenes sintéticas, una oculta) → **15 diapositivas con fotos en menos de 20 s** (S3: 5–6 s), ocultas omitidas, tamaños 1920×1080 y 1920×1440, `.ppt` antiguo, `.pptx` y `.ppt` con contraseña (→ `needsAttention` / `passwordProtected` en < 5 s y **sin ventana visible más de 1 s**), archivo truncado, archivo que no es `.pptx`; **al terminar NO queda ningún `POWERPNT`** (ni el propio con un archivo defectuoso); **con un `POWERPNT` propio de la prueba ya abierto con un documento, la importación se rechaza y ese documento y ese proceso siguen intactos** (la prueba arranca y cierra su propia instancia).
- **Cuelgue y huérfanos con PowerPoint real** (misma condición): `POWERPNT` suspendido por la prueba → el supervisor lo mata a tiempo y no queda nada; muerte del supervisor a mitad (proceso de prueba aparte) → el hijo muere con el Job y el barrido del siguiente arranque mata el `POWERPNT` propio y no otro.

### 7.3 Automáticas (JS: `npm test`, typecheck, lint)

- `presentation-panel` (modelo puro: siguiente / anterior / primera / última / ir a N / fin de elemento con `stay`, `next` y `clear`, saltar faltantes con aviso; controlador con un backend falso del protocolo REAL v20; importación con progreso, cancelación, `needsDecision`, errores —cada mensaje de PowerPoint termina con la salida del PDF—, «volver a convertir»; pestaña y tira virtualizada).
- `list-presentation` (activar, derivación del activo por `origin`, recarga del panel, `notLoaded` → `show` una sola vez, faltantes, teclas, `createLatestSender`, la carrera con `Esc` en el panel).
- `output-slide-image` (happy-dom NO decodifica: `decode()` simulado; el fundido espera a la decodificación; falla → se queda el anterior y se reporta; la última gana en una ráfaga; Freeze con imagen; precarga con presupuesto de memoria y liberación real de imágenes; el `ErrorBoundary`).
- `shortcuts` (las teclas nuevas no chocan con los globales ni con las del panel; solo actúan con el elemento activo de tipo presentación).

### 7.4 Pruebas reales con la app (scripts de `tools\`, Debug, salida en ventana normal, datos temporales, material GENERADO; la versión del protocolo se lee de `protocol.ts`)

- **`tools\presentation-test.ps1`** (nuevo): genera PDF sintéticos en un directorio temporal (16:9, 4:3, vertical, 15 y 100 páginas) y, si PowerPoint está y **no hay un `POWERPNT` abierto**, una presentación con PowerPoint por COM → importa por la interfaz real → progreso y miniaturas → proyecta en la SALIDA real y mide: tamaño aplicado, franjas de un 4:3, fundido sin hueco, `seq`, Freeze, Negro / Texto limpio / Logo / alerta / Esc / pausa de la salida; **300 navegaciones seguidas: la memoria del renderizador de la salida, los nodos y el montón de JS NO crecen**; cancelar a mitad (no quedan procesos `OakProyektor.RenderWorker` ni un `POWERPNT` propio; la prueba lo comprueba en el `finally`, lección I5); «volver a convertir»; borrar y comprobar que el disco queda limpio; el registro sin nombres.
- **Ampliar `tools\media-soak-test.ps1`** con un elemento `PRESENTATION` en su lista (navegar con teclas reales a lo largo de la hora) y **`tools\i8-frozen-panel-test.ps1 -Full`** (con el panel congelado la salida sigue mostrando la diapositiva y los atajos globales siguen funcionando).
- **Los scripts NUNCA matan un proceso que no lanzaron** y no empiezan si hay un `POWERPNT` abierto.

### 7.5 Manuales

**Con PDF y PowerPoint — posibles en esta máquina (PowerPoint 16.0.19127):**
- **PA-1**: con una presentación REAL de tu iglesia (`.pptx` o `.ppt`, que no entra al repositorio) y con su PDF exportado: importa las dos; revisa que las diapositivas se ven como el original (fuentes, imágenes, transparencias, degradados) y compara ambas rutas. Es la prueba de fidelidad que ningún test automático puede darte (riesgo R1).
- **PA-2**: una presentación 4:3 y una vertical: ¿el aviso de proporción sale?, ¿las franjas son aceptables en el proyector?
- **PA-3**: una presentación de 15 diapositivas con fotos: **¿se importa en pocos segundos?** (esperado: 5–6 s con PowerPoint, ≈ 3 s con PDF); una de 100 diapositivas: tiempo, disco ocupado, memoria durante y después, y que el video de fondo y la proyección no se entrecortan mientras convierte (**PR-C**).
- **PA-4**: archivos dañados (corta uno con un editor hexadecimal), vacíos, un archivo cualquiera renombrado a `.pptx`/`.ppt`/`.pdf`: mensajes claros y nada se rompe.
- **PA-5**: presentación y PDF con contraseña: el mensaje dice qué hacer y **no se queda ninguna ventana de PowerPoint**.
- **PA-6**: importar desde un USB y retirarlo a mitad de la copia; con disco casi lleno (otra unidad pequeña como `OAK_DATA_DIR`).
- **PA-7**: reimportar la misma («ya está»), una versión nueva con otro nombre y con el mismo («actualizar» frente a «nueva»), y comprobar que la lista conserva el elemento; cambiar `longSidePx` y «volver a convertir» sin dar el archivo; borrar a mano una diapositiva de `media\files` y «Verificar biblioteca» («Faltan N diapositivas», la lista no se rompe, «volver a convertir» lo arregla).
- **PA-8**: restaurar una base anterior con `--restore-backup` y abrir la aplicación: las imágenes y los originales van a la cuarentena y el panel lo avisa; reimportar las recupera.
- **PA-9**: con el proyector físico (**no verificado**): nitidez del texto fino a 1080p y a 720p, franjas de un 4:3, pase de diapositivas con un control remoto de presentador (Av Pág / Re Pág) con el foco en el panel, y el pase durante un fondo animado y con una alerta activa.
- **PA-10**: panel y salida en monitores con distinta escala (125 % y 100 %): una imagen no cambia con la escala; comprobar que el pase sigue fluido.
- **PP-1 (la crítica)**: **con PowerPoint abierto y con un documento tuyo abierto**, importar un `.pptx`: debe rechazarse con `powerPointBusy` y el mensaje de qué hacer, SIN cerrar ni tocar tu documento y **sin matar su proceso**. Probar también con PowerPoint minimizado a la bandeja y con una instancia sin ventanas (Administrador de tareas).
- **PP-2**: una importación normal NO muestra ninguna ventana de PowerPoint (ni un destello) y al terminar no queda `POWERPNT` (comprobar también justo después de pulsar «Importar» dos veces seguidas: la segunda no debe ver «PowerPoint abierto» por culpa de la propia agonía de la primera).
- **PP-3**: macros: un `.pptm` se rechaza; un `.pptx` con macros renombrado (si PowerPoint lo abre) NO ejecuta nada; un archivo descargado de internet (zona marcada) y uno bloqueado por el Centro de confianza: o se importa o falla con mensaje, nunca se cuelga.
- **PP-4**: PowerPoint colgado (diálogo de reparación, o cerrar el proceso con el depurador): a los 45 s la aplicación mata SOLO el `POWERPNT` que ella arrancó, informa y sigue viva. Matar la aplicación a mitad y volver a abrirla: el `POWERPNT` huérfano propio se cierra, el ajeno no.
- **PP-5**: primer arranque de PowerPoint tras reiniciar el equipo (el arranque en frío es más lento) y, si se puede, con Office sin activar: ¿cabe en los 45 s? ¿lo detecta el vigilante de ventanas?
- **PP-6**: una máquina SIN PowerPoint (otro equipo o una máquina virtual): el mensaje de `.pptx` pide el PDF, y el PDF se importa normalmente.
- **PP-7**: 100 diapositivas: duración y que se puede cancelar a mitad (se cierra el PowerPoint propio).
- **PP-8**: comparar las fuentes de la presentación en este equipo con las del PDF exportado desde el mismo PowerPoint (riesgo R5).

---

## 8. Riesgos y preguntas abiertas

### Riesgos

- **R1. Fidelidad.** PowerPoint exporta con su propio motor (la ruta principal, fiel); `Windows.Data.Pdf` renderiza el contenido de página con el motor de Windows y puede no pintar bien algunos PDF muy complejos (transparencias avanzadas, ciertos formatos de imagen), no pinta campos de formulario ni algunas anotaciones. Los spikes solo usaron material sintético: **PA-1 con una presentación real de la iglesia es la prueba más importante**. El panel muestra las miniaturas ANTES de dar por buena la importación («Revisa que se vean bien»).
- **R2. PowerPoint por COM, la ruta principal y la más frágil**: instancia ajena abierta (regla 2 de §1.5; S3 demostró que `Quit()` cerraría la del operador), diálogos modales (contraseña, reparación, activación: el vigilante de ventanas), arranque en frío más lento (45 s), versiones distintas de Office (los nombres COM usados son estables desde Office 97, pero solo se probó 16.0.19127), un `POWERPNT` que sobrevive (supervisor y barrido por PID + hora de inicio). Todo está acotado: otro proceso, tiempo límite, matar solo lo propio, y **ninguna ruta en vivo lo necesita**. La regla es «si hay duda, no tocar PowerPoint y pedir el PDF».
- **R3. Un hijo más es una pieza más que puede fallar.** Si el ejecutable del hijo falta (instalación dañada), `presentation.getCapabilities` dice `pdf: false` y `powerPoint: notInstalled` con el motivo; el resto de la aplicación funciona. Pesa ≈ 25 MiB.
- **R4. La importación bloquea a PowerPoint mientras dura** (5–6 s para 15 diapositivas): si el operador lo abre justo entonces, PowerPoint se engancha a la instancia propia de la aplicación (COM) y la cierra `Quit()`. Es una ventana corta; mitigación: la aplicación mantiene una marca interna «importando con PowerPoint» y el panel lo muestra; el mensaje de ayuda dice «no abras PowerPoint mientras se importa». No se puede evitar del todo (es COM).
- **R5. Fuentes**: una presentación convertida en un equipo sin las fuentes originales sale con otra tipografía; el PDF las incrusta. La ayuda lo explica.
- **R6. Memoria y disco**: con fotos reales el PNG pesará más que el de los spikes (que usaron degradados): se recodifica a JPEG lo que pase de 3 MiB. Con el tope de 100 diapositivas y 100 MiB de origen, el peor caso razonable ronda 300–500 MiB por presentación (más el original). Con reutilización por SHA-256 se acota. En la salida la precarga tiene presupuesto de memoria (≈ 96 MiB).
- **R7. La guarda de orden de contenido toca la ruta en vivo.** Aprobada; las pruebas del §7.1 están diseñadas para fallar si se quita.
- **R8. La migración 15 reconstruye `MediaItems`, la tabla de la biblioteca.** Validada con el runner real (S4), con copia previa y `foreign_key_check`; la prueba definitiva parte de una base v14 con datos de todos los tipos. Es la migración más delicada del módulo: se hace en su propio commit, antes que nada.
- **R9. Fuga de contenido de una presentación.** Las diapositivas y el original pueden contener letras de canciones o datos personales (avisos, listas de oración). Viven solo en la carpeta de datos; los registros y los eventos llevan ids y conteos; **el respaldo de `media\` es del operador**.
- **R10. Importaciones simultáneas**: se serializan por `storage.Gate`: una importación de una presentación (segundos) bloquea importar un video durante ese tiempo y la verificación de la biblioteca (`importBusy`). Aceptable.
- **R11. Control remoto de presentador**: solo funciona con el foco en el panel (envía teclas). Un atajo global para pasar diapositivas se descarta: ocupar teclas globales (Av Pág) rompería otras aplicaciones y no está pedido.
- **R12. Los tiempos límite son provisionales**: están medidos en este equipo (12 hilos, SSD); un equipo más lento (el de la iglesia) puede tardar más. Por eso llevan margen de 10 a 20 veces y son configurables.

### Decisiones tomadas por mí que no estaban en tus respuestas (cámbialas si no te sirven)

1. **PDF con contraseña**: no se pide la contraseña; mensaje que dice cómo quitarla.
2. **Fondo animado debajo de una diapositiva**: sigue corriendo, tapado por el negro opaco (coste de CPU/GPU invisible). Se puede reutilizar el ajuste «pausar el fondo» más adelante.
3. **Activar una presentación** proyecta siempre la diapositiva 1.
4. **Clic en una miniatura** proyecta de inmediato (como la Biblia).
5. **Transición** por omisión de 200 ms (`presentations.transitionMs`; 0 = corte).
6. **Extensiones**: solo `.pdf`, `.ppt` y `.pptx`; `.pptm`, `.pps`, `.ppsx`, `.potx`, `.odp` se rechazan con el mensaje del PDF.
7. **Recodificación a JPEG** de las imágenes que pasen de 3 MiB en PNG.
8. **Nombre en la lista**: «Presentación».

### Preguntas abiertas

Ninguna: las cinco de la ronda anterior están respondidas (ver «Respuestas del usuario a las preguntas abiertas» arriba).
---

## 9. Plan de implementación por etapas (commits pequeños; cada etapa deja el árbol verde, se compila y prueba antes de seguir, y se informa por separado con **qué se verificó** y **qué no se pudo verificar**)

**Etapa 0 — Spikes S1–S5: HECHA (2026-11-29).** Código en `tools/spikes/presentaciones/` (commit propio); resultados en este documento. Nada de la aplicación se tocó.

**Etapa 1 — Datos (sin interfaz): HECHA (2026-11-29).**
1. Migración 15 (`0015_Presentations.sql`: triggers soltados y recreados idénticos, `MediaItems` con `DOCUMENT` y `Source`, `Presentations`, `PresentationSlides.MediaId`) + hash fijado + versiones esperadas de las pruebas existentes. *Commit `a7c5c41`.*
2. Pruebas de la migración sobre una base v14 con datos de TODOS los módulos (`PresentationMigrationTests`): ninguna fila se pierde ni cambia, triggers e índices idénticos, claves foráneas conectadas, respaldo previo idéntico y restaurable. Validadas con mutaciones. *Commit `1b96f08`.*
3. Filas ocultas en la biblioteca: `Source`/`IsDocument` en `MediaItem`, `media.managedByPresentation`, `media.list` y totales sin lo oculto, renombrar/mover/borrar/verificar/miniatura/fondo/lista/`media.get` rechazados, y la imagen importada que ya era diapositiva pasa a la biblioteca (`PromoteToImportAsync`). **El enum `MediaItemKind` NO cambia** (no se toca el protocolo antes de la v20): el original sale como `Image` con `IsDocument = true`. *Commit `4f163c8`.*
4. Modelo (`Core.Presentations`) y repositorio (`PresentationRepository`): alta atómica con original y reutilización por SHA-256, actualizar conservando el Id, renombrar, borrar (elementos de listas «faltantes» y contados), recolección que no toca la biblioteca ni lo protegido, miniaturas; se retiran los tipos heredados sin uso de la migración 1. *Commit `5a61190`.*
5. «Verificar biblioteca» y cuarentena con presentaciones (faltantes que se reflejan, archivos que vuelven, restaurar una base anterior). *Commit `32811a3`.*

**Etapa 2 — Conversión (el hijo, las DOS rutas): HECHA (2026-11-30).**
0. Antes de empezar, la imagen compartida entre biblioteca y presentación: borrar la presentación NO borra la imagen de la biblioteca y borrar la imagen de la biblioteca se rechaza (`media.inUse`) mientras una diapositiva la use; con pruebas que fallan si se quita cualquiera de las dos protecciones. *Commit `709226c`.*
1. Reglas puras en `Core` (`SlideImagePlanner`, `PresentationSourceValidator` con la firma del archivo, mensajes con el texto acordado, tiempos límite medidos, protocolo de líneas del conversor) y la validación de ruta compartida con la importación de medios. *Commit `dd06e2f`.*
2. Proyecto `OakProyektor.RenderWorker` con las DOS rutas (PDF por `Windows.Data.Pdf`; PowerPoint por COM con vigilante de ventanas, solo lectura, macros desactivadas, espera y cierre del `POWERPNT` propio por PID + hora de inicio, tope de diapositivas, ocultas omitidas, JPEG si el PNG pasa de 3 MiB, miniaturas), copiado a `worker\` en build y publish. Pruebas del conversor real con PDF sintéticos. *Commit `5129b0f`.*
3. Pruebas con PowerPoint REAL, solo con `OAK_TEST_POWERPOINT=1`, PowerPoint instalado y ningún `POWERPNT` abierto (la prueba se omite, no se fuerza; solo cierra el que ella arranca, por PID y hora de inicio). *Commit `b6b481c`.*
4. Supervisor del conversor (tiempos límite, Job de Windows con `KILL_ON_JOB_CLOSE` y 2 GiB, cierre solo del PowerPoint propio, negativa si hay uno abierto, caída y ejecutable ausente o dañado), detector de PowerPoint por registro, barrido de huérfanos. *Commit `f688054`.*
5. Servicio de importación (`PresentationImportService`), recolector de archivos, limpieza al arrancar y conexión en la aplicación; la aplicación arranca y funciona igual sin PowerPoint y con el conversor ausente (comprobado arrancando la aplicación real con una carpeta de datos temporal, con y sin `worker\`). La versión de PowerPoint detectada se guarda en el registro de cada importación. *Commit `6785983`.*
6. Higiene: las pruebas compilan también en Release (`TreatWarningsAsErrors`); había `xUnit1031` en `AudioEngineTests` desde la corrección I2 porque solo se compilaba en Debug. *Commit `71cecca`.*

**Cómo se prueba con PowerPoint real:** `$env:OAK_TEST_POWERPOINT = "1"; dotnet test backend\tests\OakProyektor.Tests --filter RenderWorkerPowerPointTests` con PowerPoint CERRADO. Las pruebas generan sus presentaciones con PowerPoint por COM (texto inventado), arrancan y cierran SU propio PowerPoint y comprueban que no queda ninguno. Sin la variable, o con un `POWERPNT` abierto, se omiten.

**Etapa 3 — IPC: HECHA (2026-12-01; el usuario aprobó ampliarla con la guarda de orden, `show`/`goto` y la imagen del slide).**
6. Protocolo v20 (base): `MediaItemKind.Document` entra limpio al enum (fuera `IsDocument`), versión única 20 en `IpcCatalog.ProtocolVersion` y `PROTOCOL_VERSION`. *Commit `d0999a6`.*
6b. `ContentOrderGuard` + `ContentChanges`: todo cambio de contenido lleva su número de llegada y solo se aplica el más alto; `output.showContent`/`clearContent` pasan por la guarda sin cambiar su comportamiento. Pruebas de carrera con mutaciones. *Commit `ef9c6f2`.*
6c. `Slide.image` (`SlideImage`: URL `file:///` + hasta 3 de precarga), `SlideOrigin.presentation`, `ContentValidator.ValidateImage`, `OutputState.schemaVersion` 5. *Commit `d5c0521`.*
6d. Mensajes `presentation.list/get/getCapabilities/import/rerender/cancelImport/rename/delete/show/goto`, eventos `importProgress/importFinished/changed`, `output.reportContentFailure/contentFailed`; `PresentationSessionStore` (la sesión que hace de `goto` solo memoria); carriles (show lento, goto vivo, cancelImport prioridad); recolección al borrar que respeta lo que muestra la salida; huella v20 PROVISIONAL. *Commit `7caffe8`.*
- **Diferido a las etapas siguientes (a propósito):** `settings.presentations` (lado largo por omisión persistente; hoy cada importación lo lleva en su mensaje), los campos de presentación en `PlaylistItemDto`/`PlaylistNewItemDto` (etapa 5, con el repositorio de listas) y todo el dibujo en la salida (etapa 4, punto 8). **La huella v20 sigue siendo provisional** hasta cerrar esos campos: v20 aún no se ha publicado, por eso puede cambiar.
- `presentation.goto` no compara revisión: no toca la BD. La sesión se invalida al renombrar, borrar, importar/actualizar/volver a convertir y «Verificar biblioteca»; el siguiente `goto` responde `presentation.notLoaded`.

**Etapa 4 — Mostrar: HECHA (2026-12-01).** El punto 7 se adelantó a la etapa 3 (commits `ef9c6f2`, `d5c0521`, `7caffe8`). El 8 (`b29ed13`): `output/slideImages.ts` (decodificación con tope de 3 s, presupuesto de 96 MiB, liberación real con `src` vacío), `ContentLayer` que pinta una diapositiva SOLO cuando su imagen está decodificada (si falla se queda lo anterior y la salida manda `output.reportContentFailure`), última pedida gana, Freeze y controles maestros heredados. Pendiente de la etapa 6: medirlo en WebView2 real (PR-C). Además: el gancho de pruebas del conversor solo existe en Debug (con prueba que construye el Release), regla de PowerShell 5.1 en CLAUDE.md y detector de mojibake, validación del lado largo por IPC.
7. `Slide.image`, `ContentValidator`, `OutputState.schemaVersion = 5`, **`ContentOrderGuard`** (con las pruebas 1–5 del §7.1), `presentation.show`/`goto` con la sesión y `output.reportContentFailure`/`contentFailed`. Pruebas de C#. *Commit.* (La guarda va en su propio commit anterior, para que la mutación sea clara.)
8. Salida: `ContentSlot` con imagen, decodificación antes del fundido, precarga con presupuesto de memoria y liberación, Freeze, `reportContentFailure`. Pruebas de JS. *Commit.*

**Etapa 5 — Panel: HECHA (2026-12-01).**
- Pestaña «Presentaciones» (`control/presentations/`): «Elegir archivo…» (`presentation.pickFile`: diálogo nativo de Photino, que vuelve al instante y entrega la ruta por `presentation.filePicked`), o pegar la ruta; barra de progreso por diapositiva y Cancelar; mensajes por caso; «Actualizar» / «Crear nueva»; borrar avisando de las listas; cuadrícula de miniaturas con la diapositiva EN PANTALLA y la SIGUIENTE marcadas.
- **Arrastrar un archivo al panel NO es posible:** la página (WebView2 dentro de Photino) no recibe la ruta real de un archivo arrastrado ni de un selector HTML, y subir los bytes por el IPC no se hizo (hasta 100 MiB en base64). Se impide que el navegador lo abra (reemplazaría el panel) y se explica cómo importarlo.
- Elemento `PRESENTATION` en las listas (modos EN VIVO y EDITAR): backend (`PlaylistItems.PresentationId`, título, `slideCount`, `presentationProblem`, proyectable), alta, duplicar, borrar → «Falta», tira de miniaturas, «seguir con el siguiente» según `onItemEnd`.
- `SlideImage` lleva `presentationId` e `index`: el panel deriva «qué presentación y qué diapositiva están en vivo» del estado confirmado.
- **Control remoto (clicker):** AvPág/RePág, →/←, Inicio/Fin pasan de diapositiva desde CUALQUIER pestaña mientras la presentación SE VE. Se escucha en la fase de captura y se detiene la pulsación, para que la pestaña abierta no la atienda también. Con Ctrl/Alt/Mayús no se interpreta nada (Ctrl+→ sigue siendo «elemento siguiente» de la lista), ni con el foco en un cuadro de texto; con Texto limpio, Negro, Logo o la salida en pausa las teclas vuelven a ser de cada pestaña. Choca con: → / AvPág de la Biblia (página siguiente), → / AvPág de Canciones y Lista (diapositiva siguiente) → mientras hay una presentación visible mandan ellas.
- Ráfagas: el último pedido gana (envío agrupado cada 60 ms; `show` en vuelo sin `goto` hasta su eco; un `show` sin eco no se repite solo).

**Cómo hacer una prueba de escritorio con presentaciones REALES de la iglesia, sin proyector:**
1. Compilar y arrancar en Debug con datos aparte (`$env:OAK_DATA_DIR="C:\Temp\oak-prueba"`), con PowerPoint CERRADO para importar .pptx/.ppt (o importar el PDF exportado).
2. Pestaña «Salida»: abrir la salida en ventana normal (con un solo monitor se abre así) o en un segundo monitor SIN proyector físico.
3. Importar cada presentación real; mirar el aviso de ocultas omitidas y de páginas en gris; comparar cada diapositiva con la original (fuentes, imágenes, proporción 4:3 con franjas negras).
4. Proyectar con clic en miniaturas y con AvPág/RePág (o el control remoto real); pasar rápido; comprobar que queda la última pedida y que el panel no se traba.
5. Probar Negro / Texto limpio / Logo / Congelar / alerta / Esc con una diapositiva en pantalla, y la emergencia (Ctrl+Alt+Shift+M).
6. Añadir la presentación a una lista, activar con Enter, avanzar con →, llegar al final («FIN» o siguiente), y borrarla avisando de las listas.
7. Revisar el registro (`<datos>\logs`): sin títulos ni rutas, solo ids y conteos.

**Etapa 6 — Pruebas reales y documentación: EN CURSO (2026-12-01).** Hecho: `tools\presentation-test.ps1` (arranque con la pestaña nueva, diálogo «Elegir archivo…» abierto y cancelado por Win32, importación, PR-C medido; resultados en `docs/REF_PRESENTACIONES.md`, «Medidas») y `docs/REF_PRESENTACIONES.md` enlazado desde `CLAUDE.md`. **Pendiente: la prueba de escritorio del usuario (lista siguiente).** Sin hacer todavía: ampliar `media-soak-test.ps1` con un elemento `PRESENTATION` y `i8-frozen-panel-test.ps1` con una diapositiva (el §7.4 los pedía).

### Pruebas manuales PENDIENTES (nada de esto se ha podido automatizar o verificar en esta máquina)

| Id | Qué | Cómo / criterio de paso |
|---|---|---|
| **PA-1** | Fidelidad con una presentación REAL de la iglesia (`.pptx`/`.ppt` y su PDF exportado) | Importar las dos; comparar fuentes, imágenes, transparencias, degradados con el original y entre rutas. Es la prueba más importante (R1). |
| **PR-C con fotos reales** | Decodificación y memoria con material real | La medición del 2026-12-01 usó un PDF sintético de barras de color. Repetir con una presentación de fotos (`tools\presentation-test.ps1` solo genera PDF sintético; para una real: importar y navegar con AvPág 300 veces mirando el Administrador de tareas → «Detalles» → `msedgewebview2` del perfil de la salida). Criterio: renderizador y GPU sin subida sostenida; y con un video de fondo animado debajo, sin tirones. |
| **Clicker real** | Control remoto de presentador | Con el clicker conectado y el foco en el panel: Av Pág / Re Pág pasan la diapositiva desde cualquier pestaña; con la ventana de salida enfocada NO funcionan (R11, esperado). |
| **Diálogo «Elegir archivo…»** | Elegir de verdad un archivo | La prueba automática solo abre y cancela el diálogo. Elegir un `.pdf`/`.pptx` y confirmar que se importa; elegir un archivo de otro tipo; comprobar que el panel no se traba con el diálogo abierto. |
| **Proyector físico** | PA-9 y PA-10 | Nitidez del texto fino a 1080p y 720p, franjas de un 4:3, pase con el fondo animado y con una alerta, y con monitores a distinta escala (125 % / 100 %). |
| **Arranque en frío de PowerPoint** | PP-5 | Importar un `.pptx` justo tras reiniciar el equipo: ¿cabe en los 45 s?; si no, ajustar `RenderTimeouts` (provisionales, R12). |
| Resto de §7.5 | PA-2…PA-8, PP-1…PP-8 | Ver §7.5; PP-1 (PowerPoint abierto con un documento tuyo) es la crítica. |

**Etapa 5 (detalle original).**
9. Pestaña «Presentaciones» (importar con progreso y cancelar, decisión de reimportación, volver a convertir, tira de miniaturas virtualizada, renombrar, borrar, avisos de proporción, de ocultas y de diapositivas faltantes). Pruebas de JS. *Commit.*
10. Elemento `PRESENTATION` en las listas: añadir (modo EDITAR), activo derivado del `origin`, navegación y atajos, insignia derivada, faltantes, `onItemEnd`. Pruebas. *Commit.*

**Etapa 6 — Pruebas reales y documentación.**
11. `tools\presentation-test.ps1`, ampliación de `media-soak-test.ps1` y de `i8-frozen-panel-test.ps1`; ejecutar y medir PR-C. *Commit.*
12. `docs/REF_PRESENTACIONES.md` con el detalle, resumen y reglas clave en `CLAUDE.md` (protocolo v20, respaldos de `media\` con originales, regla de «nunca matar un `POWERPNT` ajeno», `PowerPoint ya abierto = rechazo»); estado de este documento. *Commit.*

La ruta PowerPoint ya no es posponible (decisión 2) y se construye en la etapa 2, justo después del PDF (el PDF se puede probar sin PowerPoint y de PowerPoint solo hace falta lo que dice el §7.2). La única ruta existente que se modifica es el contenido en vivo (la guarda de orden, etapa 4); el resto es código nuevo detrás de mensajes nuevos, más la migración 15 (etapa 1) que reconstruye dos tablas.

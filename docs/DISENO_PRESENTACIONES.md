# Diseño del módulo de presentaciones (propuesta; sin código todavía)

Estado: **PROPUESTA, pendiente de aprobación (2026-11-29).** Reglas del repo que aplican: ningún medio ni documento de terceros en el repositorio, los tests, el instalador ni la documentación (los PDF de prueba se GENERAN por código con bytes sintéticos; los `.pptx` de prueba los genera el propio script con PowerPoint, nunca se versionan); los registros llevan solo ids y conteos (nunca nombres de archivo, títulos ni rutas del operador); ningún texto con derechos de autor (una presentación suele traer letras de canciones: viven SOLO en la carpeta de datos local del operador); estabilidad en vivo por encima de funciones. Este documento NO toca la política de monitores, la pausa, los atajos globales ni el motor de audio: una diapositiva es una imagen que viaja por la capa de contenido que ya existe.

Objetivo: proyectar en un culto las diapositivas de una presentación (PowerPoint o PDF) **sin que PowerPoint, Office ni ningún conversor participen EN VIVO**: todo se convierte a imágenes al importar y en vivo solo se muestran imágenes locales, con el mismo comportamiento de fundido, Freeze, Negro, Texto limpio, Logo, alerta y pausa que el texto.

---

## Decisiones ya tomadas (no se reabren)

1. **Conversión al IMPORTAR; en vivo solo imágenes** con el motor de capas existente. Nada de controlar PowerPoint en vivo ni de interpretar el XML del `.pptx`.
2. **Ruta principal: PDF → imágenes con `Windows.Data.Pdf`** (incluido en Windows 10/11, sin dependencias nuevas). Todo funciona sin Office.
3. **Ruta opcional: `.pptx` → PNG con PowerPoint por COM**, solo si está instalado: fuera del proceso principal, con tiempo límite, cierre forzado de `POWERPNT` si se cuelga, sin ventanas visibles y con macros desactivadas. Si falla o no está, mensaje claro pidiendo el PDF. La aplicación nunca depende de esto.
4. **LibreOffice descartado.**
5. **Fuera de la v1**: animaciones, transiciones de PowerPoint, video incrustado y texto editable.

## Decisiones de diseño que este documento propone (resumen; el detalle está en cada sección)

| # | Propuesta | Por qué |
|---|---|---|
| D1 | **Las dos rutas corren en un proceso hijo aparte** (`OakProyektor.RenderWorker.exe`), no solo la de PowerPoint. | `Windows.Data.Pdf` es código nativo que procesa un archivo ajeno: un PDF hostil o roto que lo haga fallar de forma nativa mataría la aplicación, y durante un culto es inaceptable. Mismo mecanismo (tiempo límite, matar, nunca bloquear) para las dos. Además evita cambiar el `TargetFramework` de la aplicación (§1.2). |
| D2 | **Cada diapositiva es una fila de `MediaItems`** (`Kind = IMAGE`, `Source = 'PRESENTATION'`, oculta en la biblioteca) y `PresentationSlides` apunta a ella. | Reutiliza SHA-256, almacenamiento, `MediaPathValidator`, «Verificar biblioteca», cuarentena y detección de faltantes SIN tocar el mantenimiento. Las diapositivas idénticas (una en blanco, un logo) se guardan una vez. |
| D3 | **La diapositiva viaja en la capa de CONTENIDO** (`Slide` con una imagen en vez de bloques de texto), no en el fondo ni en el primer plano. | Hereda gratis: crossfade sin huecos, Freeze (se congela como el texto), Texto limpio / Negro / Logo (la ocultan), la alerta encima, la Esc de «quitar», el `origin` para el elemento activo. El fondo habría hecho que «Texto limpio» la dejara a la vista; el primer plano es de video con audio y NO se congela. |
| D4 | **`contain` con franjas negras opacas**; nunca recorta. | Un 4:3 en un proyector 16:9 recortado perdería el texto de los bordes. |
| D5 | **Protocolo v20** (`Slide.image`, comandos `presentation.*`, `output.reportContentFailure`); **migración 15**. | Ver §4 y §6. |
| D6 | **Una guarda de orden de llegada para el contenido** (`ContentOrderGuard`): `presentation.show` va por el carril lento y una `Esc` posterior no debe ser pisada. | Es la misma idea de `TransportOrder`, aplicada a texto y diapositivas (§5.4). Es el ÚNICO cambio a una ruta en vivo existente. |
| D7 | **No se conserva el archivo original** (solo su SHA-256). | Ahorra disco y evita guardar una copia de un documento con letras; el precio está en §8 (no se puede re-renderizar sin volver a importarlo). |

---

## 0. Qué existe y qué falta

**Existe (se reutiliza):**

| Pieza | Estado |
|---|---|
| Tablas `Presentations` y `PresentationSlides` (migración 1) | Existen y NADIE las escribe (`IPresentationRepository` solo lee). `Presentations.SourceType` solo admite `CUSTOM` y `PPTX`; `PresentationSlides` tiene `ImagePath` y `ContentJson` sin uso. Hay que reconstruir `Presentations` (§4). |
| `PlaylistItems`: tipo `PRESENTATION` + `PresentationId` (clave foránea `ON DELETE SET NULL`), `IsMissing`, triggers y `CHECK` de forma | **Ya preparado** (migraciones 3, 11 y 14): las listas no necesitan reconstruirse. `DISENO_LISTAS.md` §5 lo dejó «no se ofrece hasta la fase `.pptx`». |
| Biblioteca de medios: `MediaStorage`, `MediaImportService` (copia en bloques, SHA-256, espacio libre, vigilancia de 15 s, una importación a la vez con `storage.Gate`), `ImportSourceValidator`, `MediaLibraryMaintenance` (cuarentena, faltantes), `MediaLimits`, `IFreeSpaceProvider`, `MediaPathValidator` | Se reutilizan. Sus reglas «nunca borrar de `files\`» y «solo ids en los registros» aplican tal cual. |
| Capa de contenido: `Slide` (`Id`, bloques, tema, `origin`), crossfade de dos búferes (`crossfade.ts`), `freeze.ts`, `ContentValidator`, `OutputState.schemaVersion` | Se extiende `Slide` con una imagen (§5). |
| Listas EN VIVO: `activeFromOutput` por `origin`, `onItemEnd`, saltos, faltantes con aviso, `createLatestSender`; `SlideOrigin.ItemType` (`song`, `passage`, `media`) | Se añade `presentation` (`Position` = índice de la diapositiva). |
| Entrada con tres carriles, `OrderClock`, `TransportOrder`, `Every_catalog_message_has_a_deliberate_lane` | Se reutilizan; mensajes nuevos con carril deliberado (§6). |
| Aviso del panel por `settings.getStatus` | Sin mensajes nuevos para avisos de arranque. |

**Falta de verdad:**

1. Convertir (PDF y `.pptx`) a imágenes, en un proceso aparte, con progreso, cancelación y tiempos límite.
2. Importar y guardar la presentación (filas, imágenes, miniaturas) con reimportación segura.
3. Mostrar una imagen en la capa de contenido (con decodificación antes del fundido y precarga de las vecinas).
4. Navegar diapositiva a diapositiva en vivo (teclado, clics, saltos) y reflejarlo en la lista.
5. Pestaña «Presentaciones» del panel (importar, revisar miniaturas, borrar) y elemento `PRESENTATION` en el modo EDITAR de las listas.
6. Protocolo v20 y migración 15.

---

## 1. Flujo de importación

### 1.1 Qué se importa

| Entrada | Ruta | Condición |
|---|---|---|
| `.pdf` | **Principal**: `Windows.Data.Pdf` en el proceso hijo. | Windows 10 1809 o más nuevo (todo Windows 11). Sin Office. |
| `.pptx` | **Opcional**: PowerPoint por COM en el proceso hijo. | Solo si PowerPoint está instalado (comprobación barata del registro, sin lanzarlo). Si no: mensaje inmediato «Este equipo no tiene PowerPoint. Guarda la presentación como PDF (Archivo → Guardar como → PDF) e impórtala.» |
| `.ppt`, `.pps`, `.ppsx`, `.pptm`, `.odp`, `.key`, `.docx`… | **Rechazadas** con el mismo mensaje de «guárdalo como PDF». | `.pptm` (con macros) se rechaza siempre aunque haya PowerPoint. |

Lista cerrada v1: `.pdf` y `.pptx`. La ruta se pega COMPLETA en el formulario, igual que la importación de medios (la página no obtiene la ruta real de un selector de archivos).

### 1.2 Piezas

```
Panel ──presentation.import──▶ PresentationImportService (App, hilo propio, UNA a la vez, toma storage.Gate)
                                   │  1 validar fuente → 2 copiar a tmp + SHA-256 → 3 decidir (¿misma? ¿versión nueva?)
                                   │  4 lanzar RenderWorker ─▶ stdout: líneas JSON de progreso
                                   │  5 recibir imágenes en tmp\ → 6 mover a files\ y dar de alta (UNA transacción)
                                   ▼
                          OakProyektor.RenderWorker.exe  (proceso hijo; net10.0-windows10.0.19041.0)
                              --pdf  <copia local>  <carpeta tmp de salida>  <opciones>   (Windows.Data.Pdf)
                              --pptx <copia local>  <carpeta tmp de salida>  <opciones>   (COM tardío, sin ensamblados interop)
```

- **El hijo es un proyecto aparte** (`OakProyektor.RenderWorker`, `net10.0-windows10.0.19041.0`): `Windows.Data.Pdf` es una API WinRT y su proyección exige un `TargetFramework` de Windows, mientras que `Directory.Build.props` fija `net10.0` para todo y el proyecto de pruebas referencia la aplicación (un `net10.0` no puede referenciar un `net10.0-windows`). Con el hijo como ejecutable aparte (la aplicación lo referencia con `ReferenceOutputAssembly=false` solo para construirlo y copiarlo junto al ejecutable, en `worker\`) la aplicación, `Core`, `Data`, `Ipc` y los tests no cambian de `TargetFramework`. **[A VERIFICAR en el spike S1]**: que `dotnet build`, `dotnet run --project backend/src/OakProyektor.App`, `dotnet test` y la publicación copian el hijo, y que `CheckFrontendBuild` y `PhotinoPinTests` no se alteran.
- **Sin dependencias nuevas**: ni NuGet ni binarios de terceros. El hijo no usa ensamblados interop de Office (`Type.GetTypeFromProgID("PowerPoint.Application")` y `dynamic`/`InvokeMember`), así que no hay que distribuir `Microsoft.Office.Interop.PowerPoint` ni depende de la versión de Office.
- **Contrato del hijo** (tipos compartidos por enlace de archivo con `Core`, sin referencia de ensamblado): `progress {phase, done, total}`, `slide {index, file, width, height, bytes}`, `warning {code, count}`, `powerpoint {pid, startedByUs}`, `done {slides}`, `error {code, hresult?}`. **Nunca** lleva nombres de archivo, títulos ni texto de diapositivas: solo códigos y números.
- **El hijo no toma la instancia única, no abre ventanas ni toca la base de datos ni `media\`**: solo lee su copia local y escribe en una carpeta temporal que la aplicación le da. La aplicación es la única que da de alta y mueve a `files\`.
- **El hijo muere con la aplicación**: un objeto Job de Windows con `KILL_ON_JOB_CLOSE` y un límite de memoria (2 GiB) creado por la aplicación, más una comprobación del proceso padre en el hijo cada segundo (lección del hallazgo I5: nada de procesos huérfanos). Los scripts de `tools\` lo cierran en el `finally` como el resto.

### 1.3 Pasos y límites

Todo va por el carril LENTO; el handler de `presentation.import` solo valida lo mínimo, arranca el hilo y vuelve (como `media.import`). Una sola importación a la vez, compartida con la de medios y con el mantenimiento (`storage.Gate`): si hay otra, `media.importBusy`.

1. **Validar la fuente** (`PresentationSourceValidator`, hermana de `ImportSourceValidator`; función pura con sistema de archivos falso): ruta absoluta canónica; se admiten unidades extraíbles y de red (se lee una vez); no rutas de dispositivo (`\\.\…`), flujos alternativos ni nombres reservados; extensión de la lista; archivo regular no vacío; **tamaño ≤ 250 MiB** (`presentation.tooLarge`; configurable, más bajo que los 4 GiB de un video). **Firma del archivo**, sin interpretar su contenido: `.pdf` empieza con `%PDF-` en los primeros 1 024 bytes; `.pptx` con `PK\x03\x04`. Un «`.pptx`» que empieza con la firma de documento compuesto de Office (`D0 CF 11 E0`) es un archivo **cifrado con contraseña** (o un `.ppt` renombrado) → `presentation.passwordProtected` / `presentation.notPptx`, sin abrir PowerPoint.
2. **Espacio en disco**: antes de copiar, libre ≥ `tamaño de la copia + estimación de las imágenes + reserva` (reserva = `max(1 GiB, 5 %)`, la de medios; estimación = páginas × 2 MiB si ya se conocen, si no `3 × el tamaño del archivo`, con un tope de 1 GiB). Si no: `media.diskFull` con cuánto falta, sin tocar nada. Se vuelve a comprobar **antes de cada imagen** que el hijo entrega (un disco que se llena por otro programa) con el mismo `IFreeSpaceProvider` inyectable. Un fallo de escritura borra la carpeta temporal.
3. **Copia local con SHA-256** (en bloques de 1 MiB, vigilancia de 15 s sin avance → `media.sourceStalled`, abandono del hilo colgado y limpieza al volver; es la misma maquinaria de `MediaImportService`, extraída a una pieza común): **se convierte siempre desde la copia en `tmp\`, nunca desde el USB o la red**, para que retirar el USB a mitad de la conversión no la rompa.
4. **Decidir** (§3.4): misma presentación ya importada (mismo SHA-256 del original) → fin con aviso; otra versión del mismo archivo → el panel pregunta antes de convertir. Todo esto ocurre en segundos, antes de la parte lenta.
5. **Convertir** (el hijo; ver 1.4 y 1.5). La aplicación recibe las imágenes en una carpeta temporal `tmp\pres-<guid>\` y vigila:
   - **sin progreso durante 30 s** (por diapositiva: PDF) o **60 s** (PowerPoint, que arranca lento) → se mata el hijo y su árbol y se informa `presentation.convertStalled`;
   - **tope total de 15 min** (PDF) / **20 min** (PowerPoint) → `presentation.convertTimeout`;
   - **tope de páginas**: 300 (`presentation.tooManyPages`, configurable); se decide ANTES de convertir si el hijo puede dar el número de páginas (PDF: sí, al abrirlo; PowerPoint: `Slides.Count`) y se aborta sin haber generado nada.
6. **Alta** (`PresentationImportService`): por cada imagen, SHA-256; si ya hay una fila con ese SHA-256 se reutiliza (diapositivas repetidas, y entre presentaciones); si no, se mueve a `files\<2 hex>\<sha256><ext>` (renombrado atómico) y se prepara su fila. **Una única transacción diferida** da de alta (o actualiza) la presentación, sus filas de imagen y `PresentationSlides`; la primera sentencia es una escritura, como el resto de repositorios. Si la transacción falla, los archivos recién movidos que ninguna fila use se borran. Las miniaturas del hijo se mueven a `thumbs\<id>.jpg` tras el alta (si alguna no se puede mover, esa celda muestra un marcador; no es un error).
7. **Limpieza** de `tmp\pres-<guid>\` y de la copia local en el `finally`. Al arrancar, `tmp\` se limpia como ya se hace con los `.partial` (se amplía a las carpetas `pres-*`).

**Cancelación** (`presentation.cancelImport`, carril PRIORITY: solo activa una bandera, nunca espera): la aplicación avisa al hijo por su entrada estándar, espera 2 s y si no terminó lo MATA con todo su árbol; borra lo temporal y publica `presentation.cancelled` («Importación cancelada. No se cambió nada»). Nada queda a medias en la base ni en `files\` porque el alta es el último paso y es una transacción.

**Progreso** (eventos `presentation.importProgress { importId, phase, done, total }`, solo ids y conteos): `validando → copiando (bytes) → convirtiendo (diapositivas) → guardando (diapositivas)`. El panel muestra «Convirtiendo diapositiva 12 de 48».

### 1.4 Ruta PDF (`--pdf`)

- Abre el PDF desde la copia local con `PdfDocument.LoadFromFileAsync`. `PdfDocument.IsPasswordProtected` o el fallo de carga por contraseña → `presentation.passwordProtected` («Este PDF está protegido con contraseña. Quita la protección (o imprímelo a un PDF nuevo) e impórtalo otra vez.»). **No se pide la contraseña en la v1** (§8, pregunta 6).
- Por cada página, en este orden y una a una (nunca en paralelo: la memoria máxima es la de UNA página): `GetPage(i)` → tamaño en puntos y rotación → **tamaño de destino** (§2) → `RenderToStreamAsync` con `PdfPageRenderOptions { DestinationWidth, DestinationHeight, BackgroundColor = blanco }` → se escribe a la carpeta temporal → se libera la página. Una página que falla (`presentation.pageFailed`) NO tumba el resto: se sustituye por una imagen gris con el número de página y se avisa («La página 7 no se pudo convertir»); si fallan más de 3 o la mitad, se aborta la importación.
- **Formato de las imágenes**: PNG si pesa ≤ 4 MiB; si no (fotografías a pantalla completa) se recodifica a JPEG (calidad 92) y se usa esa. Las dos extensiones ya están en la lista de imágenes de la biblioteca y WebView2 las lee. **[A VERIFICAR en el spike S2]**: qué opciones expone `PdfPageRenderOptions` para elegir el codificador y qué tamaño sale en la práctica.
- Un PDF con una página de tamaño absurdo (`MediaBox` de 14 400 × 14 400 pt) no desborda la memoria: el tamaño de destino sale del cuadro de salida (§2), nunca del tamaño de la página.
- Texto, anotaciones y formularios: `Windows.Data.Pdf` pinta el contenido de página, no los campos de formulario interactivos ni algunas anotaciones. Es una limitación honesta (§8, riesgo R1).

### 1.5 Ruta PowerPoint (`--pptx`) — opcional y blindada

Todo en el hijo, en un hilo STA propio, con COM de enlace tardío. Reglas:

1. **Detección sin lanzar nada**: `presentation.getCapabilities` lee el registro (`HKCR\PowerPoint.Application\CLSID`) una vez en segundo plano al arrancar. Es solo una pista: lo que decide es el intento real.
2. **¿Había ya un PowerPoint abierto?** Antes de crear el objeto, el hijo comprueba si hay procesos `POWERPNT`. **Si el operador ya tiene PowerPoint abierto con SUS documentos, la importación NO usa esa instancia, NO la cierra y NO mata nada**: se rechaza con `presentation.powerPointBusy` («PowerPoint está abierto. Ciérralo o guarda la presentación como PDF.»). (COM reutilizaría la instancia abierta y un `Quit` o un cierre forzado destruiría trabajo ajeno: es el riesgo n.º 1 de esta ruta.) Solo se arranca una instancia propia cuando no hay ninguna, y solo esa se cierra.
3. **Sin ventanas y sin macros**: `Presentations.Open(ruta, ReadOnly: true, Untitled: true, WithWindow: false)`; `Application.AutomationSecurity = msoAutomationSecurityForceDisable` ANTES de abrir; `DisplayAlerts = ppAlertsNone`. No se usa `Visible = true`. **[A PROBAR con PowerPoint real: PP2, PP3]** que no aparece ninguna ventana (ni un destello) y que un archivo de internet (marca de la zona) o un bloqueo del Centro de confianza no deja un diálogo colgado: si lo hace, el tiempo límite lo mata y se informa.
4. **Exportar**: por cada diapositiva `Slide.Export(ruta, "PNG", ancho, alto)` con el tamaño de §2 (no `Presentation.Export` de todo, para tener progreso y poder abandonar entre diapositivas). Las diapositivas **ocultas** se omiten por defecto (`SlideShowTransition.Hidden`) y se informa «Se omitieron 3 diapositivas ocultas» (§8, pregunta 5).
5. **Cierre**: `Presentation.Close()`, `Application.Quit()` solo si es la instancia propia; `Marshal.ReleaseComObject` de todo; `GC.Collect`. Si algo se cuelga, la **aplicación** (no el hijo, que puede estar colgado) mata el PID de `POWERPNT` que el hijo anunció con `powerpoint {pid, startedByUs: true}` justo al crear la instancia (el PID sale de `Application.HWND` → `GetWindowThreadProcessId`), y escribe ese PID y su hora de inicio en `tmp\pres-<guid>\powerpoint.pid`. **Si la aplicación misma cae a mitad**, el siguiente arranque lee ese archivo y mata ese PID SOLO si coincide su hora de inicio (nunca por nombre): un `POWERPNT` del operador no puede alcanzarse.
6. **Mensajes**: no instalado (`presentation.powerPointMissing`), ocupado (`presentation.powerPointBusy`), no se pudo abrir (dañado, contraseña, bloqueado: `presentation.powerPointFailed`), se colgó (`presentation.convertStalled`). TODOS terminan con la salida: «Guarda la presentación como PDF desde PowerPoint (Archivo → Guardar como → PDF) e impórtala».
7. Las fuentes que no estén instaladas en ESTE equipo se sustituyen al exportar (el PDF lleva las suyas incrustadas): se avisa en la ayuda, no se puede detectar (riesgo R5).

### 1.6 Qué pasa en cada caso

| Caso | Qué pasa |
|---|---|
| Archivo inexistente, vacío, directorio o ruta de dispositivo | `presentation.sourceInvalid` con el motivo; nada se toca. |
| Extensión no admitida | Rechazo con el mensaje de «guárdalo como PDF». |
| `.pdf` que no empieza con `%PDF-` (renombrado, HTML, vacío) | `presentation.notPdf` («Este archivo no es un PDF válido»). |
| PDF **dañado o truncado** | El hijo no logra abrirlo o falla en una página: `presentation.corrupt` («El PDF está dañado o incompleto»); si falla solo alguna página, ver 1.4. Nunca cuelga la aplicación (otro proceso, con tiempo límite). |
| PDF/PPTX **con contraseña** | `presentation.passwordProtected`, con la salida (quitar la protección). |
| **Enorme**: > 250 MiB o > 300 páginas | `presentation.tooLarge` / `presentation.tooManyPages` con el límite, antes de convertir. |
| **Disco lleno** | Antes (estimación) o durante (comprobación por imagen): `media.diskFull`, se borra lo temporal, nada en la base. |
| **USB retirado** a mitad de la copia | `media.sourceStalled` a los 15 s; después de la copia local ya no importa. |
| El hijo **se cae** (código de salida ≠ 0, sin `done`) | `presentation.workerCrashed` («La conversión falló»), temporales borrados; la aplicación sigue viva. Se registra el código de salida (número). |
| Cierre inesperado de la aplicación durante la importación | Al arrancar se limpian `tmp\` y, si hay, `powerpoint.pid` (5, arriba). La base no tiene filas a medias (el alta es la última transacción). Si ocurrió entre el movimiento de archivos y el alta, quedan imágenes sin fila: la cuarentena existente las recoge (§3.5). |
| Se pide importar mientras otra importación o el mantenimiento corre | `media.importBusy`. |
| Dos instancias de la aplicación | Ya impide la instancia única. |
| Salida abierta y proyectando durante la importación | La importación no toca la salida ni la capa de contenido; corre en un hilo del carril lento con un hijo de prioridad normal. **Se baja la prioridad del hijo** (`BelowNormal`) y se limita a UN núcleo lógico de afinidad por defecto para que renderizar 200 páginas no quite CPU al video de fondo (medir en PR-C). |

---

## 2. Resolución y relación de aspecto

- **El lienzo de la salida es virtual de 1920×1080 (16:9)** (`OutputCanvas`) y se escala a la ventana. Las imágenes de diapositivas se generan para ENCAJAR dentro de ese cuadro conservando su proporción (`contain`): una página 16:9 sale de **1920×1080**; una 4:3, de **1440×1080**; una A4 vertical, de **764×1080**. Nunca se estira y nunca se recorta.
- **Calidad**: «Estándar» (por defecto, el cuadro de 1920×1080) o «Alta» (3840×2160, para un proyector 4K; ocupa unas 4 veces más disco y memoria; se elige al importar y se guarda en la presentación). Un renderizado vectorial a ese tamaño sale nítido; un PDF con imágenes rasterizadas no mejora. **[A PROBAR PR-3]** la nitidez del texto fino en un proyector real de 1080p y de 720p.
- **Franjas**: la capa de la imagen es un cuadro de lienzo completo con **negro opaco** detrás, así que un 4:3 se ve con dos franjas negras de 240 px y el fondo animado (si hay) NO se asoma por ellas. (Es la misma decisión `backdrop = black` del video: una diapositiva es un documento autónomo.) «Rellenar recortando» (`cover`) NO se ofrece en la v1: un 4:3 recortado a 16:9 pierde el 25 % de la altura, justo donde van los títulos y los pies (pregunta abierta 2).
- **Páginas mezcladas** (un PDF con una página horizontal y otra vertical): cada una conserva su proporción y se centra; el panel, al terminar la importación, resume «48 diapositivas: 40 en 16:9, 8 en 4:3» y, si la mayoría NO es 16:9 (p. ej. un PDF vertical A4), **avisa antes de dejarlo así**: «Este PDF es vertical: se verá con franjas grandes. Exporta la presentación a 16:9 si puedes».
- **Resolución de origen**: el cuadro de destino sale del cuadro de salida, no del tamaño de la página (§1.4). Si una página `.pptx` tiene otra proporción (p. ej. 16:10), PowerPoint la exporta con el alto proporcional.
- **Miniaturas**: 320×180 máximo, JPEG, las genera el hijo del mismo renderizado (no el panel). Es importante: la biblioteca verifica y saca miniaturas de uno en uno desde el navegador del panel; 100 diapositivas ahí serían minutos de trabajo en el hilo del panel.
- **Escala de pantalla distinta entre el panel y el proyector**: no aplica. Las diapositivas son imágenes de lienzo; el aviso del hallazgo H3 de la Biblia (texto que se reordena) no existe aquí.

---

## 3. Almacenamiento

### 3.1 Dónde viven

Las imágenes de las diapositivas viven en **la misma `media\files\<2 hex>\<sha256>.<ext>`** que el resto de la biblioteca, y sus miniaturas en `media\thumbs\<id>.jpg`. No hay carpeta nueva. El archivo original (`.pdf`/`.pptx`) **no se conserva** (D7): se guarda solo su SHA-256 (`Presentations.SourceSha256`) para reconocer una reimportación del mismo archivo.

### 3.2 Reutilización de `MediaItems` y SHA-256

- Cada imagen distinta es una fila de `MediaItems` con `Kind = 'IMAGE'` y la columna nueva **`Source = 'PRESENTATION'`** (migración 15; el valor por omisión `'IMPORT'` deja intactas todas las filas existentes). `Status = 'OK'` desde el alta (la verificación la hizo la propia conversión: no se encola nada al reproductor oculto del panel), `HasThumbnail` según se pudo, `Width`/`Height` conocidos, `Name = 'Diapositiva'` (el nombre no se muestra).
- **Se oculta en la biblioteca**: `media.list` y las búsquedas filtran `Source = 'IMPORT'`; `media.get`, `media.rename`, `media.move` y `media.delete` rechazan una fila de presentación (`media.managedByPresentation`). Así el operador no puede borrar a mano una diapositiva suelta ni verla mezclada con sus fondos.
- **`Sha256` es UNICO en `MediaItems`**: la misma imagen no se guarda dos veces. Una diapositiva en blanco o un logo repetido en 40 diapositivas ocupa un archivo y 40 filas de `PresentationSlides` que apuntan a la misma `MediaId`. Una imagen de presentación y un medio importado a mano con el mismo contenido también se funden (la fila conserva el `Source` del primero; el borrado de una presentación **nunca** borra un medio cuyo `Source = 'IMPORT'`, §3.6).
- Servir a la salida: igual que `media.setBackground`, **por id y nunca por ruta**: el backend resuelve la fila, valida con `MediaPathValidator` (existe, local, no extraíble) y entrega la URL `file:///` validada.

### 3.3 Verificar biblioteca

«Verificar biblioteca» (`MediaLibraryMaintenance`) **no cambia**: ya recorre todas las filas de `MediaItems`. Una diapositiva cuyo archivo desapareció pasa a `Missing` como cualquier medio. La novedad es DERIVADA: `presentation.list/get` calcula `missingSlides` (diapositivas cuyo medio es `Missing` o `NULL`) y el panel muestra «Faltan 3 diapositivas»; el elemento de la lista queda con `presentationProblem = missingSlides` y **las diapositivas faltantes se saltan con aviso** al navegar (como un medio faltante), sin romper la lista. Arreglo: **reimportar el mismo archivo** (§3.4, «reparar»).

### 3.4 Reimportar una versión nueva del mismo archivo

La identidad es el **SHA-256 del archivo original**, no el nombre. Tras la copia local (paso 3 de §1.3):

| Situación | Qué pasa |
|---|---|
| Mismo SHA-256 que una presentación existente **y está completa** | No se convierte nada: «Ya está importada como «X»» (el nombre solo viaja en la respuesta al panel) con «Mostrarla». |
| Mismo SHA-256 y **le faltan diapositivas** | Se ofrece **«Reparar»**: se convierte de nuevo y se reemplaza (mismo flujo que la actualización, abajo). Una reimpresión puede dar bytes distintos: por eso se reemplazan las diapositivas, no se «recuperan» por hash. |
| Otro SHA-256 pero **mismo nombre de archivo** (sin distinguir mayúsculas, con o sin sufijos como « (1)» o « v2») o mismo título | El import termina antes de convertir con `presentation.needsDecision { existingId, kind: "similar" }` y el panel pregunta: **«Actualizar «X» (se conserva en tus listas)»** o **«Importar como una nueva»**. Nada se convierte hasta decidir. |
| Otro SHA-256 y otro nombre | Presentación nueva. |

**Actualizar** (`presentation.import { replaceId, expectedRevision }`) conserva el `Id` de la presentación: **los elementos `PRESENTATION` de las listas siguen apuntando a ella** (sin tocar `PlaylistItems`). La transacción de alta cambia el `SourceSha256`, `SlideCount`, la fecha y sube `Revision`, borra las filas viejas de `PresentationSlides` y escribe las nuevas. Si la revisión cambió (otra importación), `presentation.conflict`. **Una diapositiva que se está proyectando ahora no se rompe**: sus imágenes viejas no se borran mientras sean la diapositiva o la precarga actual (§3.6). Si la presentación nueva tiene menos diapositivas y la lista apuntaba a una posición más allá, la navegación se queda en la última («FIN»).

### 3.5 Cuarentena y «restaurar una base anterior»

- La **cuarentena** de `MediaLibraryMaintenance` no cambia. Si se restaura un respaldo de la base ANTERIOR a unas importaciones de presentaciones (`--restore-backup`), las imágenes de `files\` quedan sin fila: se MUEVEN a `quarantine\<sello>\files\…` y el panel avisa cuántas, exactamente como con los videos; no se borra nada. Recuperarlas: volver a importar el original o devolver los archivos a su sitio con la aplicación cerrada (sin las filas de presentación igualmente habría que reimportar). Es un caso a PROBAR con presentaciones (P-A8).
- **Aviso del texto**: el aviso actual habla de «archivos de la biblioteca de medios». Se amplía el texto («…de la biblioteca de medios o de presentaciones…») sin cambiar el mecanismo.
- La ventana entre mover las imágenes a `files\` y el alta (§1.3 paso 6) es de milisegundos; si la aplicación muriera ahí, el siguiente arranque las manda a la cuarentena con el aviso. Se acepta: el original sigue en manos del operador y no se pierde nada.
- Los **respaldos diarios NO incluyen `media\`** (también las diapositivas): se documenta en `CLAUDE.md`. Una presentación cuyo `media\` se perdió queda con todas sus diapositivas «Faltan»; se arregla reimportando el original (por eso no se conserva solo la base). **Mantener el original** como parte del respaldo es del operador.

### 3.6 Borrar una presentación y recolección de imágenes

- `presentation.delete { id, expectedRevision }` (carril lento): borra la presentación y sus `PresentationSlides` (cascada) en una transacción; los elementos de listas que la usaban quedan **«faltantes»** (`SET NULL`, como una canción borrada); la respuesta dice cuántos. No se bloquea el borrado por estar en una lista (igual que las canciones).
- **Recolección** (`SlideImageCollector`, pura + E/S inyectable): tras borrar o reemplazar, se buscan las filas `Source = 'PRESENTATION'` que **ninguna** `PresentationSlides` referencia; sus filas y archivos (y miniaturas) se borran, **excepto** las que la salida muestra o precarga ahora (el controlador entrega el conjunto de URL en uso). También corre al arrancar (cubre un cierre entre el borrado y la recolección). Es una eliminación EXPLÍCITA de datos derivados que el usuario pidió (el original lo conserva el operador), no una limpieza silenciosa de `files\`: el mantenimiento sigue sin borrar nunca nada (regla C1).
- Una fila `Source = 'IMPORT'` jamás entra en la recolección.

---

## 4. Modelo de datos y migración 15

### 4.1 Esquema (migración 15, `0015_Presentations.sql`; las publicadas 1 a 14 NO se editan)

```sql
-- 1) MediaItems: de dónde sale cada imagen. 'IMPORT' = el operador la importó; 'PRESENTATION' = diapositiva (oculta en la biblioteca).
ALTER TABLE MediaItems ADD COLUMN Source TEXT NOT NULL DEFAULT 'IMPORT' CHECK (Source IN ('IMPORT', 'PRESENTATION'));
CREATE INDEX IX_MediaItems_Source ON MediaItems (Source) WHERE Source <> 'IMPORT';

-- 2) Presentations se RECONSTRUYE (el CHECK de SourceType no admite 'PDF'); patrón de las migraciones 3, 4, 11 y 14.
CREATE TABLE Presentations_new (
    Id               INTEGER PRIMARY KEY,
    Title            TEXT NOT NULL CHECK (length(Title) BETWEEN 1 AND 120),
    SourceType       TEXT NOT NULL CHECK (SourceType IN ('CUSTOM', 'PDF', 'PPTX')),
    SourceSha256     TEXT NULL CHECK (SourceSha256 IS NULL OR length(SourceSha256) = 64),   -- SHA-256 del ORIGINAL (no se conserva el archivo)
    OriginalFileName TEXT NULL,                                                              -- solo para reconocer una versión nueva; nunca en un registro
    SourceBytes      INTEGER NULL,
    SlideCount       INTEGER NOT NULL DEFAULT 0 CHECK (SlideCount >= 0),
    SkippedHidden    INTEGER NOT NULL DEFAULT 0,                                            -- diapositivas ocultas de PowerPoint que se omitieron
    Quality          TEXT NOT NULL DEFAULT 'STANDARD' CHECK (Quality IN ('STANDARD', 'HIGH')),
    Revision         INTEGER NOT NULL DEFAULT 1,
    CreatedAt        TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    UpdatedAt        TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
);
-- copia de lo existente (la tabla nadie la escribe hoy; igual se conserva TODO): Title se recorta a 120.
INSERT INTO Presentations_new (Id, Title, SourceType, CreatedAt, UpdatedAt) SELECT Id, substr(Title, 1, 120), SourceType, CreatedAt, CreatedAt FROM Presentations;
-- ... los triggers de PlaylistItems que nombran Presentations se sueltan ANTES del DROP y se recrean DESPUÉS (texto idéntico al de la migración 14):
--     SQLite vuelve a analizar los triggers al renombrar y falla si uno nombra una tabla que no existe en ese instante. [A PROBAR en el test de migración 14→15].
DROP TABLE Presentations;
ALTER TABLE Presentations_new RENAME TO Presentations;
CREATE UNIQUE INDEX IX_Presentations_SourceSha256 ON Presentations (SourceSha256) WHERE SourceSha256 IS NOT NULL;
CREATE INDEX IX_Presentations_Title ON Presentations (Title COLLATE NOCASE);

-- 3) PresentationSlides: la imagen es una fila de MediaItems (ON DELETE SET NULL: si desaparece, la diapositiva queda «faltante»).
ALTER TABLE PresentationSlides ADD COLUMN MediaId INTEGER NULL REFERENCES MediaItems (Id) ON DELETE SET NULL;
CREATE UNIQUE INDEX IX_PresentationSlides_Unique ON PresentationSlides (PresentationId, SlideIndex);
CREATE INDEX IX_PresentationSlides_MediaId ON PresentationSlides (MediaId) WHERE MediaId IS NOT NULL;
-- ImagePath y ContentJson (migración 1) se dejan como están: sin uso en la v1 (ContentJson queda reservado para un editor de texto futuro).
```

- **`PlaylistItems` no se reconstruye**: el tipo `PRESENTATION`, `PresentationId` con `ON DELETE SET NULL`, `IsMissing`, `CK_PlaylistItems_Shape` y los triggers `BEFORE INSERT/UPDATE` ya existen (migración 14). La migración solo tiene que dejar los triggers intactos tras reconstruir `Presentations`.
- El runner ya hace `PRAGMA foreign_keys = OFF` fuera de la transacción, copia previa con `VACUUM INTO` y `foreign_key_check` antes del `COMMIT`. `MigrationHashTests` fija el hash de la 15. Una migración de DATOS: ninguna (las filas existentes de `MediaItems` quedan como `IMPORT`).
- **Faltante derivado**: no hay columna `IsMissing` en `PresentationSlides`; se calcula en la consulta con `LEFT JOIN MediaItems` (`MediaId IS NULL OR Status = 'MISSING'`).
- **Configuración** (no en la BD): `settings.json` → `presentations` (carga por bloque con aviso, como `audio` y `playlistDisplay`): `transitionMs` (200; 0–5000), `maxSourceMiB` (250), `maxSlides` (300), `quality` por omisión (`standard`). El fin de la presentación sigue a `playlistDisplay.onItemEnd` (`stay` / `next` / `clear`), sin ajuste nuevo.
- Tamaño en el disco por presentación: `SUM(Bytes)` de las diapositivas (con reutilización), visible en la pestaña.

---

## 5. Uso en vivo

### 5.1 La capa: una diapositiva es un `Slide` con imagen

`Slide(Id, Blocks, Theme, Origin, Image?)`. Una diapositiva de presentación tiene `Blocks = []`, un tema por defecto (no se usa) y `Image = { Url, Preload: string[] }`: la URL `file:///` ya validada de SU imagen y hasta 3 URL de las diapositivas vecinas para precargar. `OutputState.SchemaVersion` pasa a **5** (cambia el significado de «slide»). El backend, no el panel, resuelve y valida todo (la salida sigue «tonta»).

En la salida (`ContentLayer`/`ContentSlot`): si el slide trae imagen, el búfer pinta un `<img>` de lienzo completo (`object-fit: contain`, negro opaco detrás) en vez del texto. Reglas que se añaden al contrato del crossfade:

1. **No se muestra hasta que decodifica** (`img.decode()` con un tope de 3 s): el fundido empieza cuando la imagen NUEVA está lista, y mientras tanto sigue el slide anterior (sin hueco, sin negro, sin destello). Si llega otra diapositiva durante la espera, gana la última (la regla actual de ráfagas).
2. **Si no decodifica** (archivo borrado, corrupto, memoria): se queda el slide anterior y la salida manda **`output.reportContentFailure { slideId, reason }`** (código, sin nombres); el backend lo ignora si ya no es el slide actual y publica `output.contentFailed` al panel con el texto en español («No se pudo mostrar la diapositiva 7: el archivo no está o está dañado»). Sin esto el operador creería que la diapositiva está en pantalla.
3. **Precarga**: la salida mantiene como máximo 4 imágenes decodificadas (la actual, la que sale y las vecinas de `Preload`) y **libera DE VERDAD las demás** (`src` vacío, quitar el nodo). Con calidad «Alta» la precarga baja a 1 (4 × 33 MB serían demasiado). **[A PROBAR PR-C]** que 300 navegaciones no suben la memoria ni los nodos (como el `-Mode switch` de `media-test.ps1`).
4. El `OutputErrorBoundary`, la validación en el render del snapshot que trae el slide (`assertRenderableSlide`) y el principio de «un fallo de render conserva lo último pintado» valen igual para la imagen.

Qué hace cada control con una diapositiva (todo heredado de que está en la capa de contenido):

| Control | Efecto sobre la diapositiva |
|---|---|
| **Texto limpio**, **Negro**, **Logo** | La ocultan (el slide sigue en el estado); volver a Live la devuelve. |
| **Freeze** | La congela como al texto: lo que esté pintado se queda; navegar mientras tanto solo actualiza `latest` y al salir se aplica el último. |
| **Alerta rápida** | Se dibuja ENCIMA (capa 3), legible sobre cualquier imagen; no la afecta, y no cambia la diapositiva. |
| **Fondo animado / de canción** | No se toca ni se reinicia; queda tapado por el negro opaco de la imagen (una diapositiva en 16:9 tapa todo, una 4:3 deja las franjas negras). El video de fondo sigue decodificando debajo (coste aceptado en la v1; pregunta 7 sobre pausarlo, que reutilizaría el ajuste «pausar el fondo» de los videos). |
| **Silencio** (`Ctrl+Alt+Shift+S`) | No hace nada (las diapositivas no tienen audio); no oculta ni cambia la diapositiva. Las pistas de audio de una lista siguen su propio camino. |
| **Emergencia / pausa de la salida** (`Ctrl+Alt+Shift+M`, monitor desaparecido, etc.) | Igual que con el texto: la ventana se minimiza, el estado (incluida la diapositiva) vive en C#; al reanudar, la diapositiva sigue ahí. No toca `OutputPauseState`, `OutputSafety` ni el sondeo de monitores. |
| **`Esc`** | `output.clearContent`: quita la diapositiva (queda el fondo). |
| **Cambiar a una canción o un pasaje** | `output.showContent` reemplaza la diapositiva con crossfade (texto ↔ imagen). El fondo de la canción se manda como siempre. |

### 5.2 El elemento `PRESENTATION` en las listas

- **Modo EDITAR**: «Añadir presentación» con el buscador de la pestaña (`PresentationPicker`, hermano de `LibraryPicker`: título, número de diapositivas, miniatura de la primera); una presentación con 0 diapositivas disponibles no se ofrece. Duplicar, mover y borrar usan los comandos pequeños existentes. `PlaylistNewItemDto` gana `presentationId`; `PlaylistItemDto` gana `presentationId`, `slideCount` y `presentationProblem` (`missingSlides` / `missingPresentation`).
- **Faltante**: si la presentación se borra, el elemento queda «faltante» con su título (política `SET NULL`), `projectable = false`, se salta con el aviso «Falta: …»; si solo faltan diapositivas, el elemento es proyectable y **las diapositivas faltantes se saltan** al navegar con el aviso «Se omitió la diapositiva 7 (falta el archivo)».
- **Elemento activo derivado**: `SlideOrigin { PlaylistId, ItemId, ItemType: "presentation", Position: índice }`, validado por `ContentValidator.ValidateOrigin` (que hoy admite `song`, `passage`, `media`). El panel deriva el elemento y la diapositiva activos del `origin` del slide confirmado por el backend (nunca de una marca propia) y, tras recargar el panel, se recupera sola.
- **Activar** (Enter / clic en la fila / `Ctrl+→` que llega a él): proyecta la **diapositiva 1** (o la última vista, no: siempre la primera; pregunta 8) con `presentation.show` (§6).

### 5.3 Navegación entre diapositivas

Con el elemento activo de tipo presentación (se amplía el mapa único `control/shortcuts.ts`; sin Ctrl/Alt, así que no chocan con los atajos globales; un test lo comprueba como los demás):

| Acción | Tecla / gesto |
|---|---|
| Diapositiva siguiente / anterior | `→` o `Av Pág` / `←` o `Re Pág` (las mismas teclas que las canciones: un control remoto «de presentador» que envía Av Pág / Re Pág funciona si el panel tiene el foco) |
| Primera / última | `Inicio` / `Fin` |
| Ir a la diapositiva N | `G` abre «Ir a la diapositiva» (número + Enter) |
| Saltar a una cualquiera | **clic** en su miniatura de la tira (o doble clic si se prefiere no proyectar de un roce: pregunta 9) |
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
| `presentation.list` (query) | panel → C# | Live | `{ query? }` → título, `slideCount`, `missingSlides`, `sourceType`, bytes, `revision`, miniatura de la primera; tope de 500. |
| `presentation.get` (query) | panel → C# | Live | `{ id }` → diapositivas (`index`, `mediaId`, `thumbnailUrl`, `width`, `height`, `missing`), avisos. |
| `presentation.getCapabilities` (query) | panel → C# | Live | `{ pdf: bool, powerPoint: "available" \| "notInstalled" \| "unknown", maxSourceMiB, maxSlides }` (datos ya calculados al arrancar; NO lanza PowerPoint). |
| `presentation.import` | panel → C# | **Slow** | `{ path, title?, quality, replaceId?, expectedRevision?, asNew? }`; vuelve AL INSTANTE (hilo de fondo, una a la vez). |
| `presentation.cancelImport` | panel → C# | **Priority** | Solo activa una bandera: nunca espera (distinto de `media.cancelImport`, que va por el lento; el hijo se mata dentro del hilo de importación). |
| `presentation.rename`, `presentation.delete` | panel → C# | **Slow** | Con `expectedRevision` (revisión caducada → `presentation.conflict`); `delete` responde cuántos elementos de listas queda faltantes. |
| `presentation.show` | panel → C# | **Slow** | §5.4. |
| `presentation.goto` | panel → C# | **Live** | §5.4. Solo memoria. |
| `output.reportContentFailure` | salida → C# | Live | `{ slideId, reason }`; el backend lo ignora si ya no es el slide actual. |
| `presentation.importProgress`, `presentation.importFinished`, `presentation.changed` | C# → panel | — | Solo ids y conteos (`importFinished`: `{ ok, errorCode, errorMessage, presentationId, slideCount, warnings[], decision? }`; `warnings` son códigos y números: ocultas omitidas, páginas sustituidas, proporción dominante). |
| `output.contentFailed` | C# → panel | — | Texto en español, con la posición de la diapositiva (sin nombres). |

- **Cambios de formato**: `Slide.image` (opcional) en `output.stateChanged`; `OutputState.schemaVersion = 5`; `SlideOrigin.itemType` admite `presentation`; `PlaylistItemDto` (+ `presentationId`, `slideCount`, `presentationProblem`), `PlaylistNewItemDto` (+ `presentationId`), `settings` (`presentations`). `ProtocolContractTests` y `ProtocolFormatTests` con la huella fijada de la v20; `Every_catalog_message_has_a_deliberate_lane` actualizado; los scripts de `tools\` y los fixtures de JS toman la versión de su constante única (`protocol.ts`, `tests/protocol-version.mjs`).
- Errores esperados (códigos estables, texto en español puesto por el backend): `presentation.sourceInvalid`, `presentation.notPdf`, `presentation.notPptx`, `presentation.tooLarge`, `presentation.tooManyPages`, `presentation.passwordProtected`, `presentation.corrupt`, `presentation.pageFailed` (aviso), `presentation.powerPointMissing`, `presentation.powerPointBusy`, `presentation.powerPointFailed`, `presentation.convertStalled`, `presentation.convertTimeout`, `presentation.workerCrashed`, `presentation.needsDecision`, `presentation.conflict`, `presentation.notFound`, `presentation.notLoaded`, `presentation.emptyPresentation`; se reutilizan `media.diskFull`, `media.sourceStalled`, `media.importBusy`, `media.cancelled` y `media.managedByPresentation` (nuevo).
- **Privacidad**: los nombres de archivo y de presentación viajan solo en las consultas y respuestas que los necesitan; eventos, errores y registros llevan ids y conteos. La ruta de origen viaja una vez (el comando) y no se registra. El hijo solo escribe códigos y números. El `RenderWorker` no tiene acceso a la base.
- `settings.getStatus` ya sirve de canal de avisos de arranque (p. ej. «se movieron N archivos…»): sin mensaje nuevo.

---

## 7. Plan de pruebas

### 7.1 Automáticas (C#, sin PowerPoint ni Office)

- **Validación de la fuente** (`PresentationSourceValidatorTests`, sistema de archivos falso): extensiones permitidas y rechazadas (`.pptm`, `.ppt`, `.odp`), ruta de dispositivo, flujo alternativo, nombre reservado, vacío, directorio, tamaño límite exacto y límite+1, firma `%PDF-`, firma `PK\x03\x04`, firma `D0 CF 11 E0` = cifrado.
- **Planificador de tamaños** (`SlideImagePlannerTests`, pura): 16:9, 4:3, 16:10, A4 vertical, página enorme (14 400 × 14 400 pt) y diminuta, rotación 90°, calidad Estándar y Alta; nunca supera el cuadro, conserva la proporción, mínimo de 1 px.
- **Servicio de importación** (`PresentationImportServiceTests`, hijo FALSO `IRenderWorker` que reproduce un guion de líneas): progreso y orden de fases; **cancelación** a mitad (se mata el hijo, se borra todo, nada en la base); **vigilancia sin progreso** (el hijo falso se queda mudo → `convertStalled`, hijo matado); **tope total**; el hijo **se cae** → `workerCrashed`, aplicación viva; **disco lleno** antes y a mitad (`IFreeSpaceProvider` falso, parciales borrados); USB retirado en la copia (`sourceStalled`, como la prueba de medios); **tope de páginas**; página fallida sustituida; demasiadas fallidas → aborta; diapositivas idénticas reutilizan fila y archivo; alta atómica (un fallo de la transacción no deja filas ni archivos); reimportación: mismo SHA-256 completo («ya está»), mismo SHA-256 con faltantes («reparar»), versión nueva con nombre parecido (`needsDecision`), actualizar conserva el `Id` y los elementos de las listas, menos diapositivas que antes; una sola importación a la vez (`media.importBusy`) con la de medios.
- **Repositorio y migración** (`PresentationRepositoryTests`, `PresentationMigrationTests`): **migración 14→15 sobre una base v14 real** con canciones, listas, un elemento `PRESENTATION` y medios (sin perder nada, triggers de `PlaylistItems` intactos y funcionando, la copia previa se hace, idempotente), `MigrationHashTests` con el hash de la 15, crear con diapositivas repetidas, listar, borrar con elementos de listas (quedan faltantes), recolección (no borra lo que muestra la salida; no toca `Source = 'IMPORT'`; recolecta al arrancar tras un cierre entre el borrado y la recolección).
- **Biblioteca existente intacta**: `media.list` no muestra diapositivas; `media.delete/rename/move` las rechazan; **«Verificar biblioteca» marca faltante una diapositiva** y la presentación lo refleja; un archivo de diapositiva sin fila → **cuarentena** y aviso; **restaurar una base anterior** (`--restore-backup`) con presentaciones importadas: nada se borra, todo a cuarentena (la prueba clave de la regla C1).
- **Contenido y orden** (`ContentOrderGuardTests`, `OutputControllerPresentationTests`): `Slide` con imagen se valida (URL local de la biblioteca, sin bloques, tema por defecto, `Preload` ≤ 3 y todas locales); una diapositiva y una `Esc` cruzadas entre carriles (la carrera de §5.4, en los dos órdenes de proceso); `goto` sin sesión → `notLoaded`; sesión invalidada por `media.changed`; `reportContentFailure` de un slide viejo se ignora; Texto limpio / Negro / Logo / Freeze / alerta / pausa de la salida con una diapositiva; **`output.showContent` y `clearContent` se comportan exactamente como antes** (el resto de los tests de la ruta en vivo, sin cambios).
- **IPC y contratos**: `PresentationIpcTests` de extremo a extremo con la BD real y el hijo falso; `ProtocolContractTests`, `ProtocolFormatTests` (huella v20), carriles (`presentation.cancelImport` en Priority, `goto` en Live, `show` e `import` en Slow), `SourceRulesTests` (nada de `INSERT OR REPLACE` ni `new SqliteConnection`), ajustes (`presentations` por bloque, valores inválidos vuelven a su valor por defecto con aviso).
- **Privacidad**: una prueba de registro como la de medios: tras importar, mostrar y borrar con un título y un nombre de archivo reconocibles, el registro NO los contiene (solo ids y conteos); el hijo no escribe nada que no sea un código o un número.
- **El hijo real con PDF** (`RenderWorkerPdfTests`, en Windows, sin Office; **PDF sintéticos GENERADOS por código** —un escritor mínimo de PDF en el proyecto de pruebas, con rectángulos de colores y la fuente estándar Helvetica con texto inventado «Diapositiva 3»—, nunca un PDF de terceros): N páginas → N imágenes del tamaño esperado; 16:9, 4:3 y vertical; página de tamaño absurdo; **PDF truncado** (se corta el archivo generado) → `corrupt` sin colgar; archivo que no es PDF; 300 y 301 páginas (el límite); el hijo termina y no deja procesos; el hijo muere si el padre muere (Job + comprobación); mutación (si se quita el tope de tamaño, la prueba lo detecta). **PDF con contraseña**: generar uno sintético cifrado a mano es posible pero frágil; si el escritor de PDF de pruebas no lo logra en un tiempo razonable, esa prueba pasa a MANUAL (PA-5) y se dice. La página renderizada se compara por **análisis de píxeles** (colores esperados en puntos conocidos; sin comparar imágenes de terceros).
- **Ruta PowerPoint sin PowerPoint** (`PowerPointRouteTests`): con el detector falso «no instalado», `.pptx` → `powerPointMissing` con el mensaje de «guárdalo como PDF»; el `.pptx` cifrado (firma OLE) se rechaza sin llamar a nada; `powerPointBusy` con un detector falso «ya hay un POWERPNT»; la lógica del supervisor que **mata solo el PID anunciado con `startedByUs`** y NUNCA otro (hijo falso que anuncia `startedByUs: false` → no se mata nada); lectura de `powerpoint.pid` tras un cierre y verificación de la hora de inicio.

### 7.2 Automáticas (JS: `npm test`, typecheck, lint)

- `presentation-panel` (modelo puro: siguiente / anterior / primera / última / ir a N / fin de elemento con `stay`, `next` y `clear`, saltar faltantes con aviso; controlador con un backend falso del protocolo REAL v20; importación con progreso, cancelación, `needsDecision`, errores; pestaña y tira virtualizada).
- `list-presentation` (activar, derivación del activo por `origin`, recarga del panel, `notLoaded` → `show` una sola vez, faltantes, teclas, `createLatestSender`, la carrera con `Esc` en el panel).
- `output-slide-image` (happy-dom NO decodifica: `decode()` simulado; el fundido espera a la decodificación; falla → se queda el anterior y se reporta; la última gana en una ráfaga; Freeze con imagen; precarga y liberación real de imágenes; el `ErrorBoundary`).
- `shortcuts` (las teclas nuevas no chocan con los globales ni con las del panel; solo actúan con el elemento activo de tipo presentación).

### 7.3 Pruebas reales con la app (scripts de `tools\`, Debug, salida en ventana normal, datos temporales, material GENERADO; la versión del protocolo se lee de `protocol.ts`)

- **`tools\presentation-test.ps1`** (nuevo): genera PDF sintéticos en un directorio temporal (16:9, 4:3, vertical, 60 páginas) → importa por la interfaz real → progreso y miniaturas → proyecta en la SALIDA real y mide: tamaño aplicado, franjas de un 4:3, fundido sin hueco, `seq`, Freeze, Negro / Texto limpio / Logo / alerta / Esc / pausa de la salida; **300 navegaciones seguidas: la memoria del renderizador de la salida, los nodos y el montón de JS NO crecen**; cancelar a mitad (no quedan procesos `OakProyektor.RenderWorker`; la prueba lo comprueba con `Get-Process` en el `finally`, lección I5); borrar y comprobar que el disco queda limpio; el registro sin nombres.
- **Ampliar `tools\media-soak-test.ps1`** con un elemento `PRESENTATION` en su lista (navegar con teclas reales a lo largo de la hora) y **`tools\i8-frozen-panel-test.ps1 -Full`** (con el panel congelado la salida sigue mostrando la diapositiva y los atajos globales siguen funcionando).
- **Antes de cada ejecución**: asegurarse de que no hay instancias huérfanas ni `POWERPNT` ajenos (los scripts NUNCA matan un proceso que no lanzaron).

### 7.4 Manuales

**Con PDF (sin Office) — ya posibles en esta máquina:**
- **PA-1**: con un PDF REAL de tu iglesia (que no entra al repositorio): importa; revisa que las diapositivas se ven como el original (fuentes, imágenes, transparencias, degradados). Es la prueba de fidelidad de `Windows.Data.Pdf` que ningún test automático puede darte (riesgo R1).
- **PA-2**: un PDF vertical y uno 4:3: ¿el aviso de proporción sale?, ¿las franjas son aceptables en el proyector?
- **PA-3**: un PDF de 150–300 páginas de fotos: tiempo de conversión, disco ocupado, memoria durante y después, y que el video de fondo y la proyección no se entrecortan mientras convierte (**PR-C**).
- **PA-4**: PDF dañado (corta uno con un editor de texto/hex), PDF vacío, un archivo cualquiera renombrado a `.pdf`: mensajes claros y nada se rompe.
- **PA-5**: PDF protegido con contraseña: el mensaje pide quitar la protección.
- **PA-6**: importar desde un USB y retirarlo a mitad de la copia; con disco casi lleno (otra unidad pequeña como `OAK_DATA_DIR`).
- **PA-7**: reimportar el mismo PDF («ya está»), una versión nueva con otro nombre y con el mismo («actualizar» frente a «nueva»), y comprobar que la lista conserva el elemento.
- **PA-8**: restaurar una base anterior con `--restore-backup` y abrir la aplicación: las imágenes van a la cuarentena y el panel lo avisa; reimportar las recupera. Borrar `media\files\…` a mano y «Verificar biblioteca»: «Faltan N diapositivas» y la lista no se rompe.
- **PA-9**: con el proyector físico (**no verificado**): nitidez del texto fino a 1080p y a 720p, franjas de un 4:3, pase de diapositivas con un control remoto de presentador (Av Pág / Re Pág) con el foco en el panel, y el pase durante un fondo animado y con una alerta activa.
- **PA-10**: panel y salida en monitores con distinta escala (125 % y 100 %): una imagen no cambia con la escala; comprobar que el pase sigue fluido.

**Con PowerPoint real (necesitan que esté instalado; este equipo tiene la clase registrada, el instalado real y su versión NO se comprobaron):**
- **PP-1**: importar un `.pptx` 16:9 y uno 4:3 que el propio script `tools\presentation-pptx-fixture.ps1` GENERA con PowerPoint (texto inventado, formas, una imagen sintética, una diapositiva oculta, una con animación, una con video incrustado): las imágenes salen, las ocultas se omiten con aviso, las animaciones y el video no importan.
- **PP-2**: **no aparece ninguna ventana de PowerPoint** (ni un destello) durante la conversión; al terminar no queda `POWERPNT` en el Administrador de tareas.
- **PP-3**: macros: un `.pptm` se rechaza; un archivo con macros renombrado a `.pptx` (si PowerPoint lo abre) NO ejecuta nada (macros forzadas a desactivadas); un archivo descargado de internet (zona marcada) y uno bloqueado por el Centro de confianza: o se importa o falla con mensaje, nunca se cuelga.
- **PP-4 (la crítica)**: **con PowerPoint ya abierto y con un documento del operador abierto**, importar un `.pptx`: debe rechazarse con `powerPointBusy` SIN cerrar ni tocar el documento abierto, y **sin matar su proceso**.
- **PP-5**: PowerPoint colgado: provocar un diálogo (p. ej. un `.pptx` dañado que pida «reparar») o cerrar el proceso con el depurador: a los 60 s la aplicación mata SOLO el `POWERPNT` que ella arrancó, informa `convertStalled` y sigue viva. Matar la aplicación a mitad y volver a abrirla: el `POWERPNT` huérfano propio se cierra, el ajeno no.
- **PP-6**: un `.pptx` con contraseña y uno dañado: mensaje claro con la salida del PDF. Una máquina SIN PowerPoint (otro equipo, o una máquina virtual): el mensaje pide el PDF, y todo lo demás funciona.
- **PP-7**: 150 diapositivas: duración y que se puede cancelar a mitad (se cierra el PowerPoint propio).
- **PP-8**: comparar las fuentes del `.pptx` en este equipo con el PDF exportado desde el mismo PowerPoint (riesgo R5).

---

## 8. Riesgos y preguntas abiertas

### Riesgos

- **R1. Fidelidad de `Windows.Data.Pdf`.** Renderiza el contenido de página con el motor de Windows: puede no pintar bien algunos PDF muy complejos (transparencias avanzadas, ciertos formatos de imagen, fuentes raras), no pinta campos de formulario ni algunas anotaciones. No hay forma de probarlo sin PDF reales: por eso PA-1 es la prueba más importante y el panel muestra las miniaturas ANTES de dar por buena la importación («Revisa que se vean bien»). Alternativa si fallara en un caso: «imprimir a PDF desde la aplicación original» (PDF «plano»).
- **R2. `TargetFramework` y el proyecto hijo.** La API es WinRT y la aplicación es `net10.0`. La propuesta (hijo aparte) evita cambiar nada del resto, pero la mecánica de construir, copiar y publicar el hijo hay que **verificarla** (S1) antes de comprometerse; si no sirviera, la alternativa es subir el `TargetFramework` de `App` a `net10.0-windows10.0.19041.0` y de los tests con él (cambio grande que habría que valorar).
- **R3. Un hijo más es una pieza más que puede fallar.** Lo contiene: un proceso aparte con Job y tiempos límite; ninguna ruta en vivo lo necesita. Si el ejecutable del hijo falta (instalación dañada), `presentation.getCapabilities` dice `pdf: false` y la pestaña explica el motivo; el resto de la aplicación funciona.
- **R4. PowerPoint por COM** (la ruta más frágil): instancia ajena abierta (reglas de 1.5), diálogos modales, activación de Office, Centro de confianza, vistas protegidas, versiones distintas (los nombres de las propiedades de COM de enlace tardío deben comprobarse con una instalación real: S3), un `POWERPNT` que sobrevive. Todo está acotado por: otro proceso, tiempo límite, matar solo lo propio y nunca depender de ello. **Es lo que más se parece a un riesgo para el operador: la regla es «si hay duda, no tocar PowerPoint y pedir el PDF».**
- **R5. Fuentes**: un `.pptx` exportado en un equipo sin las fuentes originales sale con otra tipografía; el PDF las incrusta. La ayuda recomienda el PDF como camino principal.
- **R6. Memoria y disco**: 300 diapositivas PNG pueden pasar de 300 MB; la calidad «Alta» cuadruplica. Con reutilización por SHA-256 y el límite de 300 páginas se acota, y en la salida se acota la precarga (4 imágenes; 1 en «Alta»). Medir (PA-3, PR-C).
- **R7. La guarda de orden de contenido toca la ruta en vivo.** Cambio pequeño y probado (7.1), pero es el único punto donde este módulo modifica algo que funciona hoy. Si se prefiere no tocarlo, la alternativa es que `presentation.show` también vaya por el carril en vivo con una caché precalculada (más complejo de mantener fresca): decisión del usuario (pregunta 10).
- **R8. La migración reconstruye `Presentations` con triggers de `PlaylistItems` que la nombran.** SQLite revalida triggers al renombrar; la propuesta los suelta y recrea con texto idéntico al de la 14. Hay que probarlo en una base v14 real (S4); si algo sale mal el runner revierte y la base queda en la versión 14.
- **R9. Fuga del contenido de una presentación.** Las diapositivas pueden contener letras de canciones o datos personales (avisos, listas de oración). Viven solo en la carpeta de datos; los registros y los eventos llevan ids y conteos; **el respaldo de `media\` es del operador** (`CLAUDE.md` lo documentará).
- **R10. Dos importaciones simultáneas con la de medios** se serializan por `storage.Gate`: una importación larga de una presentación (minutos) bloquea importar un video durante ese tiempo y la verificación de la biblioteca (aviso `importBusy`). Aceptable; se dice en la interfaz.
- **R11. No se conserva el original**: no se puede re-renderizar a mayor calidad ni tras corregir un defecto del convertidor sin volver a importarlo. Si el operador pierde el original y `media\`, pierde la presentación. (Pregunta 4.)
- **R12. Control remoto de presentador**: solo funciona con el foco en el panel (envía teclas). Un atajo global para pasar diapositivas se descarta: ocupar teclas globales (Av Pág) rompería otras aplicaciones y no está pedido.

### Spikes obligatorios antes de escribir código (etapa 0; ninguno entra al repositorio salvo su informe)

- **S1**: proyecto hijo `net10.0-windows10.0.19041.0` en la solución: ¿`dotnet build`, `dotnet run --project backend/src/OakProyektor.App`, `dotnet test` y publicar lo copian y siguen verdes? ¿afecta a `CheckFrontendBuild` o a los pins de Photino? ¿se puede referenciar `Core` (`net10.0`) desde él?
- **S2**: con un PDF GENERADO por código: tiempo y memoria de `Windows.Data.Pdf` por página a 1920×1080 y 3840×2160, tamaño de PNG frente a JPEG, opciones reales de `PdfPageRenderOptions` (codificador, calidad), manejo de `IsPasswordProtected`, rotación y `CropBox`, liberación de memoria entre páginas, comportamiento con un PDF truncado y con 300 páginas; ¿hace falta STA? ¿arranca desde un proceso sin ventana?
- **S3**: con PowerPoint real (el operador confirma la versión): `AutomationSecurity`, `Presentations.Open(WithWindow:=False)`, ausencia de ventana, `Slide.Export` (tamaños y proporciones), diapositivas ocultas, comportamiento si ya hay una instancia abierta, `Application.HWND` → PID, cierre limpio y `Quit`; comportamiento con una vista protegida y con un archivo de internet.
- **S4**: la migración 14→15 sobre una base v14 con triggers (¿falla el `RENAME`?, ¿hace falta soltar y recrear los triggers?).
- **S5**: salida: decodificar y mostrar una imagen 1920×1080 y una 3840×2160 con `img.decode()` en el WebView2 de la salida: tiempo, memoria, que el crossfade no suelta fotogramas y que `src=''` libera la memoria (como se midió con el motor de fondo).

### Preguntas abiertas para ti

1. **¿Apruebas el proceso hijo para AMBAS rutas** (D1)? Es más trabajo y una pieza más, pero un PDF roto no puede tumbar la aplicación en un culto.
2. **Aspecto 4:3**: ¿solo `contain` con franjas negras (propuesto) o también «rellenar recortando» como opción por presentación?
3. **Calidad**: ¿basta «Estándar» (1920×1080) por omisión con «Alta» (4K) opcional? ¿cuál es la resolución real del proyector de la iglesia?
4. **¿Se conserva el archivo original** (copia en `media\originals\`, con su coste de disco y de privacidad) para poder re-renderizar y como respaldo? Mi propuesta: no (D7).
5. **Diapositivas ocultas de PowerPoint**: ¿se omiten (propuesto, con aviso) o se importan?
6. **PDF con contraseña**: ¿basta pedir al operador que la quite o quieres un campo de contraseña en la importación? (Propuesto: no en la v1.)
7. **Fondo animado debajo de una diapositiva**: ¿lo dejamos corriendo (propuesto, coste de CPU/GPU invisible) o reutilizamos «pausar el fondo» para pausarlo mientras la diapositiva lo cubre?
8. **Activar una presentación**: ¿siempre en la diapositiva 1 (propuesto) o recordando la última que se mostró en esa lista?
9. **Clic en una miniatura**: ¿proyecta de inmediato (propuesto, como la Biblia) o hace falta un doble clic para no equivocarse con el ratón en vivo?
10. **Carril de `presentation.show`**: ¿aceptas la guarda de orden de contenido (propuesto, R7) o prefieres que NO se toque la ruta en vivo existente y que `show` use una caché precalculada?
11. **Límites** (250 MiB y 300 páginas, 15 min de conversión): ¿se ajustan a lo que usa la iglesia (cuántas diapositivas y de cuántos MB suelen ser)?
12. **PowerPoint**: ¿qué versión tienen en la iglesia y se usaría la ruta `.pptx`, o con el PDF basta? Si basta, la etapa 6 puede posponerse y el módulo entrega valor sin ninguna COM.
13. **Nombre del elemento en la lista**: ya existe `PRESENTATION` en la base; en la interfaz propongo «Presentación».

---

## 9. Plan de implementación por etapas (commits pequeños; cada etapa deja el árbol verde y se compila y prueba antes de seguir)

**Etapa 0 — Spikes S1–S5** (sin código en el repositorio; un informe corto con medidas en este documento). Se decide con los resultados si el hijo es viable (R2) y los parámetros (PNG/JPEG, tiempos).

**Etapa 1 — Datos (sin interfaz).**
1. Migración 15 + hash en `MigrationHashTests` + test de migración 14→15 con base real (S4). *Commit.*
2. Modelo y repositorio de presentaciones (`Core`/`Data`): alta transaccional con reutilización por SHA-256, lectura, renombrar, borrar con recolección, `Source` en `MediaItems` y su filtro en `media.list`/`get`/`rename`/`move`/`delete`. Pruebas, incluida «Verificar biblioteca» y «restaurar una base anterior». *Commit.*

**Etapa 2 — Conversión (el hijo).**
3. Proyecto `OakProyektor.RenderWorker` (solo `--pdf`), contrato de líneas, planificador de tamaños y escritor de PDF sintético en los tests; pruebas con el hijo real. *Commit.*
4. `PresentationImportService` con hijo falso (`IRenderWorker`): validador de fuente, copia con SHA-256 extraída de `MediaImportService`, espacio, progreso, cancelación, vigilancia, Job/matar, reimportación, alta. Pruebas del 7.1. *Commit.*
5. Handlers e IPC v20 (queries `presentation.list/get/getCapabilities`, `import`, `cancelImport`, `rename`, `delete`, eventos), carriles, contratos, huella v20, ajustes `presentations`. *Commit.*

**Etapa 3 — Mostrar.**
6. `Slide.image`, `ContentValidator`, `OutputState.schemaVersion = 5`, `ContentOrderGuard`, `presentation.show`/`goto` con la sesión y `output.reportContentFailure`/`contentFailed`. Pruebas de C#. *Commit.*
7. Salida: `ContentSlot` con imagen, decodificación antes del fundido, precarga y liberación, Freeze, `reportContentFailure`. Pruebas de JS. *Commit.*

**Etapa 4 — Panel.**
8. Pestaña «Presentaciones» (importar con progreso y cancelar, decisión de reimportación, tira de miniaturas virtualizada, renombrar, borrar, avisos de proporción y de diapositivas faltantes). Pruebas de JS. *Commit.*
9. Elemento `PRESENTATION` en las listas: añadir (modo EDITAR), activo derivado del `origin`, navegación y atajos, insignia derivada, faltantes, `onItemEnd`. Pruebas. *Commit.*

**Etapa 5 — Pruebas reales y documentación.**
10. `tools\presentation-test.ps1`, ampliación de `media-soak-test.ps1` y de `i8-frozen-panel-test.ps1`; ejecutar y medir PR-C. *Commit.*
11. `docs/REF_PRESENTACIONES.md` con el detalle, resumen y reglas clave en `CLAUDE.md` (protocolo v20, respaldos de `media\`, regla de «nunca matar un `POWERPNT` ajeno»); estado de este documento. *Commit.*

**Etapa 6 — Ruta PowerPoint (opcional, se puede posponer; pregunta 12).**
12. `--pptx` en el hijo, detección sin lanzar, reglas de 1.5, supervisor con PID propio y marca para el siguiente arranque, pruebas con PowerPoint falso y los scripts `tools\presentation-pptx-fixture.ps1` y las pruebas PP-1 a PP-8 (manuales con PowerPoint real). *Commit.*

Cada etapa se informa por separado con **qué se verificó** y **qué NO se pudo verificar** (proyector, PowerPoint real, PDF reales de la iglesia). La única ruta existente que se modifica es el contenido en vivo (guarda de orden, etapa 3); el resto es código nuevo detrás de mensajes nuevos.

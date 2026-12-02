# Referencia: Presentaciones (protocolo v20, migración 15)

Resumen operativo. El diseño, los spikes, los riesgos (R1–R12) y las decisiones están en `docs/DISENO_PRESENTACIONES.md` (§9 = etapas; **la lista de pruebas manuales pendientes está en §7.5 y en «Pruebas manuales pendientes» al final de ese documento**). Léelo antes de tocar `Core/Presentations`, `Data/Presentations`, `OakProyektor.RenderWorker`, `output/slideImages.ts`, `ContentLayer` o `frontend/src/control/presentations/`.

## Qué hace

Importa `.pdf`, `.ppt` y `.pptx`, convierte CADA diapositiva a una IMAGEN (lado largo 1920 px por omisión, mínimo 960; la proporción es la de la diapositiva: nunca se recorta ni se estira, un 4:3 sale con franjas negras) y la proyecta como contenido de la capa 2. La salida sigue «tonta»: recibe una URL `file:///` validada y la pinta. **No hay estado de negocio en el panel**: qué presentación y qué diapositiva están en vivo se DERIVA de `SlideImage.presentationId/index` del estado que confirma el backend.

- **Dos rutas de conversión**, ambas en un proceso hijo (`OakProyektor.RenderWorker`, copiado a `worker\`; Job de Windows con `KILL_ON_JOB_CLOSE` y 2 GiB): PDF por `Windows.Data.Pdf` (sin Office) y PowerPoint por COM (la más fiel, la más frágil). Si el hijo falta, `presentation.getCapabilities` dice `pdf: false` y el resto de la aplicación funciona igual.
- **Biblioteca**: la imagen de cada diapositiva y el ORIGINAL se guardan en `<datos>\media` (nombre = SHA-256, reutilizados entre presentaciones). El original sale como `MediaItemKind.Document` y las diapositivas quedan ocultas en la biblioteca de medios (`media.managedByPresentation`: no se pueden renombrar, mover ni borrar desde allí). Borrar una presentación no borra una imagen que también está importada en la biblioteca, y borrar esa imagen se rechaza (`media.inUse`) mientras una diapositiva la use.
- **Listas de culto**: elemento `PRESENTATION` (modo EDITAR: alta; EN VIVO: tira de miniaturas, activar con Enter proyecta la diapositiva 1, → avanza, al final «FIN» o el siguiente según `onItemEnd`). Borrar la presentación deja el elemento «Falta» (se salta con aviso, nunca se pierde).
- **Mostrar**: `presentation.show` (carril lento: abre la sesión) y `presentation.goto` (carril en vivo, solo memoria; sin sesión responde `presentation.notLoaded` y el panel manda un `show` una sola vez). La sesión (`PresentationSessionStore`) se invalida al renombrar, borrar, importar/actualizar/volver a convertir y «Verificar biblioteca».

## Límites y tiempos

| Qué | Valor |
|---|---|
| Archivo de origen | ≤ 100 MiB; extensiones `.pdf .ppt .pptx` (`.pptm .pps .ppsx .potx .odp` se rechazan con el mensaje del PDF) |
| Diapositivas | ≤ 100 por presentación (las ocultas se omiten y se avisa) |
| Lado largo | 1920 px por omisión (`longSidePx`, mínimo 960); un PNG de más de 3 MiB se recodifica a JPEG |
| Tiempos de la conversión | PowerPoint: 45 s sin avance al arrancar, 20 s por diapositiva, total 60 s + 5 s × diapositivas (tope 10 min). PDF: 20 s / 20 s, 30 s + 3 s × diapositivas (tope 5 min). Provisionales: medidos en un equipo de 12 hilos con SSD, con margen de 10–20 veces |
| Precarga en la salida | la actual, la que sale y las vecinas, dentro de ≈ 96 MiB; decodificación con tope de 3 s; lo demás se libera de verdad (`src` vacío) |
| Fundido | 200 ms por omisión (`transitionMs`; 0 = corte) |
| Medido (PR-C, 2026-12-01) | PDF sintético de 20 páginas importado en 1,4–2,7 s; ver «Medidas» |

## Reglas que no se negocian

1. **PowerPoint abierto = rechazo.** Si hay un `POWERPNT` que la aplicación no lanzó, la importación `.pptx/.ppt` falla con `presentation.powerPointBusy` («PowerPoint está abierto. Cierra PowerPoint (guarda tus cambios) y vuelve a importar.»). **Nunca se cierra ni se mata un `POWERPNT` ajeno**; solo se termina el PROPIO, identificado por PID + hora de inicio (incluido el huérfano de una ejecución anterior). Las pruebas con PowerPoint real (`OAK_TEST_POWERPOINT=1`) y los scripts de `tools\` no empiezan si hay un `POWERPNT` abierto.
2. PowerPoint se abre sin ventana, de solo lectura y con macros desactivadas; con contraseña, reparación o activación pendiente se cancela con `presentation.powerPointNeedsAttention` y el mensaje pide el PDF. Todos los mensajes de PowerPoint terminan con «Exporta la presentación a PDF… e impórtala».
3. **Una importación es transaccional**: si falla o se cancela no queda nada a medias (ni filas ni archivos). Una a la vez (`presentation.busy`); se serializa con la biblioteca de medios.
4. **Nada de contenido del operador en logs, eventos ni errores**: solo ids y conteos (R9). El título y la ruta no salen del panel y la base.
5. La proyección nunca escribe en la BD. `presentation.show/goto` no cambian el modo maestro (con Negro la diapositiva no se «destapa»).
6. **Orden de contenido** (`ContentOrderGuard`): todo cambio de contenido lleva su número de llegada y solo se aplica el más alto; así una ráfaga de `goto` o una carrera con `output.showContent` no deja una diapositiva vieja en pantalla. No lo quites: hay pruebas con mutación.
7. En la salida, una diapositiva se pinta SOLO cuando su imagen ya está decodificada; si no carga o tarda más de 3 s se queda lo anterior y la salida manda `output.reportContentFailure` (el panel avisa «diapositiva fallida»).
8. **Respaldos: el respaldo diario NO incluye `media\`**, donde viven las imágenes y los originales. Cópiala a mano con la aplicación cerrada. Con `--restore-backup`, los archivos que la base restaurada no conoce van a la cuarentena y el panel lo avisa; «Verificar biblioteca» refleja las diapositivas que faltan y «Volver a convertir» (desde el original conservado) las recupera.

## Mensajes (protocolo v20)

Queries: `presentation.list` (`query`, ≤ 500), `presentation.get` (diapositivas y `usedInLists`), `presentation.getCapabilities` (no lanza PowerPoint). Comandos: `presentation.import` (vuelve al instante; resultado por evento), `rerender`, `rename`, `delete` (los tres con `expectedRevision` → `presentation.conflict`), `cancelImport` (carril Priority), `show` (lento), `goto` (vivo), `pickFile` (diálogo nativo de archivos de Photino, sin retener el carril; el resultado llega como `presentation.filePicked`, `path` nulo = canceló). Eventos: `importProgress` (`phase`, `done/total`), `importFinished` (`ok`, `errorCode`, `decision`, `alreadyImported`, `warnings`), `changed` (`created|updated|renamed|deleted`, `count` = elementos de listas que quedaron «faltantes»). La salida manda `output.reportContentFailure` y el panel recibe `output.contentFailed`. `Slide.image` = `SlideImage` (`url`, `presentationId`, `index`, precarga); `OutputState.schemaVersion` = 5.

Errores esperados (`presentation.*`, `PresentationErrorCodes`): `notFound`, `conflict`, `busy`, `invalidRequest`, `duplicateSource`, `notLoaded`, `slideMissing`, `sourceInvalid`, `notPdf`, `tooLarge`, `tooManyPages`, `passwordProtected`, `corrupt`, `pageFailed`, `powerPointMissing`, `powerPointBusy`, `powerPointNeedsAttention`, `powerPointFailed`, `convertStalled`, `convertTimeout`, `workerCrashed`, `workerUnavailable`, `needsDecision`, `originalMissing`, `emptyPresentation`, `alreadyImported`, `importFailed`. El texto en español de cada uno es `PresentationMessages.For` (nunca cita nombres ni rutas). **Decisión de reimportación**: un archivo con otro contenido y título parecido responde `needsDecision` SIN importar nada y el panel ofrece «Actualizar» (conserva el Id y los elementos de listas) o «Crear nueva»; el mismo contenido da `alreadyImported` (no es un fallo).

## Atajos (mapa único `control/shortcuts.ts`; lógica en `control/presentations/clicker.ts` y `model.ts`)

**Control remoto (clicker)**: Av Pág / → = siguiente; Re Pág / ← = anterior; Inicio / Fin = primera / última diapositiva (Intro no se usa). Valen desde CUALQUIER pestaña mientras la presentación SE VE (EN VIVO). Se escuchan en la fase de captura y se detiene la pulsación para que la pestaña abierta no la atienda también. Con Ctrl, Alt o Mayús no se interpreta nada (Ctrl+→ sigue siendo «elemento siguiente» de la lista), ni con el foco en un cuadro de texto. Con Texto limpio, Negro, Logo o la salida en pausa (o cerrada) las teclas vuelven a ser de cada pestaña. Choca a propósito con → / Av Pág de la Biblia, Canciones y Lista: mientras hay una presentación visible, mandan ellas. **Solo funcionan con el foco en el panel** (R11: no hay atajo global para pasar diapositivas). **Esc** quita lo proyectado (`output.clearContent`). Los globales (Ctrl+Alt+Shift+M/B/C/L/R/A/S) no cambian.

**Origen de cada diapositiva**: el backend rechaza `show`/`goto` cuyo origen no sea `presentation` con la MISMA posición que la diapositiva pedida (protege de orígenes cruzados; no se relaja). Por eso `request()` del controlador del panel fija `origin.position = index` en un único punto: el clicker y Inicio/Fin parten del origen de la diapositiva ANTERIOR (el ancla) y mandaban su posición vieja (bug de la prueba de escritorio del 2026-12-02: solo fallaba con una presentación proyectada desde una LISTA, no desde la pestaña, donde el origen es nulo). El backend falso de las pruebas de JS aplica la misma regla.

Ráfagas: el último pedido gana (envío agrupado cada 60 ms; un `show` en vuelo no manda `goto` hasta su eco; un `show` sin eco no se repite solo).

## Protecciones de la interfaz

- «Elegir archivo…» (diálogo nativo) o pegar la ruta completa. **Arrastrar un archivo al panel NO funciona** (la página no recibe la ruta real): se impide que el navegador lo abra (reemplazaría el panel) y se explica cómo importarlo.
- Borrar avisa de las listas donde está la presentación y de cuántos elementos quedarán «Falta». Avisos visibles: diapositivas ocultas omitidas, páginas en gris (`pagesReplaced`), proporción mezclada (`mixedAspect`), diapositiva fallida en la salida.
- Importar y Cancelar tienen avance por diapositiva; cancelar deja limpio y termina el hijo y su `POWERPNT` propio.

## Pruebas

- C#: `Presentations/*` (reglas, migración 15 sobre una base v14 con datos de todos los módulos, repositorio, supervisor, servicio de importación, `ContentOrderGuard` con mutaciones, listas, IPC). Conversor real con PDF sintéticos. **PowerPoint real**: `$env:OAK_TEST_POWERPOINT = "1"; dotnet test backend\tests\OakProyektor.Tests --filter RenderWorkerPowerPointTests` con PowerPoint CERRADO (se omiten si no).
- JS: `npm test` (`presentations-*`, `slide-images`, `content-layer`, lista EN VIVO y EDITAR, clicker).
- **App real (Debug, ventana normal, datos temporales, PDF generado, sin PowerPoint)**: `powershell -File tools\presentation-test.ps1 [-Navigations 300] [-Pages 20] [-StepMs 60] [-TransitionMs 0|200] [-SkipDialog] [-KeepData]`. Comprueba el arranque con la pestaña «Presentaciones», que el diálogo de archivos se abre y se cancela (lo cierra por Win32 y solo en el proceso que lanzó), la importación por IPC, la proyección real y las N navegaciones midiendo memoria del navegador de la salida, nodos, `<img>`, montón de JS y latencia.

**Lista con navegación en la app real** (`tools\presentation-test.ps1`): crea una lista con la presentación, activa con Enter y navega con teclas de confianza (flechas, Av Pág/Re Pág, Inicio/Fin) y con clics en la tira; registra solo ids y números de cada `show`/`goto` del panel (se envuelve `window.external.sendMessage`), lo compara con lo que el backend exige (tipo `presentation` y posición = índice) y cuenta los `command.failed` de `presentation.*`. `-SkipPrc` la ejecuta sola. **El script falla si `frontend\dist` es más viejo que las fuentes o si `wwwroot` de la app no tiene el panel actual**: el 2026-12-02 la app real seguía mostrando un error ya corregido porque nadie reconstruyó `dist` (en Debug `CheckFrontendBuild` solo AVISA). Orden: `npm run build` en `frontend/` y DESPUÉS `dotnet build` (las páginas llevan nombres con huella, así que WebView2 no puede servir un panel viejo si `wwwroot` es nuevo).

### Medidas (PR-C, 2026-12-01, Windows 11, WebView2 de Photino, salida en ventana de 754×395, PDF sintético de 20 páginas 1920×1080)

| | 300 navegaciones, corte | 300, fundido 200 ms | 1500, fundido 200 ms |
|---|---|---|---|
| Renderizador de la salida | 26,5 → 30,2 MB | 29 → 32,5 MB | 28,2 → 35,6 MB (+7,4) |
| Nodos del DOM / `<img>` vivas / montón de JS | 22 / 1 / 9,5 MB constantes | igual | igual |
| Proceso GPU | 496–600 MB, sin tendencia | 365–629 MB | **228–640 MB en dientes de sierra**, vuelve a bajar (349, 438), sin subida sostenida |
| Latencia pedir → primer cambio en la salida | mediana 3 ms, máx. 5 | mediana 4 ms, máx. 11 | — |

Lectura honesta: nodos, imágenes y montón de JS no crecen; el renderizador deriva ≈ +7 MB en 1500 navegaciones (no concluyente: haría falta una hora); **la memoria de la GPU oscila en una banda de ≈ 400 MB sin crecer de forma sostenida**, pero es un medidor ruidoso y no sustituye la prueba de resistencia larga con fotos reales. La latencia es hasta el primer cambio de DOM (no hasta el último fotograma del fundido). No se midió con el video de fondo animado debajo ni con fotos reales (PA-1, PA-3).

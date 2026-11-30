# Spikes del módulo de presentaciones (S1–S5)

Código de **medición**, no de producto: no forma parte de la solución, no toca la aplicación, su base de datos ni su carpeta de datos, y solo usa material **sintético** generado por código (ningún documento ni imagen de terceros). Resultados y conclusiones: `docs/DISENO_PRESENTACIONES.md` («Resultados de los spikes»).

| Carpeta | Qué es |
|---|---|
| `SpikeRender/` | Proyecto `net10.0-windows10.0.19041.0` (fuera de la solución). **S2**: genera PDF sintéticos (`pdf-gen`, escritor mínimo de PDF con texto inventado e imágenes JPEG generadas, también cifrado, truncado, rotado, `MediaBox` enorme) y los renderiza con `Windows.Data.Pdf` (`pdf-suite`, `pdf-edge`, `pdf-render`). **S3**: genera presentaciones con PowerPoint por COM (`pp-gen`: `.pptx` 16:9 y 4:3, `.ppt`, con contraseña, con diapositiva oculta, 100 diapositivas), prototipo del trabajo del hijo (`pp-export`: COM de enlace tardío, solo lectura, sin ventanas, macros desactivadas, vigilante de ventanas, PID de la instancia propia) y de su supervisor (`pp-supervised`: tiempo sin progreso, muerte del árbol, muerte del `POWERPNT` propio por PID + hora de inicio, Job con `KILL_ON_JOB_CLOSE`) y `pp-sweep` (barrido de un `POWERPNT` huérfano en el siguiente arranque). |
| `migracion/` | **S4**: borrador de la migración 15 (`0015_Presentations.borrador.sql`) y la prueba que lo valida con el `MigrationRunner` real sobre una base v14 (`PresentationMigrationSpikeTests.cs.txt`; se copia a `backend/tests/.../Playlists/` con extensión `.cs` para ejecutarla). Demuestra que hay que soltar y recrear los triggers de `PlaylistItems`. |
| `s5/` | **S5**: `run-s5.ps1` + `s5.html` + `s5.mjs` miden decodificar y mostrar imágenes de diapositivas en el Chromium de WebView2 (Edge headless con perfil temporal). |

**S1** (el proyecto hijo dentro de la solución) se hizo en un `git worktree` temporal, ya borrado: la receta está en el documento (referencia de proyecto con `ReferenceOutputAssembly="false"` y `SkipGetTargetFrameworkProperties="true"`, más dos destinos de MSBuild que copian el hijo a `worker\` en `build` y en `publish`).

## Seguridad al ejecutar

- Los comandos `pp-*` **se niegan a empezar si ya hay un `POWERPNT` abierto** (salvo los escenarios que arrancan su propia instancia de prueba y la cierran por PID). Nunca cierran ni matan un PowerPoint que no hayan arrancado ellos.
- `pp-gen` y `pp-export` arrancan una instancia propia, sin ventana, y la cierran con `Quit()` y, si no sale en 8 s, por PID.
- Con una instancia ajena abierta, `Quit()` la cerraría (comprobado en una instancia propia de prueba).

```
dotnet build tools\spikes\presentaciones\SpikeRender -c Release
SpikeRender.exe pdf-gen <dir> ; pdf-suite <dir> ; pdf-edge <dir>
SpikeRender.exe pp-gen <dir> ; pp-export <archivo> <salida> [--long 1920] ; pp-supervised <archivo> <salida> --timeout 25 [--job] [--kill-on-window]
powershell -File tools\spikes\presentaciones\s5\run-s5.ps1 -S2Dir <dir de pdf-suite> -S3Dir <dir de pp-gen/pp-export>
```

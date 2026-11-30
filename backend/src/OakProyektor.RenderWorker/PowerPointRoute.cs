using System.Diagnostics;
using System.Runtime.InteropServices;
using OakProyektor.Core.Presentations;

namespace OakProyektor.RenderWorker;

/// <summary>
/// Ruta de PowerPoint por COM (la principal: <c>.ppt</c> y <c>.pptx</c>), de enlace TARDÍO (sin ensamblados interop: no depende de la versión de Office). Reglas, todas comprobadas en los spikes S3 con Office 2019:
/// <list type="number">
/// <item>Si ya hay un <c>POWERPNT</c> en ejecución se NIEGA antes de crear nada (COM se engancharía a la instancia del operador y <c>Quit()</c> la cerraría con sus documentos).</item>
/// <item>Solo lectura, sin ventana y con macros desactivadas: <c>AutomationSecurity = 3</c> (se lee de vuelta; si no vale 3 no se sigue), <c>Open(ReadOnly, Untitled, WithWindow: false)</c> (abre una copia sin título: el original ni se modifica ni se bloquea).</item>
/// <item><b>Vigilante de ventanas</b>: si la instancia propia muestra CUALQUIER ventana (contraseña, reparación, activación) se mata esa instancia al instante y se informa «necesita atención».</item>
/// <item>Las diapositivas ocultas se omiten con aviso; se exporta una a una (<c>Slide.Export</c>) con el lado largo pedido; un PNG de más del límite pasa a JPEG.</item>
/// <item>Cierre: <c>Close</c>, <c>Quit</c> (solo la instancia propia), espera a que salga (≈ 2,5 s) y, a los 8 s, se mata por PID + hora de inicio.</item>
/// </list>
/// La aplicación supervisa ADEMÁS desde fuera (tiempo límite, Job, barrido de huérfanos): este proceso puede estar colgado dentro de una llamada COM.
/// </summary>
internal static class PowerPointRoute
{
    private static int _ownPid;
    private static long _ownTicks;
    private static volatile bool _needsAttention;

    public static int Run(Options o)
    {
        var result = Program.ExitError;
        var thread = new Thread(() => result = RunOnSta(o)) { Name = "powerpoint-sta" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    private static int RunOnSta(Options o)
    {
        if (Process.GetProcessesByName("POWERPNT").Length > 0)
        {
            Program.Emit(new WorkerEvent("error", Code: ConversionErrorCodes.PowerPointBusy));
            return Program.ExitError;
        }
        var type = Type.GetTypeFromProgID("PowerPoint.Application");
        if (type is null) { Program.Emit(new WorkerEvent("error", Code: ConversionErrorCodes.PowerPointMissing)); return Program.ExitError; }

        dynamic? app = null, pres = null;
        var stopWatch = false;
        Thread? watcher = null;
        try
        {
            app = Activator.CreateInstance(type)!;
            for (var i = 0; i < 50 && _ownPid == 0; i++)   // el PID: el POWERPNT nuevo (Application.HWND no se pudo leer con enlace tardío: spike S3)
            {
                _ownPid = Process.GetProcessesByName("POWERPNT").Select(p => p.Id).FirstOrDefault();
                if (_ownPid == 0) Thread.Sleep(40);
            }
            if (_ownPid != 0) try { _ownTicks = Process.GetProcessById(_ownPid).StartTime.ToUniversalTime().Ticks; } catch (Exception) { _ownPid = 0; }
            string version = "?", build = "?";
            try { version = Convert.ToString(app.Version) ?? "?"; build = Convert.ToString(app.Build) ?? "?"; } catch (Exception) { /* solo informativo */ }
            Program.Emit(new WorkerEvent("powerpoint", Pid: _ownPid, StartTicks: _ownTicks, StartedByUs: _ownPid != 0, Version: version, Build: build));

            watcher = new Thread(() => WatchWindows(() => stopWatch)) { IsBackground = true, Name = "window-watch" };
            watcher.Start();

            app.DisplayAlerts = 1;                                  // ppAlertsNone
            app.AutomationSecurity = 3;                             // msoAutomationSecurityForceDisable: ningún macro se ejecuta
            if ((int)app.AutomationSecurity != 3) throw new InvalidOperationException("No se pudo desactivar los macros.");
            pres = app.Presentations.Open(o.Input, -1, -1, 0);      // ReadOnly, Untitled, WithWindow = false
            double widthPt = pres.PageSetup.SlideWidth, heightPt = pres.PageSetup.SlideHeight;
            int count = pres.Slides.Count, hidden = 0;
            var visible = new List<int>();
            for (var i = 1; i <= count; i++)
            {
                dynamic s = pres.Slides.Item(i);
                try { if ((int)s.SlideShowTransition.Hidden == -1) hidden++; else visible.Add(i); } finally { Release(s); }
            }
            if (hidden > 0) Program.Emit(new WorkerEvent("warning", Code: "hiddenSkipped", Count: hidden));
            if (visible.Count == 0) { Program.Emit(new WorkerEvent("error", Code: ConversionErrorCodes.EmptyPresentation)); return Program.ExitError; }
            if (visible.Count > o.MaxSlides) { Program.Emit(new WorkerEvent("error", Code: ConversionErrorCodes.TooManyPages, Count: visible.Count)); return Program.ExitError; }
            Program.Emit(new WorkerEvent("pages", Total: visible.Count));

            var (w, h) = SlideImagePlanner.Plan(widthPt, heightPt, o.LongSide);
            for (var n = 0; n < visible.Count; n++)
            {
                var name = (n + 1).ToString("D3");
                var png = Path.Combine(o.OutDir, name + ".png");
                var thumb = Path.Combine(o.OutDir, name + ".thumb.jpg");
                dynamic s = pres.Slides.Item(visible[n]);
                try { s.Export(png, "PNG", w, h); } finally { Release(s); }
                var final = ImageTools.RecodeIfLargeAsync(png, o.JpegOverBytes).GetAwaiter().GetResult();
                ImageTools.MakeThumbnailAsync(final, thumb).GetAwaiter().GetResult();
                Program.Emit(new WorkerEvent("slide", Index: n, File: Path.GetFileName(final), Thumb: Path.GetFileName(thumb), Width: w, Height: h, Bytes: new FileInfo(final).Length));
                Program.Emit(new WorkerEvent("progress", Phase: "converting", Done: n + 1, Total: visible.Count));
            }
            pres.Close(); Release(pres); pres = null;
            app.Quit();
            Program.Emit(new WorkerEvent("done", Slides: visible.Count, Hidden: hidden));
            return Program.ExitOk;
        }
        catch (Exception ex)
        {
            Program.Emit(new WorkerEvent("error",
                Code: _needsAttention ? ConversionErrorCodes.PowerPointNeedsAttention : ConversionErrorCodes.PowerPointFailed, Hresult: "0x" + ex.HResult.ToString("X8")));
            return Program.ExitError;
        }
        finally
        {
            try { Release(pres); Release(app); } catch (Exception) { }
            GC.Collect(); GC.WaitForPendingFinalizers();
            WaitForOwnExitOrKill(TimeSpan.FromSeconds(8));
            stopWatch = true; watcher?.Join(500);
        }
    }

    // ───────────── PowerPoint propio: vigilante, espera y cierre forzado ─────────────

    /// <summary>Cada 10 ms: ¿la instancia PROPIA tiene alguna ventana visible? Una importación normal no muestra ninguna (spike S3); un diálogo de contraseña dura unos 35–200 ms antes de que lo cerremos.</summary>
    private static void WatchWindows(Func<bool> stop)
    {
        while (!stop())
        {
            var pid = _ownPid;
            if (pid != 0 && HasVisibleWindow((uint)pid))
            {
                _needsAttention = true;
                KillOwnIfAny();
                return;
            }
            Thread.Sleep(10);
        }
    }

    private static bool HasVisibleWindow(uint pid)
    {
        var found = false;
        Native.EnumWindows((h, _) =>
        {
            Native.GetWindowThreadProcessId(h, out var wp);
            if (wp == pid && Native.IsWindowVisible(h)) { found = true; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static void WaitForOwnExitOrKill(TimeSpan limit)
    {
        if (_ownPid == 0) return;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < limit)
        {
            if (!OwnIsAlive()) return;
            Thread.Sleep(100);
        }
        KillOwnIfAny();                                              // tras un error de Open, Quit() puede no salir nunca (spike S3)
    }

    private static bool OwnIsAlive()
    {
        try { using var p = Process.GetProcessById(_ownPid); return !p.HasExited && p.StartTime.ToUniversalTime().Ticks == _ownTicks; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>Mata el <c>POWERPNT</c> que ESTE proceso arrancó (PID y hora de inicio coinciden); nunca otro. Idempotente.</summary>
    public static void KillOwnIfAny()
    {
        var pid = _ownPid; var ticks = _ownTicks;
        if (pid == 0) return;
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.ProcessName.Equals("POWERPNT", StringComparison.OrdinalIgnoreCase) && p.StartTime.ToUniversalTime().Ticks == ticks) p.Kill(entireProcessTree: true);
        }
        catch (Exception) { /* ya salió */ }
    }

    private static void Release(object? o)
    {
        try { if (o is not null && Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o); } catch (Exception) { }
    }
}

internal static partial class Native
{
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
}

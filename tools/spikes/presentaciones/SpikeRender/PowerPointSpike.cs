using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>Spike S3: PowerPoint por COM de enlace tardio (sin ensamblados interop). Prototipo de lo que haria el RenderWorker + su supervisor. SOLO material sintetico.</summary>
static class PowerPointSpike
{
    // ---- Win32 minimo
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string? n);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr j, int cls, ref JobExtended info, int len);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr j, IntPtr p);
    [StructLayout(LayoutKind.Sequential)] struct JobBasic { public long PerProcessTime, PerJobTime; public uint Flags; public nuint MinWs, MaxWs; public uint ActiveLimit; public nuint Affinity; public uint Priority, Sched; }   // JOBOBJECT_BASIC_LIMIT_INFORMATION (64 bits)
    [StructLayout(LayoutKind.Sequential)] struct IoCounters { public ulong a, b, c, d, e, f; }
    [StructLayout(LayoutKind.Sequential)] struct JobExtended { public JobBasic Basic; public IoCounters Io; public UIntPtr ProcMem, JobMem, PeakProc, PeakJob; }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    static string GetRect(IntPtr h) { GetWindowRect(h, out var r); return $"{r.R - r.L}x{r.B - r.T} en {r.L},{r.T}"; }

    static int Count() => Process.GetProcessesByName("POWERPNT").Length;
    static long Ms(Stopwatch sw) => sw.ElapsedMilliseconds;
    static void Say(Stopwatch sw, string s) { Console.WriteLine($"T+{Ms(sw),6} {s}"); Console.Out.Flush(); }

    static dynamic CreateApp(HashSet<int> before, out int pid)
    {
        var t = Type.GetTypeFromProgID("PowerPoint.Application") ?? throw new InvalidOperationException("PowerPoint.Application no registrado");
        dynamic app = Activator.CreateInstance(t)!;
        pid = 0;
        for (int i = 0; i < 50 && pid == 0; i++)
        {
            pid = Process.GetProcessesByName("POWERPNT").Select(p => p.Id).FirstOrDefault(id => !before.Contains(id));
            if (pid == 0) Thread.Sleep(40);
        }
        return app;
    }

    static void Release(object? o) { try { if (o is not null && Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o); } catch { } }

    // ---------------------------------------------------------------- generador de presentaciones de prueba
    public static int Generate(string dir)
    {
        if (Count() > 0) { Console.WriteLine("ABORTA: hay un POWERPNT abierto (no se toca)."); return 9; }
        Directory.CreateDirectory(dir); var img = Path.Combine(dir, "img"); Directory.CreateDirectory(img);
        var imgs = new List<string>();
        for (int i = 0; i < 4; i++) { var p = Path.Combine(img, $"foto{i}.jpg"); File.WriteAllBytes(p, ImageGen.EncodeAsync(3000, 2000, 20 + i, true).GetAwaiter().GetResult()); imgs.Add(p); }
        var sw = Stopwatch.StartNew();
        dynamic? app = null; int pid = 0;
        try
        {
            app = CreateApp([], out pid); app.DisplayAlerts = 1;
            Say(sw, $"PowerPoint creado pid={pid} version={app.Version} build={app.Build}");
            Make(app, imgs, Path.Combine(dir, "deck169.pptx"), 960, 540, 24, hidden: 8);
            Make(app, imgs, Path.Combine(dir, "deck43.pptx"), 720, 540, 24, hidden: 0);
            Make(app, imgs, Path.Combine(dir, "sinfotos169.pptx"), 960, 540, 24, hidden: 0, withPictures: false);
            Make(app, imgs, Path.Combine(dir, "antiguo.ppt"), 960, 540, 1, hidden: 8);
            Make(app, imgs, Path.Combine(dir, "clave.pptx"), 960, 540, 24, hidden: 0, password: "clave-de-prueba");
            Make(app, imgs, Path.Combine(dir, "grande100.pptx"), 960, 540, 24, hidden: 0, slides: 100);
            Make(app, imgs, Path.Combine(dir, "clave.ppt"), 960, 540, 1, hidden: 0, password: "clave-de-prueba");
        }
        finally
        {
            try { app?.Quit(); } catch { }
            Release(app); GC.Collect(); GC.WaitForPendingFinalizers();
            Thread.Sleep(1500);
            if (pid != 0) { try { var p = Process.GetProcessById(pid); if (!p.HasExited) { p.Kill(); Say(sw, "POWERPNT propio matado (no salio con Quit)"); } } catch { } }
        }
        foreach (var f in Directory.GetFiles(dir)) { var b = new byte[4]; using var fs = File.OpenRead(f); fs.Read(b); Console.WriteLine($"  {Path.GetFileName(f)} {new FileInfo(f).Length / 1024} KiB firma={BitConverter.ToString(b)}"); }
        Console.WriteLine($"POWERPNT restantes: {Count()}");
        return 0;
    }

    static void Make(dynamic app, List<string> imgs, string path, double w, double h, int fmt, int hidden, bool withPictures = true, string? password = null, int slides = 15)
    {
        var sw = Stopwatch.StartNew();
        dynamic pres = app.Presentations.Add(0);
        pres.PageSetup.SlideWidth = w; pres.PageSetup.SlideHeight = h;
        for (int i = 1; i <= slides; i++)
        {
            dynamic s = pres.Slides.Add(i, 12);
            s.FollowMasterBackground = 0;
            s.Background.Fill.ForeColor.RGB = (30 + i * 9) | ((50 + i * 5) << 8) | ((110 + i * 4) << 16);
            dynamic tb = s.Shapes.AddTextbox(1, w * 0.06, h * 0.04, w * 0.88, h * 0.16);
            tb.TextFrame.TextRange.Text = $"Diapositiva {i}"; tb.TextFrame.TextRange.Font.Size = h / 11; tb.TextFrame.TextRange.Font.Color.RGB = 0xFFFFFF;
            dynamic b2 = s.Shapes.AddTextbox(1, w * 0.06, h * 0.52, w * 0.88, h * 0.4);
            b2.TextFrame.TextRange.Text = $"Texto inventado de prueba para la diapositiva {i}\rSegunda linea inventada"; b2.TextFrame.TextRange.Font.Size = h / 20; b2.TextFrame.TextRange.Font.Color.RGB = 0xE0E0A0;
            if (withPictures && i % 2 == 1) s.Shapes.AddPicture(imgs[i % imgs.Count], 0, -1, w * 0.06, h * 0.2, w * 0.45, h * 0.30);
            if (i == hidden) s.SlideShowTransition.Hidden = -1;
            Release(tb); Release(b2); Release(s);
        }
        if (password is not null) pres.Password = password;
        pres.SaveAs(path, fmt);
        pres.Close(); Release(pres);
        Console.WriteLine($"  generado {Path.GetFileName(path)} en {sw.ElapsedMilliseconds} ms");
    }

    // ---------------------------------------------------------------- prototipo del trabajo del hijo
    public static int Export(string[] a)
    {
        var file = Path.GetFullPath(a[1]); var outDir = a[2]; Directory.CreateDirectory(outDir);
        int longSide = 1920; bool allowExisting = a.Contains("--allow-existing"), suspend = a.Contains("--suspend-ppt"), noQuit = a.Contains("--no-quit"), quitAlways = a.Contains("--quit-always"), windowed = a.Contains("--with-window"), noSecurity = a.Contains("--no-security");
        for (int i = 3; i < a.Length - 1; i++) if (a[i] == "--long") longSide = int.Parse(a[i + 1]);
        var sw = Stopwatch.StartNew();
        var before = Process.GetProcessesByName("POWERPNT").Select(p => p.Id).ToHashSet();
        if (before.Count > 0 && !allowExisting) { Say(sw, $"RESULT busy ({before.Count} POWERPNT ya abiertos): no se toca nada"); return 10; }
        int rc = 0;
        var t = new Thread(() => rc = ExportSta(file, outDir, longSide, before, suspend, noQuit, quitAlways, windowed, noSecurity, sw)); t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        return rc;
    }

    static int ExportSta(string file, string outDir, int longSide, HashSet<int> before, bool suspend, bool noQuit, bool quitAlways, bool windowed, bool noSecurity, Stopwatch sw)
    {
        dynamic? app = null; dynamic? pres = null; int pid = 0; bool startedByUs = false; bool killOnWindow = Environment.GetCommandLineArgs().Contains("--kill-on-window");
        var seen = new Dictionary<string, long>(); var stopWatch = false;
        var watcher = new Thread(() =>
        {
            while (!stopWatch)
            {
                var pids = Process.GetProcessesByName("POWERPNT").Select(p => (uint)p.Id).ToHashSet();
                EnumWindows((h, _) =>
                {
                    GetWindowThreadProcessId(h, out var wp);
                    if (pids.Contains(wp) && IsWindowVisible(h))
                    {
                        var c = new StringBuilder(128); var tt = new StringBuilder(256); GetClassName(h, c, 128); GetWindowText(h, tt, 256);
                        var key = $"clase={c} titulo={(tt.Length > 0 ? "«" + tt.ToString().Length + " car»" : "")}";
                        bool first; lock (seen) first = seen.TryAdd(key, sw.ElapsedMilliseconds);
                        if (first) Say(sw, $"VENTANA VISIBLE de POWERPNT: {key} ({GetRect(h)})");
                        if (first && killOnWindow && pid != 0) { try { Process.GetProcessById(pid).Kill(); Say(sw, "VIGILANTE: POWERPNT propio matado por abrir una ventana visible"); } catch { } }
                    }
                    return true;
                }, IntPtr.Zero);
                Thread.Sleep(10);
            }
        }) { IsBackground = true };
        watcher.Start();
        try
        {
            app = CreateApp(before, out pid);
            startedByUs = pid != 0 && !before.Contains(pid);
            long ticks = 0; try { ticks = Process.GetProcessById(pid).StartTime.ToUniversalTime().Ticks; } catch { }
            Say(sw, $"PPT pid={pid} start={ticks} startedByUs={startedByUs} version={app.Version} build={app.Build}");
            try { Say(sw, $"HWND={(long)app.HWND} Visible={app.Visible} Windows={app.Windows.Count} Presentaciones abiertas={app.Presentations.Count}"); } catch (Exception ex) { Say(sw, $"HWND/Visible no legibles 0x{ex.HResult:X8}"); }
            app.DisplayAlerts = 1;
            if (!noSecurity) { try { app.AutomationSecurity = 3; Say(sw, $"AutomationSecurity={app.AutomationSecurity}"); } catch (Exception ex) { Say(sw, $"AutomationSecurity FALLO 0x{ex.HResult:X8}"); } }
            if (suspend) { NtSuspendProcess(Process.GetProcessById(pid).Handle); Say(sw, "POWERPNT SUSPENDIDO (simula cuelgue)"); }
            Say(sw, "Open...");
            pres = app.Presentations.Open(file, -1, -1, windowed ? -1 : 0);
            double sw0 = pres.PageSetup.SlideWidth, sh0 = pres.PageSetup.SlideHeight; int count = pres.Slides.Count;
            Say(sw, $"abierta: {count} diapositivas, {sw0}x{sh0} pt, ReadOnly={pres.ReadOnly}, Windows={app.Windows.Count}, Presentaciones={app.Presentations.Count}");
            int W = longSide, H = (int)Math.Round(longSide * sh0 / sw0);
            if (sh0 > sw0) { H = longSide; W = (int)Math.Round(longSide * sw0 / sh0); }
            int exported = 0, hidden = 0; long totalBytes = 0; var perSlide = new List<long>();
            for (int i = 1; i <= count; i++)
            {
                dynamic s = pres.Slides.Item(i);
                if ((int)s.SlideShowTransition.Hidden == -1) { hidden++; Release(s); continue; }
                var f = Path.Combine(outDir, $"{i:D3}.png"); var t0 = sw.ElapsedMilliseconds;
                s.Export(f, "PNG", W, H);
                perSlide.Add(sw.ElapsedMilliseconds - t0); exported++; totalBytes += new FileInfo(f).Length; Release(s);
            }
            Say(sw, $"exportadas {exported}, ocultas omitidas {hidden}, {W}x{H}px, {totalBytes / 1048576.0:0.0} MiB; ms por diapositiva: medio {(perSlide.Count > 0 ? perSlide.Average() : 0):0} max {(perSlide.Count > 0 ? perSlide.Max() : 0)}");
            pres.Close(); Release(pres); pres = null;
            Say(sw, "presentacion cerrada");
            if (startedByUs || quitAlways) { if (!noQuit) { app.Quit(); Say(sw, "Quit() enviado"); } }
            else Say(sw, "instancia ajena: NO se llama a Quit");
            Say(sw, "DONE");
            return 0;
        }
        catch (Exception ex) { Say(sw, $"ERROR 0x{ex.HResult:X8} {ex.GetType().Name}: {Brief(ex.Message)}"); return 3; }
        finally
        {
            Release(pres); Release(app); app = null; GC.Collect(); GC.WaitForPendingFinalizers();
            if (startedByUs && pid != 0)
            {
                var d = Stopwatch.StartNew(); bool exited = false;
                while (d.ElapsedMilliseconds < 8000) { try { if (Process.GetProcessById(pid).HasExited) { exited = true; break; } } catch { exited = true; break; } Thread.Sleep(100); }
                Say(sw, $"POWERPNT propio {(exited ? "salio solo" : "SIGUE vivo tras 8 s")} ({d.ElapsedMilliseconds} ms tras Quit)");
                if (!exited) { try { Process.GetProcessById(pid).Kill(); Say(sw, "matado por el hijo"); } catch { } }
            }
            stopWatch = true; watcher.Join(500);
            lock (seen) Say(sw, $"ventanas VISIBLES de POWERPNT vistas: {seen.Count}" + (seen.Count > 0 ? " -> " + string.Join(" | ", seen.Select(k => $"{k.Key}@{k.Value}ms")) : ""));
        }
    }

    static string Brief(string m) => m.Length > 160 ? m[..160] + "…" : m;

    // ---------------------------------------------------------------- supervisor (lo que haria la aplicacion)
    public static int Supervised(string[] a)
    {
        var file = a[1]; var outDir = a[2]; int timeout = 30; bool job = a.Contains("--job"); int dieAfter = -1;
        for (int i = 3; i < a.Length - 1; i++) { if (a[i] == "--timeout") timeout = int.Parse(a[i + 1]); if (a[i] == "--die-after") dieAfter = int.Parse(a[i + 1]); }
        var pass = a.Skip(3).Where(x => x is "--allow-existing" or "--suspend-ppt" or "--no-quit" or "--with-window" or "--no-security" or "--quit-always" or "--kill-on-window").ToList();
        for (int i = 3; i < a.Length - 1; i++) if (a[i] == "--long") { pass.Add("--long"); pass.Add(a[i + 1]); }
        Directory.CreateDirectory(outDir);
        var sw = Stopwatch.StartNew();
        var psi = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("pp-export"); psi.ArgumentList.Add(file); psi.ArgumentList.Add(outDir); foreach (var p in pass) psi.ArgumentList.Add(p);
        var child = Process.Start(psi)!;
        if (job)
        {
            var j = CreateJobObject(IntPtr.Zero, null); var info = new JobExtended(); info.Basic.Flags = 0x2000;   // KILL_ON_JOB_CLOSE
            var okSet = SetInformationJobObject(j, 9, ref info, Marshal.SizeOf<JobExtended>()); var okAssign = AssignProcessToJobObject(j, child.Handle);
            Say(sw, $"hijo asignado a un Job con KILL_ON_JOB_CLOSE (set={okSet}, assign={okAssign}, tam={Marshal.SizeOf<JobExtended>()})");
        }
        int pptPid = 0; long pptTicks = 0; bool startedByUs = false; var lastProgress = Stopwatch.StartNew(); long announcedAt = -1; bool done = false;
        var reader = child.StandardOutput;
        Task<string?> next = reader.ReadLineAsync();
        while (true)
        {
            var finished = Task.WhenAny(next, Task.Delay(500)).GetAwaiter().GetResult();
            if (finished == next)
            {
                var line = next.Result; if (line is null) break;
                Console.WriteLine("  hijo> " + line); lastProgress.Restart();
                if (line.Contains("PPT pid="))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(line, @"pid=(\d+) start=(\d+) startedByUs=(\w+)");
                    pptPid = int.Parse(m.Groups[1].Value); pptTicks = long.Parse(m.Groups[2].Value); startedByUs = m.Groups[3].Value == "True";
                    File.WriteAllText(Path.Combine(outDir, "powerpoint.pid"), $"{pptPid} {pptTicks} {startedByUs}");
                    announcedAt = sw.ElapsedMilliseconds;
                }
                if (line.EndsWith("DONE")) done = true;
                next = reader.ReadLineAsync();
            }
            if (dieAfter >= 0 && announcedAt >= 0 && sw.ElapsedMilliseconds - announcedAt > dieAfter * 1000) { Say(sw, "SUPERVISOR MUERE de golpe (simula cierre inesperado de la aplicacion)"); Process.GetCurrentProcess().Kill(); }
            if (lastProgress.Elapsed.TotalSeconds > timeout)
            {
                Say(sw, $"*** SIN PROGRESO {timeout} s: se mata el hijo y su arbol");
                try { child.Kill(true); } catch { }
                if (pptPid != 0 && startedByUs) KillIfSame(pptPid, pptTicks, sw);
                break;
            }
        }
        child.WaitForExit(5000);
        Thread.Sleep(1200);
        Say(sw, $"fin del supervisor: hijo salio={child.HasExited} codigo={(child.HasExited ? child.ExitCode : -1)} hecho={done} POWERPNT restantes={Count()}");
        return 0;
    }

    static void KillIfSame(int pid, long ticks, Stopwatch sw)
    {
        try
        {
            var p = Process.GetProcessById(pid);
            if (p.ProcessName.Equals("POWERPNT", StringComparison.OrdinalIgnoreCase) && p.StartTime.ToUniversalTime().Ticks == ticks) { p.Kill(true); p.WaitForExit(3000); Say(sw, $"POWERPNT pid={pid} matado (coincide PID y hora de inicio)"); }
            else Say(sw, $"pid={pid} NO coincide (otro proceso): no se toca");
        }
        catch (ArgumentException) { Say(sw, $"pid={pid} ya no existe"); }
    }

    public static int Sweep(string pidFile)
    {
        var sw = Stopwatch.StartNew();
        if (!File.Exists(pidFile)) { Say(sw, "sin archivo de PID"); return 0; }
        var parts = File.ReadAllText(pidFile).Split(' ');
        if (parts.Length >= 3 && parts[2] == "True") KillIfSame(int.Parse(parts[0]), long.Parse(parts[1]), sw);
        File.Delete(pidFile);
        return 0;
    }
}

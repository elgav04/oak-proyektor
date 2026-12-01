using System.Diagnostics;
using OakProyektor.Core.Presentations;

namespace OakProyektor.Tests.Presentations;

/// <summary>Ejecuta el conversor REAL (<c>OakProyektor.RenderWorker.exe</c>) de las pruebas: lo localiza en la salida de su proyecto, lo lanza con un tiempo límite duro y recoge sus mensajes.</summary>
internal static class WorkerHost
{
    public sealed record Run(int ExitCode, IReadOnlyList<WorkerEvent> Events, IReadOnlyList<string> RawLines, string OutDir)
    {
        public WorkerEvent? Error => Events.FirstOrDefault(e => e.Event == "error");
        public IReadOnlyList<WorkerEvent> Slides => [.. Events.Where(e => e.Event == "slide")];
        public WorkerEvent? Done => Events.FirstOrDefault(e => e.Event == "done");
    }

    /// <summary>La ruta del conversor construido (Debug o Release, la del propio test); nula si no existe.</summary>
    public static string? ExePath()
    {
        var dir = AppContext.BaseDirectory;
        var config = dir.Contains(Path.DirectorySeparatorChar + "Release" + Path.DirectorySeparatorChar) ? "Release" : "Debug";
        for (var d = new DirectoryInfo(dir); d is not null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "src", "OakProyektor.RenderWorker", "bin", config, "net10.0-windows10.0.19041.0", "OakProyektor.RenderWorker.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static Run Execute(string route, string input, string outDir, int longSide = 1920, int maxSlides = 100, long jpegOver = 3L * 1024 * 1024, int? parentPid = null, int timeoutSeconds = 60, string? failPages = null, string? exePath = null)
    {
        var exe = exePath ?? ExePath() ?? throw new FileNotFoundException("El conversor no está construido (¿se compiló la solución?).");
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { route, input, outDir, "--long", longSide.ToString(), "--max-slides", maxSlides.ToString(), "--jpeg-over", jpegOver.ToString() }) psi.ArgumentList.Add(a);
        if (failPages is not null) psi.Environment["OAK_RENDERWORKER_TEST_FAIL_PAGES"] = failPages;
        if (parentPid is { } p) { psi.ArgumentList.Add("--parent"); psi.ArgumentList.Add(p.ToString()); }
        using var process = Process.Start(psi)!;
        var raw = new List<string>();
        var reader = Task.Run(() => { string? l; while ((l = process.StandardOutput.ReadLine()) is not null) lock (raw) raw.Add(l); });
        if (!process.WaitForExit(TimeSpan.FromSeconds(timeoutSeconds)))
        {
            process.Kill(entireProcessTree: true);
            reader.Wait(TimeSpan.FromSeconds(2));
            KillAnnouncedPowerPoint(raw);                      // el PowerPoint que arrancó el conversor NO es hijo suyo: se cierra por PID + hora de inicio, nunca por nombre
            throw new TimeoutException($"El conversor no terminó en {timeoutSeconds} s.");
        }
        reader.Wait(TimeSpan.FromSeconds(5));
        string[] lines; lock (raw) lines = [.. raw];
        return new Run(process.ExitCode, [.. lines.Select(WorkerProtocol.TryParse).OfType<WorkerEvent>()], lines, outDir);
    }

    /// <summary>Si el conversor anunció su PowerPoint (pid y hora de inicio), lo cierra SOLO si coinciden. Para que una prueba que se cuelga no deje un POWERPNT huérfano.</summary>
    private static void KillAnnouncedPowerPoint(List<string> raw)
    {
        string[] lines; lock (raw) lines = [.. raw];
        foreach (var e in lines.Select(WorkerProtocol.TryParse).OfType<WorkerEvent>().Where(e => e.Event == "powerpoint" && e.StartedByUs == true && e.Pid is > 0 && e.StartTicks is > 0))
            PowerPointFixtures.KillOwn(e.Pid!.Value, e.StartTicks!.Value, TimeSpan.Zero);
    }

    public static string TempDir(string name) { var d = Path.Combine(Path.GetTempPath(), "oak-worker-tests", Guid.NewGuid().ToString("N"), name); Directory.CreateDirectory(d); return d; }
}

/// <summary>Una prueba que solo tiene sentido en una compilación Debug (usa algo que el ejecutable publicado no trae, como el gancho de páginas fallidas): en Release se omite.</summary>
public sealed class DebugOnlyFactAttribute : FactAttribute
{
    public DebugOnlyFactAttribute()
    {
        if (AppContext.BaseDirectory.Contains(Path.DirectorySeparatorChar + "Release" + Path.DirectorySeparatorChar)) Skip = "Solo en compilaciones Debug (el gancho no existe en Release).";
    }
}

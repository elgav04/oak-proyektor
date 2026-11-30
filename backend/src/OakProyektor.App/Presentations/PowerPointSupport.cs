using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace OakProyektor.App.Presentations;

/// <summary>Un proceso <c>POWERPNT</c>: su PID y la hora de inicio (en ticks UTC). Solo el par completo lo identifica: un PID se reutiliza.</summary>
public readonly record struct PowerPointProcess(int Pid, long StartTicks);

/// <summary>
/// Lo único que la aplicación hace con los procesos de PowerPoint: contarlos (para negarse si el operador ya tiene uno abierto) y cerrar el que ARRANCÓ EL CONVERSOR. <b>Nunca se cierra por nombre</b>: <see cref="KillIfSame"/>
/// solo actúa si PID y hora de inicio coinciden con los anunciados por el conversor. Detrás de una interfaz para probar sin PowerPoint ni procesos reales.
/// </summary>
public interface IPowerPointProcessControl
{
    IReadOnlyList<PowerPointProcess> Running();
    bool IsAlive(int pid, long startTicks);
    /// <summary>Mata el proceso SOLO si existe, es <c>POWERPNT</c> y su hora de inicio es <paramref name="startTicks"/>. Devuelve si lo mató.</summary>
    bool KillIfSame(int pid, long startTicks);
}

public sealed class SystemPowerPointProcessControl(ILogger<SystemPowerPointProcessControl>? logger = null) : IPowerPointProcessControl
{
    public IReadOnlyList<PowerPointProcess> Running()
    {
        var list = new List<PowerPointProcess>();
        foreach (var p in Process.GetProcessesByName("POWERPNT"))
        {
            using (p)
            {
                try { list.Add(new PowerPointProcess(p.Id, p.StartTime.ToUniversalTime().Ticks)); }
                catch (Exception) { list.Add(new PowerPointProcess(p.Id, 0)); }   // no se pudo leer la hora: cuenta como «hay uno»; con hora 0 nunca coincidirá con un anuncio
            }
        }
        return list;
    }

    public bool IsAlive(int pid, long startTicks)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited && p.StartTime.ToUniversalTime().Ticks == startTicks; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    public bool KillIfSame(int pid, long startTicks)
    {
        if (pid <= 0 || startTicks <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            if (!p.ProcessName.Equals("POWERPNT", StringComparison.OrdinalIgnoreCase) || p.StartTime.ToUniversalTime().Ticks != startTicks) return false;
            p.Kill(entireProcessTree: true);
            logger?.LogWarning("Se cerró el PowerPoint que arrancó la importación (PID {Pid})", pid);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }
}

/// <summary>Lo que se sabe de PowerPoint en este equipo, SIN lanzarlo.</summary>
public sealed record PowerPointInfo(bool Installed, string? Version)
{
    public static PowerPointInfo NotInstalled { get; } = new(false, null);
}

public interface IPowerPointDetector
{
    PowerPointInfo Detect();
}

/// <summary>
/// Detecta PowerPoint por el REGISTRO (<c>HKCR\PowerPoint.Application\CLSID</c> → <c>LocalServer32</c> → que el ejecutable exista; la versión sale de la versión del archivo). No lanza nada y nunca falla: un equipo sin
/// PowerPoint, con el registro ilegible o con la instalación a medias simplemente «no tiene PowerPoint». Es solo una pista: lo que decide es el intento real.
/// </summary>
public sealed class RegistryPowerPointDetector(Func<string?>? readServerCommand = null) : IPowerPointDetector
{
    public PowerPointInfo Detect()
    {
        try
        {
            var command = (readServerCommand ?? ReadFromRegistry)();
            if (string.IsNullOrWhiteSpace(command)) return PowerPointInfo.NotInstalled;
            var exe = command.Replace("\"", "").Split('/')[0].Trim();
            if (!File.Exists(exe)) return PowerPointInfo.NotInstalled;
            return new PowerPointInfo(true, FileVersionInfo.GetVersionInfo(exe).FileVersion);
        }
        catch (Exception) { return PowerPointInfo.NotInstalled; }
    }

    private static string? ReadFromRegistry()
    {
        using var clsid = Registry.ClassesRoot.OpenSubKey(@"PowerPoint.Application\CLSID");
        if (clsid?.GetValue("") is not string id) return null;
        using var server = Registry.ClassesRoot.OpenSubKey($@"CLSID\{id}\LocalServer32");
        return server?.GetValue("") as string;
    }
}

/// <summary>
/// Barrido de <c>POWERPNT</c> HUÉRFANOS al arrancar. Cada importación con PowerPoint deja en su carpeta temporal <c>pres-&lt;guid&gt;\powerpoint.pid</c> («PID hora»); si la aplicación murió a mitad, el Job de Windows mató al
/// conversor pero NO a PowerPoint (es un servidor COM, no un hijo). Aquí se cierra ese proceso SOLO si PID y hora de inicio coinciden (un PowerPoint del operador no puede alcanzarse) y se borran las carpetas temporales.
/// </summary>
public sealed class PowerPointOrphanSweeper(IPowerPointProcessControl control, ILogger<PowerPointOrphanSweeper>? logger = null)
{
    public const string PidFileName = "powerpoint.pid";
    public const string WorkDirPrefix = "pres-";

    public static string Format(int pid, long startTicks) => $"{pid} {startTicks}";

    public static bool TryParse(string? text, out int pid, out long ticks)
    {
        pid = 0; ticks = 0;
        var parts = text?.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts is { Length: >= 2 } && int.TryParse(parts[0], out pid) && long.TryParse(parts[1], out ticks) && pid > 0 && ticks > 0;
    }

    /// <summary>Barre <paramref name="tmpDir"/>. Devuelve cuántos PowerPoint propios cerró y cuántas carpetas de importaciones interrumpidas borró. Nunca lanza.</summary>
    public (int Killed, int DirsRemoved) Sweep(string tmpDir)
    {
        int killed = 0, removed = 0;
        try
        {
            if (!Directory.Exists(tmpDir)) return (0, 0);
            foreach (var dir in Directory.EnumerateDirectories(tmpDir, WorkDirPrefix + "*"))
            {
                try
                {
                    var pidFile = Path.Combine(dir, PidFileName);
                    if (File.Exists(pidFile) && TryParse(File.ReadAllText(pidFile), out var pid, out var ticks) && control.KillIfSame(pid, ticks)) killed++;
                    Directory.Delete(dir, recursive: true);
                    removed++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger?.LogWarning("No se pudo limpiar una importación interrumpida ({Type})", ex.GetType().Name); }
            }
        }
        catch (Exception ex) { logger?.LogWarning(ex, "No se pudo barrer las importaciones interrumpidas"); }
        if (killed > 0 || removed > 0) logger?.LogInformation("Barrido de importaciones de presentaciones interrumpidas: {Killed} PowerPoint propios cerrados, {Dirs} carpetas borradas", killed, removed);
        return (killed, removed);
    }
}

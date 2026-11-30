#pragma warning disable CA1416   // solo Windows: estas pruebas usan el registro y COM de PowerPoint
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace OakProyektor.Tests.Presentations;

/// <summary>
/// Pruebas que necesitan PowerPoint REAL. NUNCA corren en un <c>dotnet test</c> normal: hace falta <c>OAK_TEST_POWERPOINT=1</c>, que PowerPoint esté instalado y que NO haya ningún <c>POWERPNT</c> abierto en el momento
/// de descubrir las pruebas (el del operador se respeta siempre: la prueba se omite, no se fuerza). Lo que arrancan estas pruebas es SU propio PowerPoint y lo cierran por su PID y su hora de inicio; jamás tocan otro.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RealPowerPointFactAttribute : FactAttribute
{
    public RealPowerPointFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("OAK_TEST_POWERPOINT") != "1") Skip = "Prueba con PowerPoint real: define OAK_TEST_POWERPOINT=1 para ejecutarla (arranca y cierra SU propio PowerPoint).";
        else if (!PowerPointFixtures.IsInstalled()) Skip = "PowerPoint no está instalado en este equipo.";
        else if (Process.GetProcessesByName("POWERPNT").Length > 0) Skip = "Hay un PowerPoint abierto (puede ser el tuyo): la prueba se omite para no tocarlo. Ciérralo y vuelve a ejecutarla.";
    }
}

public static class PowerPointFixtures
{
    public static bool IsInstalled()
    {
        try
        {
            using var clsid = Registry.ClassesRoot.OpenSubKey(@"PowerPoint.Application\CLSID");
            return clsid?.GetValue("") is string id && Registry.ClassesRoot.OpenSubKey($@"CLSID\{id}\LocalServer32") is not null;
        }
        catch (Exception) { return false; }
    }

    public sealed record Decks(string Deck169, string Deck43, string Legacy, string EncryptedPptx, string EncryptedPpt, string Truncated, string Directory)
    {
        public int Slides => 15;
        public int HiddenSlideIn169 => 8;
    }

    /// <summary>Un BMP de 24 bits con un degradado (PowerPoint lo inserta como imagen): material sintético sin codificadores externos.</summary>
    private static string WriteBmp(string path, int w, int h, int seed)
    {
        var rowBytes = (w * 3 + 3) & ~3; var data = new byte[54 + rowBytes * h];
        data[0] = (byte)'B'; data[1] = (byte)'M'; BitConverter.GetBytes(data.Length).CopyTo(data, 2); BitConverter.GetBytes(54).CopyTo(data, 10);
        BitConverter.GetBytes(40).CopyTo(data, 14); BitConverter.GetBytes(w).CopyTo(data, 18); BitConverter.GetBytes(h).CopyTo(data, 22); data[26] = 1; data[28] = 24; BitConverter.GetBytes(rowBytes * h).CopyTo(data, 34);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++) { var i = 54 + y * rowBytes + x * 3; data[i] = (byte)(255 * x / w); data[i + 1] = (byte)(255 * y / h); data[i + 2] = (byte)((x + y + seed * 40) & 255); }
        File.WriteAllBytes(path, data);
        return path;
    }

    /// <summary>
    /// Genera las presentaciones de prueba CON PowerPoint por COM (texto inventado; nunca un .pptx versionado). Falla si ya hay un POWERPNT (no se toca). La instancia que arranca se cierra con <c>Quit</c> y, si no sale,
    /// por PID + hora de inicio.
    /// </summary>
    public static Decks Create(string dir)
    {
        if (Process.GetProcessesByName("POWERPNT").Length > 0) throw new InvalidOperationException("Hay un PowerPoint abierto: no se genera nada.");
        System.IO.Directory.CreateDirectory(dir);
        Decks? decks = null; Exception? error = null;
        var thread = new Thread(() => { try { decks = CreateOnSta(dir); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (error is not null) throw new InvalidOperationException("No se pudieron generar las presentaciones de prueba con PowerPoint.", error);
        return decks!;
    }

    private static Decks CreateOnSta(string dir)
    {
        var photos = Enumerable.Range(0, 3).Select(i => WriteBmp(Path.Combine(dir, $"foto{i}.bmp"), 640, 420, i)).ToList();
        dynamic? app = null; int pid = 0; long ticks = 0;
        try
        {
            app = Activator.CreateInstance(Type.GetTypeFromProgID("PowerPoint.Application")!)!;
            for (var i = 0; i < 50 && pid == 0; i++) { pid = Process.GetProcessesByName("POWERPNT").Select(p => p.Id).FirstOrDefault(); if (pid == 0) Thread.Sleep(40); }
            if (pid != 0) ticks = Process.GetProcessById(pid).StartTime.ToUniversalTime().Ticks;
            app.DisplayAlerts = 1;
            string d169 = Make(app, photos, Path.Combine(dir, "deck169.pptx"), 960, 540, 24, hidden: 8);
            string d43 = Make(app, photos, Path.Combine(dir, "deck43.pptx"), 720, 540, 24, hidden: 0);
            string old = Make(app, photos, Path.Combine(dir, "antiguo.ppt"), 960, 540, 1, hidden: 8);
            string clave = Make(app, photos, Path.Combine(dir, "clave.pptx"), 960, 540, 24, hidden: 0, password: "clave-de-prueba", slides: 3);
            string claveOld = Make(app, photos, Path.Combine(dir, "clave.ppt"), 960, 540, 1, hidden: 0, password: "clave-de-prueba", slides: 3);
            byte[] bytes = File.ReadAllBytes(d169); var truncated = Path.Combine(dir, "truncado.pptx"); File.WriteAllBytes(truncated, bytes[..(bytes.Length * 6 / 10)]);
            return new Decks(d169, d43, old, clave, claveOld, truncated, dir);
        }
        finally
        {
            try { app?.Quit(); } catch (Exception) { }
            try { if (app is not null && Marshal.IsComObject(app)) Marshal.FinalReleaseComObject(app); } catch (Exception) { }
            KillOwn(pid, ticks, TimeSpan.FromSeconds(10));
        }
    }

    private static string Make(dynamic app, List<string> photos, string path, double w, double h, int saveAs, int hidden, string? password = null, int slides = 15)
    {
        dynamic pres = app.Presentations.Add(0);
        pres.PageSetup.SlideWidth = w; pres.PageSetup.SlideHeight = h;
        for (var i = 1; i <= slides; i++)
        {
            dynamic s = pres.Slides.Add(i, 12);
            s.FollowMasterBackground = 0;
            s.Background.Fill.ForeColor.RGB = (30 + i * 9) | ((50 + i * 5) << 8) | ((110 + i * 4) << 16);
            dynamic title = s.Shapes.AddTextbox(1, w * 0.06, h * 0.04, w * 0.88, h * 0.16);
            title.TextFrame.TextRange.Text = $"Diapositiva {i}"; title.TextFrame.TextRange.Font.Size = h / 11; title.TextFrame.TextRange.Font.Color.RGB = 0xFFFFFF;
            if (i % 2 == 1) s.Shapes.AddPicture(photos[i % photos.Count], 0, -1, w * 0.06, h * 0.22, w * 0.5, h * 0.4);
            if (i == hidden) s.SlideShowTransition.Hidden = -1;
        }
        if (password is not null) pres.Password = password;
        pres.SaveAs(path, saveAs);                  // 24 = .pptx; 1 = .ppt (97-2003)
        pres.Close();
        return path;
    }

    /// <summary>Cierra el <c>POWERPNT</c> con ese PID SOLO si su hora de inicio coincide (nunca por nombre). Espera a que salga.</summary>
    public static void KillOwn(int pid, long startTicks, TimeSpan wait)
    {
        if (pid == 0) return;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < wait)
        {
            if (!IsOwn(pid, startTicks)) return;
            Thread.Sleep(100);
        }
        try { using var p = Process.GetProcessById(pid); if (p.StartTime.ToUniversalTime().Ticks == startTicks) p.Kill(entireProcessTree: true); } catch (Exception) { }
    }

    public static bool IsOwn(int pid, long startTicks)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited && p.StartTime.ToUniversalTime().Ticks == startTicks; }
        catch (Exception) { return false; }
    }

    /// <summary>Espera a que no quede NINGÚN POWERPNT (para comprobar que el conversor no deja huérfanos).</summary>
    public static bool WaitForNone(TimeSpan wait)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < wait) { if (Process.GetProcessesByName("POWERPNT").Length == 0) return true; Thread.Sleep(100); }
        return Process.GetProcessesByName("POWERPNT").Length == 0;
    }
}

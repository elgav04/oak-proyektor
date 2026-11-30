// Spike S2 (PDF con Windows.Data.Pdf) y S3 (PowerPoint por COM) de docs/DISENO_PRESENTACIONES.md. Solo material SINTETICO; no toca la aplicacion ni su base.
//   SpikeRender pdf-gen <dir> | pdf-render <pdf> <outDir> [lado] [jpeg] | pdf-suite <dir> | pdf-edge <dir>
//   SpikeRender pp-gen <dir> | pp-export <archivo> <outDir> [--long N] [--allow-existing] [--suspend-ppt] [--no-quit] | pp-supervised <archivo> <outDir> --timeout S [flags] | pp-sweep <pidfile>
using System.Diagnostics;

if (args.Length == 0) { Console.WriteLine("modo?"); return 64; }
switch (args[0])
{
    case "pdf-gen": return await PdfSpike.GenerateAsync(args[1]);
    case "pdf-render": return await PdfSpike.RenderAsync(args[1], args[2], args.Length > 3 ? int.Parse(args[3]) : 1920, args.Contains("jpeg"), true);
    case "pdf-suite": return await PdfSpike.SuiteAsync(args[1]);
    case "pdf-edge": return await PdfSpike.EdgeAsync(args[1]);
    case "pp-gen": return PowerPointSpike.Generate(args[1]);
    case "pp-export": return PowerPointSpike.Export(args);
    case "pp-supervised": return PowerPointSpike.Supervised(args);
    case "pp-sweep": return PowerPointSpike.Sweep(args[1]);
    default: Console.WriteLine("modo desconocido"); return 64;
}

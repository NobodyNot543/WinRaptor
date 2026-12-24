using System.Diagnostics.Eventing.Reader;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WinPulse;

// ======================= Problemas de pantalla =======================
// Busca la causa de los pantallazos negros breves y parpadeos: reinicios del driver de la GPU (TDR),
// errores del driver, cierres del compositor (DWM), pantallazos azules de vídeo y ajustes que
// suelen provocarlos. Si Windows no registró nada, el corte es casi siempre de la señal (cable, puerto, monitor).

public enum VideoKind { Tdr, GpuDriver, Dwm, Bsod, Power, DisplayChange, Mark }

public sealed record VideoEvent(DateTime At, VideoKind Kind, string Source, string Title, string Detail)
{
    public string KindName => VideoDiag.KindName(Kind);
}

/// <summary>Un hallazgo del análisis. <see cref="Action"/> es opcional: «tweak:id», «nav:seccion» o un destino de Shortcuts.Open.</summary>
public sealed record VideoFinding(Severity Level, string Title, string Detail, string? Advice = null, string? Action = null, string? ActionText = null);

public sealed class VideoReport
{
    public DateTime At { get; init; } = DateTime.Now;
    public int Days { get; init; }
    public Severity Level { get; set; }
    public string Verdict { get; set; } = "";
    public string VerdictDetail { get; set; } = "";
    public List<string> Steps { get; } = new();
    public List<VideoFinding> Findings { get; } = new();
    public List<VideoEvent> Events { get; } = new();
    public List<string> Gpus { get; } = new();
    public List<string> Monitors { get; } = new();

    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine(L.F("WinRaptor · Informe de problemas de pantalla · {0:dd/MM/yyyy HH:mm}", At));
        sb.AppendLine(new string('=', 64));
        sb.AppendLine(L.F("Veredicto: {0}", Verdict));
        sb.AppendLine(VerdictDetail);
        if (Steps.Count > 0)
        {
            sb.AppendLine().AppendLine(L.T("Qué hacer, en orden:"));
            for (int i = 0; i < Steps.Count; i++) sb.AppendLine($"  {i + 1}. {Steps[i]}");
        }
        sb.AppendLine().AppendLine(L.T("Tarjetas gráficas:"));
        foreach (var g in Gpus) sb.AppendLine("  - " + g);
        sb.AppendLine().AppendLine(L.T("Pantallas:"));
        foreach (var m in Monitors) sb.AppendLine("  - " + m);
        sb.AppendLine().AppendLine(L.T("Comprobaciones:"));
        foreach (var f in Findings)
        {
            sb.AppendLine($"  [{VideoDiag.LevelName(f.Level)}] {f.Title}: {f.Detail}");
            if (!string.IsNullOrEmpty(f.Advice)) sb.AppendLine($"        → {f.Advice}");
        }
        sb.AppendLine().AppendLine(L.F("Eventos de vídeo de los últimos {0} días ({1}):", Days, Events.Count));
        foreach (var e in Events)
            sb.AppendLine($"  {e.At:dd/MM/yyyy HH:mm:ss}  {e.KindName,-22} {e.Source}: {e.Title}{(e.Detail.Length > 0 ? " — " + e.Detail : "")}");
        return sb.ToString();
    }
}

public static class VideoDiag
{
    // Proveedores de los drivers gráficos en el registro System.
    static readonly string[] GpuProviders = { "nvlddmkm", "amdkmdag", "amdkmdap", "amdwddmg", "igfx", "igfxn", "igfxnd", "iigd_dch" };
    // Pantallazos azules relacionados con la GPU.
    static readonly Dictionary<string, string> VideoBugchecks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0x00000116"] = "VIDEO_TDR_FAILURE", ["0x00000117"] = "VIDEO_TDR_TIMEOUT_DETECTED", ["0x00000119"] = "VIDEO_SCHEDULER_INTERNAL_ERROR",
        ["0x0000010e"] = "VIDEO_MEMORY_MANAGEMENT_INTERNAL", ["0x00000113"] = "VIDEO_DXGKRNL_FATAL_ERROR", ["0x000000ea"] = "THREAD_STUCK_IN_DEVICE_DRIVER",
        ["0x00000141"] = "VIDEO_ENGINE_TIMEOUT_DETECTED", ["0x000001a8"] = "VIDEO_DWMINIT_TIMEOUT_FALLBACK_BDD",
    };

    public static string KindName(VideoKind k) => k switch
    {
        VideoKind.Tdr => L.T("Reinicio del driver"),
        VideoKind.GpuDriver => L.T("Error del driver GPU"),
        VideoKind.Dwm => L.T("Cierre del escritorio"),
        VideoKind.Bsod => L.T("Pantallazo azul"),
        VideoKind.Power => L.T("Apagado inesperado"),
        VideoKind.DisplayChange => L.T("Cambio de pantalla"),
        _ => L.T("Marcado por ti"),
    };

    public static string LevelName(Severity s) => s switch { Severity.Ok => "OK", Severity.Info => "INFO", Severity.Warn => L.T("AVISO"), _ => L.T("PROBLEMA") };

    // ---------- Lectura de eventos ----------

    internal static string SystemXPath(long? ms)
    {
        var gpu = string.Join(L.T(" or "), GpuProviders.Select(p => $"Provider[@Name='{p}']"));
        var time = ms is null ? "" : $" and TimeCreated[timediff(@SystemTime) <= {ms}]";
        return "*[System[((Provider[@Name='Display'] and EventID=4101)" +
               $" or (({gpu}) and (Level=1 or Level=2 or Level=3))" +
               " or (Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41)" +
               " or (Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001))" + time + "]]";
    }

    internal static string AppXPath(long? ms)
    {
        var time = ms is null ? "" : $" and TimeCreated[timediff(@SystemTime) <= {ms}]";
        return "*[System[((Provider[@Name='Windows Error Reporting'] and EventID=1001)" +
               " or (Provider[@Name='Application Error'] and EventID=1000))" + time + "]]";
    }

    internal static EventLogQuery SystemQuery(long? ms) => new("System", PathType.LogName, SystemXPath(ms)) { ReverseDirection = true };
    internal static EventLogQuery AppQuery(long? ms) => new("Application", PathType.LogName, AppXPath(ms)) { ReverseDirection = true };

    public static List<VideoEvent> ReadEvents(int days, int max = 400)
    {
        long ms = (long)TimeSpan.FromDays(days).TotalMilliseconds;
        var list = new List<VideoEvent>();
        foreach (var (log, q) in new[] { ("System", SystemQuery(ms)), ("Application", AppQuery(ms)) })
        {
            try
            {
                using var reader = new EventLogReader(q);
                int n = 0;
                for (var rec = reader.ReadEvent(); rec is not null && n < 5000; rec = reader.ReadEvent(), n++)
                    using (rec) { var e = Classify(rec); if (e is not null) list.Add(e); }
            }
            catch (Exception ex) { Log.Warn(L.F("Pantalla: no se pudo leer el registro {0}: {1}", log, ex.Message)); }
        }
        return list.OrderByDescending(e => e.At).Take(max).ToList();
    }

    /// <summary>Convierte un evento en <see cref="VideoEvent"/>, o null si no tiene que ver con el vídeo.</summary>
    internal static VideoEvent? Classify(EventRecord rec)
    {
        var at = rec.TimeCreated ?? DateTime.Now;
        var provider = rec.ProviderName ?? "";
        var props = Props(rec);
        string Msg() => Short(Describe(rec));

        if (provider == "Display" && rec.Id == 4101)
            return new(at, VideoKind.Tdr, "Display", L.T("El driver de la tarjeta gráfica dejó de responder y se recuperó"), Msg());
        if (GpuProviders.Contains(provider, StringComparer.OrdinalIgnoreCase))
        {
            var title = provider.StartsWith("nvl", StringComparison.OrdinalIgnoreCase) ? L.F("Error del driver de NVIDIA (evento {0})", rec.Id)
                      : provider.StartsWith("amd", StringComparison.OrdinalIgnoreCase) ? L.F("Error del driver de AMD (evento {0})", rec.Id)
                      : L.F("Error del driver de Intel (evento {0})", rec.Id);
            var xid = Regex.Match(string.Join(" ", props), @"Xid[^\d]*(\d+)", RegexOptions.IgnoreCase);
            if (xid.Success) title += $" · Xid {xid.Groups[1].Value}";
            return new(at, VideoKind.GpuDriver, provider, title, Msg());
        }
        if (provider == "Microsoft-Windows-Kernel-Power" && rec.Id == 41)
            return new(at, VideoKind.Power, "Kernel-Power", L.T("El equipo se apagó o reinició sin cerrarse bien"), "");
        if (provider == "Microsoft-Windows-WER-SystemErrorReporting" && rec.Id == 1001)
        {
            var code = props.Count > 0 ? props[0].Trim() : "";
            var norm = Regex.Match(code, @"0x[0-9a-fA-F]+").Value;
            if (norm.Length > 0 && norm.Length < 10) norm = "0x" + norm[2..].PadLeft(8, '0');
            if (VideoBugchecks.TryGetValue(norm, out var name))
                return new(at, VideoKind.Bsod, "BugCheck", L.F("Pantallazo azul de vídeo: {0}", name), code);
            return new(at, VideoKind.Bsod, "BugCheck", L.T("Pantallazo azul (no es de vídeo)"), code);
        }
        if (provider == "Windows Error Reporting" && rec.Id == 1001)
        {
            var all = string.Join("|", props);
            if (!all.Contains("LiveKernelEvent", StringComparison.OrdinalIgnoreCase)) return null;
            // P1 es el código del evento en vivo: 141/117 = la GPU se colgó y Windows la reinició.
            var p1 = props.Count > 5 ? props[5].Trim().ToLowerInvariant() : "";
            return p1 switch
            {
                "141" or "117" => new(at, VideoKind.Tdr, "LiveKernelEvent", L.F("La GPU se colgó y Windows la reinició (LiveKernelEvent {0})", p1), ""),
                "1a8" or "193" or "1b8" => new(at, VideoKind.GpuDriver, "LiveKernelEvent", L.F("Fallo del subsistema gráfico (LiveKernelEvent {0})", p1), ""),
                _ => null,
            };
        }
        if (provider == "Application Error" && rec.Id == 1000)
        {
            var app = props.Count > 0 ? props[0] : "";
            if (!app.Equals("dwm.exe", StringComparison.OrdinalIgnoreCase)) return null;
            var module = props.Count > 3 ? props[3] : "";
            return new(at, VideoKind.Dwm, "dwm.exe", L.T("El Administrador de ventanas del escritorio (DWM) se cerró"), module.Length > 0 ? L.F("Módulo: {0}", module) : "");
        }
        return null;
    }

    static List<string> Props(EventRecord rec)
    {
        try { return rec.Properties.Select(p => p.Value?.ToString() ?? "").ToList(); } catch { return new(); }
    }

    static string Describe(EventRecord rec)
    {
        try { return rec.FormatDescription() ?? ""; } catch { return ""; }
    }

    static string Short(string s)
    {
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > 220 ? s[..217] + "…" : s;
    }

    // ---------- Análisis completo ----------

    public static VideoReport Run(int days, Action<string> progress)
    {
        var r = new VideoReport { Days = days };

        progress(L.T("Leyendo los registros de eventos de Windows"));
        r.Events.AddRange(ReadEvents(days));
        int tdr = r.Events.Count(e => e.Kind == VideoKind.Tdr);
        int gpuErr = r.Events.Count(e => e.Kind == VideoKind.GpuDriver);
        int dwm = r.Events.Count(e => e.Kind == VideoKind.Dwm);
        int bsodVideo = r.Events.Count(e => e.Kind == VideoKind.Bsod && e.Title.StartsWith(L.T("Pantallazo azul de vídeo: {0}").Split('{')[0]));
        int power = r.Events.Count(e => e.Kind == VideoKind.Power);

        Add(r, () => tdr > 0
            ? new(tdr >= 3 ? Severity.Bad : Severity.Warn, L.T("El driver de la gráfica se ha reiniciado"),
                  L.F("{0} veces en {1} días. Último: {2:dd/MM HH:mm}. Es justo lo que se ve como «la pantalla se va a negro un instante y vuelve».", tdr, days, r.Events.First(e => e.Kind == VideoKind.Tdr).At),
                  L.T("Actualiza o reinstala limpio el driver de la GPU, quita cualquier overclock o undervolt de la gráfica y vigila su temperatura."),
                  "nav:drivers", L.T("Ir a Drivers"))
            : new(Severity.Ok, L.T("Sin reinicios del driver de la gráfica"), L.F("Ningún TDR registrado en {0} días.", days)));

        Add(r, () => gpuErr > 0
            ? new(gpuErr >= 5 ? Severity.Bad : Severity.Warn, L.T("El driver de la GPU registra errores"),
                  L.F("{0} errores. Último: {1}.", gpuErr, r.Events.First(e => e.Kind == VideoKind.GpuDriver).Title),
                  L.T("Errores repetidos del driver suelen deberse a un driver dañado, overclock inestable, falta de energía (fuente o cable PCIe) o la gráfica mal asentada."))
            : new(Severity.Ok, L.T("El driver de la GPU no registra errores"), L.F("Nada en {0} días.", days)));

        if (dwm > 0)
            Add(r, () => new(Severity.Warn, L.T("El escritorio de Windows se cerró"),
                L.F("dwm.exe se cerró {0} veces: la pantalla parpadea en negro mientras se reinicia.", dwm),
                L.T("Suele venir de un driver de vídeo o de programas que se inyectan en el escritorio (overlays, grabadores, temas). Desactivar MPO también ayuda.")));
        if (bsodVideo > 0)
            Add(r, () => new(Severity.Bad, L.T("Pantallazos azules por la gráfica"),
                L.F("{0} pantallazos azules con código de vídeo en {1} días.", bsodVideo, days),
                L.T("Es la versión grave del mismo problema: reinstala el driver de cero (DDU en modo seguro) y prueba la gráfica sin overclock.")));
        if (power > 0)
            Add(r, () => new(power >= 3 ? Severity.Warn : Severity.Info, L.T("Apagados inesperados"),
                L.F("{0} en {1} días (Kernel-Power 41).", power, days),
                L.T("Si coinciden con los pantallazos, revisa la fuente de alimentación y los cables de corriente de la gráfica.")));

        progress(L.T("Buscando informes de cuelgue de la GPU"));
        Add(r, () =>
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "LiveKernelReports");
            if (!Directory.Exists(dir)) return new(Severity.Ok, L.T("Sin informes de cuelgue de la GPU"), L.T("No existe la carpeta LiveKernelReports."));
            var since = DateTime.Now.AddDays(-days);
            var dumps = Directory.EnumerateFiles(dir, "*.dmp", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                                 .Select(f => new FileInfo(f)).Where(f => f.LastWriteTime >= since).ToList();
            var watchdog = dumps.Count(f => f.DirectoryName?.Contains("WATCHDOG", StringComparison.OrdinalIgnoreCase) == true);
            return dumps.Count == 0
                ? new(Severity.Ok, L.T("Sin informes de cuelgue de la GPU"), L.F("Ningún volcado en LiveKernelReports en {0} días.", days))
                : new(Severity.Warn, L.T("Windows guardó informes de cuelgue"),
                      L.F("{0} volcados ({1} de WATCHDOG, típicos de la GPU). Último: {2:dd/MM HH:mm}.", dumps.Count, watchdog, dumps.Max(f => f.LastWriteTime)),
                      L.T("Confirman que la gráfica se colgó. Si contactas con soporte del fabricante, adjunta el informe de esta página."),
                      dir, L.T("Abrir carpeta"));
        });

        progress(L.T("Revisando la tarjeta gráfica y su driver"));
        Add(r, () =>
        {
            var (_, o) = Shell.PowerShell(
                "Get-CimInstance Win32_VideoController | ForEach-Object { \"$($_.Name)|$($_.DriverVersion)|$(if($_.DriverDate){$_.DriverDate.ToString('yyyy-MM-dd')})|$($_.Status)|$($_.ConfigManagerErrorCode)\" }", 60_000);
            var gpus = o.Split('\n').Select(l => l.Trim().Split('|')).Where(p => p.Length == 5 && p[0].Length > 0).ToList();
            foreach (var g in gpus) r.Gpus.Add(L.F("{0} · driver {1} ({2})", g[0], g[1], g[2].Length > 0 ? g[2] : L.T("fecha desconocida")));
            if (gpus.Count == 0) return new(Severity.Info, L.T("Tarjeta gráfica"), L.T("No se pudo leer la información de la GPU."));
            if (gpus.Any(g => g[0].Contains("Basic Display", StringComparison.OrdinalIgnoreCase) || g[0].Contains("Básico", StringComparison.OrdinalIgnoreCase)))
                return new(Severity.Bad, L.T("La gráfica funciona sin driver"), L.T("Windows usa el «Adaptador de pantalla básico de Microsoft»."),
                    L.T("Instala el driver de NVIDIA, AMD o Intel desde su web o desde Drivers."), "nav:drivers", L.T("Ir a Drivers"));
            var broken = gpus.Where(g => g[4] != "0" && g[4].Length > 0).ToList();
            if (broken.Count > 0)
                return new(Severity.Bad, L.T("La gráfica tiene un problema de dispositivo"), L.F("{0}: código de error {1} en el Administrador de dispositivos.", broken[0][0], broken[0][4]),
                    L.T("Reinstala el driver. Si persiste, prueba la gráfica en otra ranura o equipo."), "devmgmt.msc", L.T("Administrador de dispositivos"));
            var old = gpus.Where(g => DateTime.TryParse(g[2], out var d) && d < DateTime.Now.AddMonths(-12)).ToList();
            return old.Count > 0
                ? new(Severity.Warn, L.T("Driver de la gráfica antiguo"), string.Join(" · ", old.Select(g => $"{g[0]}: {g[2]}")),
                      L.T("Los drivers de más de un año suelen tener fallos ya corregidos. Descarga el último de la web del fabricante."), "nav:drivers", L.T("Ir a Drivers"))
                : new(Severity.Ok, L.T("Driver de la gráfica reciente"), string.Join(" · ", gpus.Select(g => $"{g[0]} ({g[2]})")));
        });
        bool nvidia = r.Gpus.Any(g => g.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase));

        progress(L.T("Revisando tus pantallas y la conexión"));
        bool hdmiHighHz = false;
        Add(r, () =>
        {
            var mons = Display.Monitors();
            foreach (var m in mons) r.Monitors.Add($"{m.Title} · {m.Mode} · {(m.Internal ? L.T("interna") : m.Connection)}{(m.HdrOn ? " · HDR" : "")}");
            if (mons.Count == 0) return new(Severity.Info, L.T("Pantallas"), L.T("No se pudo leer la configuración de pantallas."));
            hdmiHighHz = mons.Any(m => m.Connection == "HDMI" && (m.Hz >= 120 || m.Width >= 3840));
            var hdr = mons.Where(m => m.HdrOn).ToList();
            if (hdmiHighHz)
                return new(Severity.Warn, L.T("HDMI con mucho ancho de banda"),
                    string.Join(" · ", mons.Where(m => m.Connection == "HDMI").Select(m => $"{m.Name}: {m.Mode}")),
                    L.T("A 120 Hz o más (o en 4K) un cable HDMI que no es «Ultra High Speed» pierde la señal un instante: justo un pantallazo negro. Usa DisplayPort o un cable certificado, o baja un poco los Hz para probar."));
            if (hdr.Count > 0)
                return new(Severity.Info, L.T("HDR activado"), string.Join(" · ", hdr.Select(m => m.Name)),
                    L.T("Si los cortes empezaron al activar HDR, desactívalo para probar: algunos monitores renegocian la señal al cambiar de contenido."));
            return new(Severity.Ok, L.F("{0} pantalla{1} conectada{2}", mons.Count, mons.Count > 1 ? "s" : "", mons.Count > 1 ? "s" : ""), string.Join(" · ", r.Monitors));
        });

        progress(L.T("Revisando ajustes que causan parpadeos"));
        Add(r, () =>
        {
            using var lm = Reg.Base("HKLM");
            using var k = lm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\Dwm");
            bool mpoOff = k?.GetValue("OverlayTestMode") is int v && v == 5;
            if (mpoOff) return new(Severity.Ok, L.T("MPO desactivado"), L.T("Multi-Plane Overlay está desactivado (OverlayTestMode = 5)."));
            bool flickers = tdr + dwm + gpuErr > 0;
            return new(flickers && nvidia ? Severity.Warn : Severity.Info, L.T("Multi-Plane Overlay (MPO) activado"),
                L.T("Es una función del escritorio de Windows que con algunos drivers (sobre todo NVIDIA y varios monitores) provoca parpadeos negros."),
                L.T("Desactivarlo es inofensivo y suele quitar el parpadeo. Requiere reiniciar."), "tweak:perf_mpo_off", L.T("Desactivar MPO"));
        });

        Add(r, () =>
        {
            long aspm = Power.GetAc("501a4d13-42af-4429-9fd1-a8218c268e20", "ee12f906-d277-404b-b6da-e5fa1a576df5");
            return aspm == 0
                ? new(Severity.Ok, L.T("Ahorro de energía PCIe desactivado"), L.T("La gráfica no entra en modos de bajo consumo del bus con el equipo enchufado."))
                : new(Severity.Info, L.T("Ahorro de energía PCIe activo"), L.F("Administración de energía del estado de vínculo: {0}.", aspm == 1 ? L.T("moderada") : L.T("máxima")),
                      L.T("En algunos equipos la gráfica tarda en despertar y la pantalla se va a negro un instante. Desactívalo para probar."),
                      "tweak:cpu_pcie_aspm_off", L.T("Desactivar ASPM"));
        });

        Add(r, () =>
        {
            using var lm = Reg.Base("HKLM");
            using var k = lm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
            var level = k?.GetValue("TdrLevel") as int?;
            var delay = k?.GetValue("TdrDelay") as int?;
            if (level == 0)
                return new(Severity.Warn, L.T("La recuperación del driver está desactivada"), L.T("TdrLevel = 0: si la GPU se cuelga, el equipo se queda congelado en vez de recuperarse."),
                    L.T("Borra el valor TdrLevel de HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers salvo que te lo haya pedido un desarrollador."));
            return delay is > 2
                ? new(Severity.Info, L.T("Tiempo de espera del driver ampliado"), L.F("TdrDelay = {0} s (por defecto 2 s). Oculta cuelgues cortos pero no los arregla.", delay))
                : new(Severity.Ok, L.T("Recuperación del driver normal"), L.T("Windows reinicia la GPU si se cuelga más de 2 segundos (valor por defecto)."));
        });

        Add(r, () =>
        {
            using var lm = Reg.Base("HKLM");
            using var k = lm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
            bool hags = k?.GetValue("HwSchMode") is int v && v == 2;
            return hags && tdr > 0
                ? new(Severity.Info, L.T("Programación de GPU acelerada por hardware activada"),
                      L.T("Con algunos drivers coincide con reinicios del driver."), L.T("Prueba a desactivarla en Configuración de gráficos y reinicia."),
                      "ms-settings:display-advancedgraphics", L.T("Configuración de gráficos"))
                : new(Severity.Ok, L.T("Programación de GPU por hardware"), hags ? L.T("Activada, sin problemas asociados.") : L.T("Desactivada."));
        });

        // ---------- Veredicto ----------
        if (bsodVideo > 0 || tdr >= 3 || gpuErr >= 5)
        {
            r.Level = Severity.Bad;
            r.Verdict = L.T("La tarjeta gráfica se cuelga y Windows la reinicia");
            r.VerdictDetail = L.T("Cada pantallazo negro coincide con un reinicio del driver de la GPU. El cable y el monitor no son la causa.");
            r.Steps.Add(L.T("Instala el último driver de la gráfica (mejor una instalación limpia)."));
            r.Steps.Add(L.T("Quita overclock, undervolt o perfiles de MSI Afterburner y similares."));
            r.Steps.Add(L.T("Vigila la temperatura de la GPU y limpia el polvo del equipo."));
            if (nvidia) r.Steps.Add(L.T("Desactiva MPO (botón en la lista) y reinicia."));
            r.Steps.Add(L.T("Si sigue: revisa la fuente de alimentación y que los cables PCIe de la gráfica estén bien conectados."));
        }
        else if (tdr + gpuErr + dwm > 0)
        {
            r.Level = Severity.Warn;
            r.Verdict = dwm > tdr + gpuErr ? L.T("El escritorio de Windows se reinicia de vez en cuando") : L.T("El driver de la gráfica falla de vez en cuando");
            r.VerdictDetail = L.T("Windows registró algunos fallos de vídeo. Compara sus horas con los pantallazos que hayas visto, o usa la vigilancia en vivo para confirmarlo.");
            r.Steps.Add(L.T("Actualiza el driver de la gráfica."));
            r.Steps.Add(L.T("Desactiva MPO y reinicia: es la solución más habitual a los parpadeos negros."));
            r.Steps.Add(L.T("Cierra overlays (Discord, GeForce Experience, Afterburner…) y comprueba si se repite."));
        }
        else
        {
            r.Level = hdmiHighHz ? Severity.Warn : Severity.Info;
            r.Verdict = L.T("Windows no registró ningún fallo de vídeo: apunta a la señal");
            r.VerdictDetail = L.T("Cuando el driver o el escritorio fallan, Windows lo anota. Si la pantalla se va a negro y no hay nada, el corte suele estar entre la gráfica y el monitor.");
            r.Steps.Add(L.T("Prueba otro cable (DisplayPort, o HDMI «Ultra High Speed» certificado) y otro puerto de la gráfica."));
            r.Steps.Add(L.T("Desactiva FreeSync / G-Sync / Adaptive Sync en el menú del monitor para probar."));
            r.Steps.Add(L.T("Baja la frecuencia un escalón (por ejemplo de 165 a 144 Hz) y comprueba si desaparece."));
            r.Steps.Add(L.T("En el menú del monitor, desactiva la detección automática de entrada y el ahorro de energía."));
            r.Steps.Add(L.T("Activa «Vigilar en vivo» y pulsa «Pasó ahora» cuando ocurra para confirmarlo."));
        }

        Log.Write(L.F("Pantalla: análisis de {0} días · {1} reinicios del driver · {2} errores GPU · {3} cierres de DWM · veredicto: {4}", days, tdr, gpuErr, dwm, r.Verdict));
        r.Findings.Sort((a, b) => b.Level.CompareTo(a.Level));
        return r;
    }

    static void Add(VideoReport r, Func<VideoFinding> f)
    {
        try { r.Findings.Add(f()); }
        catch (Exception ex) { r.Findings.Add(new(Severity.Info, L.T("Comprobación no disponible"), ex.Message)); Log.Warn(L.T("Pantalla: ") + ex.Message); }
    }

    /// <summary>Explica qué pasó alrededor de un momento marcado por el usuario.</summary>
    public static (Severity Level, string Title, string Detail) ExplainMark(DateTime mark, IEnumerable<VideoEvent> events)
    {
        var near = events.Where(e => e.Kind != VideoKind.Mark && e.At >= mark.AddSeconds(-90) && e.At <= mark.AddSeconds(30)).ToList();
        if (near.Any(e => e.Kind is VideoKind.Tdr or VideoKind.Bsod))
            return (Severity.Bad, L.T("Causa: la gráfica se colgó y el driver se reinició"),
                    L.T("Justo en ese momento Windows reinició el driver de la GPU. Revisa driver, overclock y temperatura."));
        if (near.Any(e => e.Kind == VideoKind.GpuDriver))
            return (Severity.Bad, L.T("Causa: error del driver de la gráfica"), near.First(e => e.Kind == VideoKind.GpuDriver).Title);
        if (near.Any(e => e.Kind == VideoKind.Dwm))
            return (Severity.Warn, L.T("Causa: el escritorio de Windows (DWM) se reinició"), L.T("Prueba a desactivar MPO y a cerrar overlays."));
        if (near.Any(e => e.Kind == VideoKind.DisplayChange))
            return (Severity.Warn, L.T("Causa: el monitor se desconectó y reconectó"),
                    L.T("Windows vio la pantalla desaparecer y volver: cable, puerto, ahorro de energía del monitor o HDMI sin ancho de banda suficiente."));
        return (Severity.Info, L.T("Windows no vio nada: el corte fue en la señal"),
                L.T("Ni el driver ni el escritorio fallaron. Casi seguro es el cable, el puerto o el propio monitor (FreeSync/G-Sync, overdrive, Hz)."));
    }
}

/// <summary>Vigila en vivo los eventos de vídeo y los cambios de pantalla mientras está activo.</summary>
public sealed class VideoWatcher : IDisposable
{
    readonly List<EventLogWatcher> _watchers = new();
    int _monitorCount = MonitorCount();
    public event Action<VideoEvent>? Detected;
    public DateTime Started { get; } = DateTime.Now;

    public VideoWatcher()
    {
        // EventLogWatcher no admite timediff: mismas consultas sin filtro de tiempo.
        foreach (var (log, xpath) in new[] { ("System", VideoDiag.SystemXPath(null)), ("Application", VideoDiag.AppXPath(null)) })
        {
            try
            {
                var w = new EventLogWatcher(new EventLogQuery(log, PathType.LogName, xpath));
                w.EventRecordWritten += (_, e) =>
                {
                    if (e.EventRecord is null) return;
                    using var rec = e.EventRecord;
                    var ev = VideoDiag.Classify(rec);
                    if (ev is not null) Detected?.Invoke(ev);
                };
                w.Enabled = true;
                _watchers.Add(w);
            }
            catch (Exception ex) { Log.Warn(L.F("Pantalla: no se pudo vigilar {0}: {1}", log, ex.Message)); }
        }
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);
    static int MonitorCount() => GetSystemMetrics(80); // SM_CMONITORS

    void OnDisplayChanged(object? sender, EventArgs e)
    {
        int now = MonitorCount();
        string detail = now != _monitorCount ? L.F("Pantallas conectadas: {0} → {1}", _monitorCount, now) : L.T("Resolución, frecuencia o reconexión del monitor");
        _monitorCount = now;
        Detected?.Invoke(new VideoEvent(DateTime.Now, VideoKind.DisplayChange, "Windows", L.T("Cambió la configuración de pantalla"), detail));
    }

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        foreach (var w in _watchers) { try { w.Enabled = false; w.Dispose(); } catch { } }
        _watchers.Clear();
    }
}

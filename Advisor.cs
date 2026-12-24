using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace WinPulse;

/// <summary>Últimos resultados de diagnósticos y análisis, guardados para que los consejos sobrevivan a cerrar la app.</summary>
public sealed class Insights
{
    public sealed class StoredReport
    {
        public DateTime At { get; set; }
        public string Title { get; set; } = "";
        public Severity Level { get; set; }
        public string Verdict { get; set; } = "";
        public List<DiagResult> Findings { get; set; } = new();
    }

    public DateTime? DiagAt { get; set; }
    public List<DiagResult> Diag { get; set; } = new();
    public Dictionary<string, StoredReport> Analyses { get; set; } = new();
    public DateTime? DriversAt { get; set; }
    public int DriverUpdates { get; set; }
    public int DriverProblems { get; set; }
    public int DriversOld { get; set; }
    public DateTime? UpgradesAt { get; set; }
    public int Upgrades { get; set; }
    public DateTime? RestorePointAt { get; set; }
    public DateTime? RestoreCheckedAt { get; set; }
    public DateTime? CheckedAt { get; set; }
    public DateTime? AppsAt { get; set; }
    public int AppsRecommended { get; set; }
    public List<string> Dismissed { get; set; } = new();

    static string FilePath => Path.Combine(TweakEngine.DataDir, "insights.json");

    public static Insights Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<Insights>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })); }
        catch { }
    }

    public void StoreAnalysis(string kind, AnalysisReport r)
    {
        Analyses[kind] = new StoredReport
        {
            At = DateTime.Now, Title = r.Title, Level = r.Level, Verdict = r.Verdict,
            Findings = r.Findings.Where(f => f.Level is Severity.Warn or Severity.Bad).ToList()
        };
        Save();
    }
}

/// <summary>Un consejo concreto, con su gravedad, de dónde sale y qué hacer.</summary>
public sealed class Tip
{
    public string Id { get; init; } = "";
    public Severity Level { get; init; }
    public string Category { get; init; } = "";
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Advice { get; init; } = "";
    public string Source { get; init; } = "";
    public string ActionText { get; init; } = "";
    /// <summary>nav:sección · reboot · tool:clean · tool:restore</summary>
    public string Action { get; init; } = "";

    public string Glyph => Category switch
    {
        "reinicio" => "", "disco" => "", "memoria" => "", "inicio" => "",
        "ajustes" => "", "diagnostico" => "", "red" => "", "drivers" => "",
        "programas" => "", "seguridad" => "", "rendimiento" => "", "copia" => "", _ => ""
    };
    public Brush Fg => Level switch { Severity.Bad => Palette.HighFg, Severity.Warn => Palette.MediumFg, Severity.Ok => Palette.BasicFg, _ => Palette.Native };
    public Brush Bg => Level switch { Severity.Bad => Palette.HighBg, Severity.Warn => Palette.MediumBg, Severity.Ok => Palette.BasicBg, _ => Palette.NativeBg };
    public string LevelText => Level switch { Severity.Bad => L.T("Importante"), Severity.Warn => L.T("Recomendado"), Severity.Ok => L.T("Bien"), _ => L.T("Sugerencia") };
    public Visibility AdviceVisibility => Advice.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ActionVisibility => Action.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SourceVisibility => Source.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>Hábito de mantenimiento y si se está cumpliendo.</summary>
public sealed class Habit
{
    public string Title { get; init; } = "";
    public string Status { get; init; } = "";
    public bool? Ok { get; init; }
    public string Mark => Ok switch { true => "✓", false => "!", _ => "–" };
    public Brush Fg => Ok switch { true => Palette.BasicFg, false => Palette.MediumFg, _ => Palette.Idle };
    public Brush Bg => Ok switch { true => Palette.BasicBg, false => Palette.MediumBg, _ => Palette.IdleBg };
}

/// <summary>Estado actual del equipo que el asesor necesita (todo son lecturas rápidas, sin análisis).</summary>
public sealed record AdvisorInput(
    double Uptime, double DiskFreePct, double DiskFreeGb, double RamPct, int StartupEnabled,
    bool RebootPending, int RebootCount, string ProfileName, string ProfileKey, double ProfileCoverage,
    int NextLevelMissing, string NextLevelName, int ProfileMissing, int TotalTweaks, int ActiveTweaks);

public static class Advisor
{
    static string Ago(DateTime at)
    {
        var d = DateTime.Now - at;
        if (d.TotalMinutes < 2) return L.T("ahora mismo");
        if (d.TotalHours < 1) return L.F("hace {0} min", (int)d.TotalMinutes);
        if (d.TotalDays < 1) return L.F("hace {0} h", (int)d.TotalHours);
        if (d.TotalDays < 2) return L.T("ayer");
        return L.F("hace {0} días", (int)d.TotalDays);
    }

    static readonly Dictionary<string, (string Name, string Nav)> AnalysisInfo = new()
    {
        ["ping"] = (L.T("Latencia de red"), "analisis"), ["dns"] = ("DNS", "analisis"),
        ["stutter"] = (L.T("Microtirones"), "analisis"), ["slow"] = (L.T("¿Por qué va lento?"), "analisis"),
        ["display"] = (L.T("Pantalla y gráficos"), "analisis")
    };

    public static List<Tip> Build(AdvisorInput s, Insights ins)
    {
        var t = new List<Tip>();

        // --- Reinicio ---
        if (s.RebootPending)
            t.Add(new Tip { Id = "reboot", Level = Severity.Warn, Category = "reinicio", Title = L.F("Reinicia para completar {0} {1}", s.RebootCount, s.RebootCount == 1 ? L.T("cambio") : L.T("cambios")),
                Detail = L.T("Hay ajustes o drivers que Windows solo aplica al arrancar. Hasta entonces no notarás su efecto."),
                ActionText = L.T("Ver cambios"), Action = "reboot" });
        else if (s.Uptime >= 7)
            t.Add(new Tip { Id = "uptime", Level = s.Uptime >= 14 ? Severity.Warn : Severity.Info, Category = "reinicio",
                Title = L.F("Llevas {0} días sin reiniciar", (int)s.Uptime),
                Detail = L.T("Con el tiempo se acumulan memoria ocupada, procesos colgados y actualizaciones a medio instalar."),
                Advice = L.T("Reinicia (no «Apagar»: con el inicio rápido apagar no limpia la sesión). Una vez por semana es suficiente.") });

        // --- Disco ---
        if (s.DiskFreePct < 10)
            t.Add(new Tip { Id = "disk", Level = Severity.Bad, Category = "disco", Title = L.F("El disco del sistema está casi lleno ({0:0} GB libres)", s.DiskFreeGb),
                Detail = L.F("Solo queda un {0:0} % libre. Por debajo del 10 % Windows se ralentiza y las actualizaciones pueden fallar.", s.DiskFreePct),
                Advice = L.T("Limpia temporales y vacía la papelera; después desinstala juegos o programas que no uses."), ActionText = L.T("Limpiar temporales"), Action = "tool:clean" });
        else if (s.DiskFreePct < 20)
            t.Add(new Tip { Id = "disk", Level = Severity.Info, Category = "disco", Title = L.F("Queda poco espacio en el disco ({0:0} % libre)", s.DiskFreePct),
                Detail = L.T("Conviene mantener al menos un 20 % libre para que el SSD rinda bien y haya sitio para actualizaciones."),
                ActionText = L.T("Limpiar temporales"), Action = "tool:clean" });

        // --- Memoria ---
        if (s.RamPct >= 85)
            t.Add(new Tip { Id = "ram", Level = Severity.Warn, Category = "memoria", Title = L.F("La memoria RAM va al {0:0} %", s.RamPct),
                Detail = L.T("Cuando la RAM se llena Windows usa el disco como memoria y todo va a tirones."),
                Advice = L.T("Cierra pestañas y programas que no uses. El análisis «¿Por qué va lento?» te dice qué la ocupa."),
                ActionText = L.T("Analizar"), Action = "analysis:slow" });

        // --- Programas de inicio ---
        if (s.StartupEnabled >= 8)
            t.Add(new Tip { Id = "startup", Level = s.StartupEnabled >= 12 ? Severity.Warn : Severity.Info, Category = "inicio",
                Title = L.F("{0} programas arrancan con Windows", s.StartupEnabled),
                Detail = L.T("Cada uno retrasa el arranque y ocupa memoria aunque no lo uses."),
                Advice = L.T("Desactiva los que no necesites nada más encender (chat, lanzadores de juegos, actualizadores)."), ActionText = L.T("Revisar"), Action = "nav:arranque" });

        // --- Ajustes / perfil ---
        if (s.ProfileKey is "basic" or "medium" or "high" && s.ProfileMissing > 0)
            t.Add(new Tip { Id = "profile-missing", Level = Severity.Info, Category = "ajustes",
                Title = L.F("Faltan {0} ajustes de tu perfil {1}", s.ProfileMissing, s.ProfileName),
                Detail = L.F("Tienes aplicado el {0:P0} del perfil. Completarlo da el resultado para el que está pensado.", s.ProfileCoverage),
                ActionText = L.T("Ver perfiles"), Action = "nav:inicio" });
        if (s.NextLevelMissing > 0 && s.ProfileKey is "basic" or "none")
            t.Add(new Tip { Id = "profile-next", Level = Severity.Info, Category = "ajustes",
                Title = L.F("Puedes subir al perfil {0}", s.NextLevelName),
                Detail = L.F("{0} ajustes más de rendimiento, red y energía. Todos se pueden deshacer.", s.NextLevelMissing),
                ActionText = L.T("Ver perfiles"), Action = "nav:inicio" });

        // --- Diagnóstico ---
        if (ins.DiagAt is not { } dAt)
            t.Add(new Tip { Id = "diag-never", Level = Severity.Info, Category = "diagnostico", Title = L.T("Aún no has hecho un diagnóstico"),
                Detail = L.T("Revisa en unos segundos el disco, la memoria, los errores del sistema, los drivers y la seguridad."),
                ActionText = L.T("Ir a Diagnóstico"), Action = "nav:diagnostico" });
        else
        {
            foreach (var d in ins.Diag.Where(d => d.Level is Severity.Warn or Severity.Bad))
                t.Add(new Tip { Id = "diag:" + d.Title, Level = d.Level, Category = "diagnostico", Title = d.Title, Detail = d.Detail,
                    Advice = d.Advice ?? "", Source = L.T("Diagnóstico · ") + Ago(dAt), ActionText = L.T("Ver diagnóstico"), Action = "nav:diagnostico" });
            if ((DateTime.Now - dAt).TotalDays > 14)
                t.Add(new Tip { Id = "diag-old", Level = Severity.Info, Category = "diagnostico", Title = L.T("Repite el diagnóstico"),
                    Detail = L.F("El último fue {0}. Hazlo cada dos semanas para detectar problemas pronto.", Ago(dAt)), ActionText = L.T("Ir a Diagnóstico"), Action = "nav:diagnostico" });
        }

        // --- Análisis ---
        foreach (var (kind, r) in ins.Analyses)
        {
            var (name, nav) = AnalysisInfo.TryGetValue(kind, out var v) ? v : (r.Title, "analisis");
            foreach (var f in r.Findings)
                t.Add(new Tip { Id = $"an:{kind}:{f.Title}", Level = f.Level, Category = kind is "ping" or "dns" ? "red" : "rendimiento",
                    Title = f.Title, Detail = f.Detail, Advice = f.Advice ?? "", Source = $"{name} · {Ago(r.At)}", ActionText = L.T("Repetir análisis"), Action = "analysis:" + kind });
        }
        if (!ins.Analyses.ContainsKey("stutter"))
            t.Add(new Tip { Id = "an-stutter", Level = Severity.Info, Category = "rendimiento", Title = L.T("Comprueba si tu PC tiene microtirones"),
                Detail = L.T("En 15 segundos mide si Windows y los drivers responden a tiempo. Es la causa típica de tirones en juegos y audio."),
                ActionText = L.T("Analizar"), Action = "analysis:stutter" });
        if (!ins.Analyses.ContainsKey("display"))
            t.Add(new Tip { Id = "an-display", Level = Severity.Info, Category = "rendimiento", Title = L.T("Revisa tus pantallas y tu gráfica"),
                Detail = L.T("Comprueba si tus monitores van a todos los Hz que admiten, si usan su resolución nativa y cómo aprovechar mejor la GPU."),
                ActionText = L.T("Analizar"), Action = "analysis:display" });
        if (!ins.Analyses.ContainsKey("ping"))
            t.Add(new Tip { Id = "an-ping", Level = Severity.Info, Category = "red", Title = L.T("Mide la calidad de tu conexión"),
                Detail = L.T("Ping, estabilidad y si tu red se satura al descargar (bufferbloat). Útil si juegas online o haces videollamadas."),
                ActionText = L.T("Analizar"), Action = "analysis:ping" });

        // --- Drivers ---
        if (ins.DriversAt is not { } drAt || (DateTime.Now - drAt).TotalDays > 30)
            t.Add(new Tip { Id = "drv-check", Level = Severity.Info, Category = "drivers",
                Title = ins.DriversAt is null ? L.T("Revisa tus drivers") : L.T("Vuelve a revisar tus drivers"),
                Detail = L.T("Los drivers de gráficos, red y sonido influyen mucho en el rendimiento y la estabilidad."),
                ActionText = L.T("Ir a Drivers"), Action = "nav:drivers" });
        else
        {
            if (ins.DriverProblems > 0)
                t.Add(new Tip { Id = "drv-problems", Level = Severity.Bad, Category = "drivers", Title = L.F("{0} {1} problemas", ins.DriverProblems, ins.DriverProblems == 1 ? L.T("dispositivo tiene") : L.T("dispositivos tienen")),
                    Detail = L.T("Un dispositivo con error o sin driver puede dejar de funcionar o causar cuelgues."), Source = L.T("Drivers · ") + Ago(drAt),
                    ActionText = L.T("Ver drivers"), Action = "nav:drivers" });
            if (ins.DriverUpdates > 0)
                t.Add(new Tip { Id = "drv-updates", Level = Severity.Warn, Category = "drivers", Title = $"{ins.DriverUpdates} {(ins.DriverUpdates == 1 ? L.T("driver nuevo disponible") : L.T("drivers nuevos disponibles"))}",
                    Detail = L.T("Son oficiales de Windows Update. WinRaptor ya descarta los que serían más antiguos que los tuyos."), Source = L.T("Drivers · ") + Ago(drAt),
                    ActionText = L.T("Instalar"), Action = "nav:drivers" });
            if (ins.DriversOld > 0)
                t.Add(new Tip { Id = "drv-old", Level = Severity.Info, Category = "drivers", Title = L.F("{0} drivers importantes tienen más de 3 años", ins.DriversOld),
                    Detail = L.T("Si Windows Update no los actualiza, la web del fabricante suele tener versiones más nuevas."), Source = L.T("Drivers · ") + Ago(drAt),
                    ActionText = L.T("Ver drivers"), Action = "nav:drivers" });
        }

        // --- Programas ---
        if (ins.UpgradesAt is { } upAt && ins.Upgrades > 0)
            t.Add(new Tip { Id = "upgrades", Level = ins.Upgrades >= 5 ? Severity.Warn : Severity.Info, Category = "programas",
                Title = L.F("{0} programas tienen versión nueva", ins.Upgrades), Detail = L.T("Las versiones nuevas corrigen fallos de seguridad y de rendimiento."),
                Source = L.T("Actualizar programas · ") + Ago(upAt), ActionText = L.T("Actualizar"), Action = "nav:programas" });
        else if (ins.UpgradesAt is not { } u2 || (DateTime.Now - u2).TotalDays > 14)
            t.Add(new Tip { Id = "upgrades-check", Level = Severity.Info, Category = "programas", Title = L.T("Comprueba si tus programas están al día"),
                Detail = L.T("WinRaptor busca versiones nuevas de todo lo instalado con winget."), ActionText = L.T("Ir a Actualizar programas"), Action = "nav:programas" });

        // --- Apps innecesarias ---
        if (ins.AppsAt is not null && ins.AppsRecommended > 0)
            t.Add(new Tip { Id = "apps", Level = Severity.Info, Category = "programas", Title = L.F("Puedes quitar {0} apps innecesarias", ins.AppsRecommended),
                Detail = L.T("Apps de serie y de publicidad que no usas: ocupan espacio y algunas se actualizan o ejecutan en segundo plano."),
                ActionText = L.T("Ver apps"), Action = "nav:apps" });

        // --- Punto de restauración ---
        if (ins.RestoreCheckedAt is not null && (ins.RestorePointAt is not { } rp || (DateTime.Now - rp).TotalDays > 30))
            t.Add(new Tip { Id = "restore", Level = Severity.Info, Category = "copia",
                Title = ins.RestorePointAt is null ? L.T("No tienes ningún punto de restauración") : L.T("Tu último punto de restauración es antiguo"),
                Detail = L.T("Permite volver atrás si una actualización de Windows o un driver da problemas."),
                ActionText = L.T("Crear ahora"), Action = "tool:restore" });

        return t.Where(x => !ins.Dismissed.Contains(x.Id))
                .OrderByDescending(x => x.Level).ThenBy(x => x.Category).ToList();
    }

    /// <summary>Nota de 0 a 100: resta por cada problema según su gravedad.</summary>
    public static int Score(List<Tip> tips) =>
        Math.Clamp(100 - tips.Sum(x => x.Level switch { Severity.Bad => 15, Severity.Warn => 7, Severity.Info => 1, _ => 0 }), 0, 100);

    public static List<Habit> Habits(AdvisorInput s, Insights ins)
    {
        bool? Fresh(DateTime? at, int days) => at is null ? false : (DateTime.Now - at.Value).TotalDays <= days;
        string When(DateTime? at) => at is null ? L.T("nunca") : Ago(at.Value);
        return new()
        {
            new() { Title = L.T("Reiniciar al menos una vez por semana"), Ok = s.Uptime < 7, Status = L.F("encendido desde hace {0}", s.Uptime < 1 ? L.T("menos de un día") : L.F("{0} días", (int)s.Uptime)) },
            new() { Title = L.T("Mantener un 20 % del disco libre"), Ok = s.DiskFreePct >= 20, Status = L.F("{0:0} % libre ({1:0} GB)", s.DiskFreePct, s.DiskFreeGb) },
            new() { Title = L.T("Pocos programas al arrancar (menos de 8)"), Ok = s.StartupEnabled < 8, Status = L.F("{0} activos", s.StartupEnabled) },
            new() { Title = L.T("Diagnóstico cada dos semanas"), Ok = Fresh(ins.DiagAt, 14), Status = L.T("último: ") + When(ins.DiagAt) },
            new() { Title = L.T("Revisar drivers cada mes"), Ok = Fresh(ins.DriversAt, 30), Status = L.T("última revisión: ") + When(ins.DriversAt) },
            new() { Title = L.T("Programas actualizados"), Ok = ins.UpgradesAt is null ? null : ins.Upgrades == 0 && Fresh(ins.UpgradesAt, 14) == true,
                    Status = ins.UpgradesAt is null ? L.T("sin comprobar") : ins.Upgrades == 0 ? L.T("todo al día · ") + When(ins.UpgradesAt) : L.F("{0} pendientes", ins.Upgrades) },
            new() { Title = L.T("Punto de restauración reciente"), Ok = ins.RestoreCheckedAt is null ? null : Fresh(ins.RestorePointAt, 30),
                    Status = ins.RestoreCheckedAt is null ? L.T("sin comprobar (pulsa «Revisar mi PC»)") : L.T("último: ") + When(ins.RestorePointAt) },
        };
    }
}

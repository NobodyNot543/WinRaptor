using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace WinPulse;

// Sección «Problemas de pantalla» y controles del registro de actividad.
public partial class MainWindow
{
    // ---------- Problemas de pantalla ----------

    VideoReport? _videoReport;
    int _videoDays = 30;
    VideoWatcher? _videoWatcher;
    readonly ObservableCollection<VideoEventVM> _liveEvents = new();
    readonly List<VideoEvent> _liveRaw = new();
    HwndSource? _hotkeySource;
    const int MarkHotkeyId = 0xB10D;

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    async void RunVideo_Click(object sender, RoutedEventArgs e)
    {
        VideoReport? report = null;
        await RunBusy(L.T("Analizando la pantalla…"), async progress =>
        {
            progress(L.T("Buscando reinicios del driver, errores de la GPU y cortes de señal"));
            report = await Task.Run(() => VideoDiag.Run(_videoDays, progress));
        });
        if (report is null) return;
        _videoReport = report;
        ShowVideoReport(report);
    }

    void ShowVideoReport(VideoReport r)
    {
        VideoVerdictCard.Visibility = Visibility.Visible;
        VideoVerdict.Text = r.Verdict;
        VideoVerdictDetail.Text = r.VerdictDetail;
        VideoSteps.ItemsSource = r.Steps.Select((s, i) => $"{i + 1}. {s}").ToList();
        var vm = new VideoFindingVM(new VideoFinding(r.Level, "", ""));
        VideoVerdictIcon.Text = vm.Glyph;
        VideoVerdictIcon.Foreground = vm.IconFg;
        VideoVerdictIconBg.Background = vm.IconBg;

        VideoFindingsLabel.Visibility = Visibility.Visible;
        VideoFindings.ItemsSource = r.Findings.Select(f => new VideoFindingVM(f)).ToList();
        VideoEventsLabel.Visibility = Visibility.Visible;
        VideoEventsLabel.Text = r.Events.Count == 0
            ? L.F("HISTORIAL DE EVENTOS DE VÍDEO · NINGUNO EN {0} DÍAS", r.Days)
            : L.F("HISTORIAL DE EVENTOS DE VÍDEO · {0} EN {1} DÍAS", r.Events.Count, r.Days);
        VideoEvents.ItemsSource = r.Events.Select(ev => new VideoEventVM(ev)).ToList();
        VideoExportBtn.IsEnabled = true;

        int bad = r.Findings.Count(f => f.Level == Severity.Bad), warn = r.Findings.Count(f => f.Level == Severity.Warn);
        VideoSummary.Text = L.F("Analizado {0:HH:mm} · últimos {1} días · {2} problemas · {3} avisos · {4} eventos de vídeo", r.At, r.Days, bad, warn, r.Events.Count);
        Motion.RevealChildren(VideoFindings, 40);
        VideoScroll.ScrollToTop();
    }

    void VideoDays_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string t } && int.TryParse(t, out var d)) _videoDays = d;
        UpdateVideoChips();
    }

    void UpdateVideoChips()
    {
        SetChip(_videoDays switch { 7 => VideoDays7, 90 => VideoDays90, _ => VideoDays30 }, VideoDays7, VideoDays30, VideoDays90);
        if (_videoReport is null && _videoWatcher is null && VideoSummary.Text.Length == 0)
            VideoSummary.Text = L.T("Pulsa «Analizar pantalla» para revisar lo que Windows registró. Si el problema aparece de vez en cuando, activa «Vigilar en vivo» y marca el momento cuando ocurra.");
    }

    void SetChip(Button active, params Button[] group)
    {
        foreach (var b in group)
            if (b == active) b.Style = (Style)FindResource("Primary");
            else b.ClearValue(StyleProperty);
    }

    void VideoWatch_Click(object sender, RoutedEventArgs e)
    {
        if (_videoWatcher is not null) { StopVideoWatch(); ShowToast(L.T("Vigilancia de pantalla detenida.")); return; }
        try
        {
            _videoWatcher = new VideoWatcher();
            _videoWatcher.Detected += ev => Dispatcher.BeginInvoke(() => OnLiveVideoEvent(ev));
        }
        catch (Exception ex)
        {
            Log.Error(L.T("Pantalla: no se pudo iniciar la vigilancia: ") + ex.Message);
            ShowToast(L.T("No se pudo iniciar la vigilancia: ") + ex.Message);
            return;
        }
        _liveEvents.Clear();
        _liveRaw.Clear();
        VideoLiveList.ItemsSource = _liveEvents;
        VideoLiveCard.Visibility = Visibility.Visible;
        VideoMarkCard.Visibility = Visibility.Collapsed;
        VideoMarkBtn.IsEnabled = true;
        VideoMarkBtn.Style = (Style)FindResource("Primary");
        VideoWatchText.Text = L.T("Detener vigilancia");
        bool hotkey = RegisterMarkHotkey();
        VideoLiveStatus.Text = L.F("Vigilando desde las {0:HH:mm}", _videoWatcher.Started) + (hotkey ? L.T(" · Ctrl+Mayús+F12 marca el momento") : L.T(" · el atajo Ctrl+Mayús+F12 lo usa otro programa"));
        Log.Write(L.T("Pantalla: vigilancia en vivo iniciada"));
        VideoScroll.ScrollToTop();
    }

    void StopVideoWatch()
    {
        if (_videoWatcher is null) return;
        _videoWatcher.Dispose();
        _videoWatcher = null;
        UnregisterMarkHotkey();
        VideoMarkBtn.IsEnabled = false;
        VideoMarkBtn.ClearValue(StyleProperty);
        VideoWatchText.Text = L.T("Vigilar en vivo");
        VideoLiveStatus.Text = L.F("Vigilancia detenida · {0} eventos detectados", _liveRaw.Count(x => x.Kind != VideoKind.Mark));
        Log.Write(L.T("Pantalla: vigilancia en vivo detenida"));
    }

    void OnLiveVideoEvent(VideoEvent ev)
    {
        _liveRaw.Add(ev);
        _liveEvents.Insert(0, new VideoEventVM(ev));
        while (_liveEvents.Count > 200) _liveEvents.RemoveAt(_liveEvents.Count - 1);
        if (ev.Kind != VideoKind.Mark)
        {
            Log.Warn(L.F("Pantalla: {0} · {1}{2}", ev.KindName, ev.Title, ev.Detail.Length > 0 ? " · " + ev.Detail : ""));
            // Si ya había un momento marcado hace poco, el evento puede llegar después: se vuelve a explicar.
            var lastMark = _liveRaw.LastOrDefault(x => x.Kind == VideoKind.Mark);
            if (lastMark is not null && (ev.At - lastMark.At).TotalSeconds is > -90 and < 30) ExplainLastMark();
        }
    }

    async void VideoMark_Click(object sender, RoutedEventArgs e) => await MarkVideoMomentAsync();

    async Task MarkVideoMomentAsync()
    {
        if (_videoWatcher is null) return;
        var mark = new VideoEvent(DateTime.Now, VideoKind.Mark, L.T("Tú"), L.T("Marcaste que la pantalla falló"), "");
        OnLiveVideoEvent(mark);
        Log.Write(L.T("Pantalla: el usuario marcó un fallo de pantalla"));
        VideoMarkCard.Visibility = Visibility.Visible;
        VideoMarkTitle.Text = L.F("Momento marcado a las {0:HH:mm:ss} · comprobando…", mark.At);
        VideoMarkDetail.Text = L.T("Windows tarda unos segundos en anotar los fallos del driver.");
        await Task.Delay(6000);
        ExplainLastMark();
        ShowToast(VideoMarkTitle.Text);
    }

    void ExplainLastMark()
    {
        var mark = _liveRaw.LastOrDefault(x => x.Kind == VideoKind.Mark);
        if (mark is null) return;
        // Junta lo visto en vivo con lo que haya en el registro alrededor del momento (por si el vigilante se perdió algo).
        var events = _liveRaw.ToList();
        try { events.AddRange(VideoDiag.ReadEvents(1, 50).Where(x => Math.Abs((x.At - mark.At).TotalMinutes) < 3)); } catch { }
        var (level, title, detail) = VideoDiag.ExplainMark(mark.At, events);
        VideoMarkTitle.Text = $"{mark.At:HH:mm:ss} · {title}";
        VideoMarkDetail.Text = detail;
        VideoMarkTitle.Foreground = new VideoFindingVM(new VideoFinding(level, "", "")).IconFg;
        Log.Write(level >= Severity.Warn ? LogLevel.Warn : LogLevel.Info, L.F("Pantalla: momento {0:HH:mm:ss} → {1}", mark.At, title));
    }

    bool RegisterMarkHotkey()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        _hotkeySource ??= HwndSource.FromHwnd(hwnd);
        _hotkeySource?.AddHook(HotkeyHook);
        // MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, VK_F12
        return RegisterHotKey(hwnd, MarkHotkeyId, 0x0002 | 0x0004 | 0x4000, 0x7B);
    }

    void UnregisterMarkHotkey()
    {
        UnregisterHotKey(new WindowInteropHelper(this).Handle, MarkHotkeyId);
        _hotkeySource?.RemoveHook(HotkeyHook);
    }

    IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_HOTKEY = 0x0312;
        if (msg == WM_HOTKEY && wParam.ToInt32() == MarkHotkeyId)
        {
            handled = true;
            System.Media.SystemSounds.Asterisk.Play(); // confirmación aunque estés en un juego a pantalla completa
            _ = MarkVideoMomentAsync();
        }
        return IntPtr.Zero;
    }

    void VideoExport_Click(object sender, RoutedEventArgs e)
    {
        if (_videoReport is null) return;
        var text = new StringBuilder(_videoReport.ToText());
        if (_liveRaw.Count > 0)
        {
            text.AppendLine().AppendLine(L.T("Vigilancia en vivo:"));
            foreach (var ev in _liveRaw) text.AppendLine($"  {ev.At:dd/MM/yyyy HH:mm:ss}  {ev.KindName,-22} {ev.Title}{(ev.Detail.Length > 0 ? " — " + ev.Detail : "")}");
        }
        SaveToDesktop($"WinRaptor-pantalla-{DateTime.Now:yyyyMMdd-HHmm}.txt", text.ToString());
    }

    async void VideoAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: VideoFindingVM vm } || vm.F.Action is not { } action) return;
        try
        {
            if (action.StartsWith("nav:")) { NavList.SelectedItem = _nav.FirstOrDefault(n => n.Key == action[4..]); return; }
            if (action.StartsWith("tweak:"))
            {
                var t = _all.FirstOrDefault(v => v.T.Id == action[6..]);
                if (t is null) { ShowToast(L.T("Ese ajuste no está disponible en esta versión.")); return; }
                if (t.IsApplied) { ShowToast(L.F("«{0}» ya está aplicado.", t.Title)); return; }
                await ApplyTweaksAsync(new List<TweakVM> { t });
                return;
            }
            if (Directory.Exists(action)) { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{action}\"") { UseShellExecute = true }); return; }
            Shortcuts.Open(action);
        }
        catch (Exception ex) { Log.Error(L.F("Pantalla: no se pudo abrir {0}: {1}", action, ex.Message)); ShowToast(L.T("No se pudo abrir: ") + ex.Message); }
    }

    void SaveToDesktop(string fileName, string content)
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), fileName);
            File.WriteAllText(path, content, new UTF8Encoding(true));
            Log.Write(L.T("Informe guardado: ") + path);
            ShowToast(L.F("Guardado en el Escritorio: {0}", fileName));
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error(L.T("No se pudo guardar el informe: ") + ex.Message); ShowToast(L.T("No se pudo guardar: ") + ex.Message); }
    }

    // ---------- Registro de actividad ----------

    bool _logAllHistory;
    string _logLevel = "all";

    bool LogPasses(LogLevel level, string text)
    {
        if (_logLevel == "warn" && level == LogLevel.Info) return false;
        if (_logLevel == "error" && level != LogLevel.Error) return false;
        var q = LogSearch.Text.Trim();
        return q.Length == 0 || text.Contains(q, StringComparison.CurrentCultureIgnoreCase);
    }

    static LogLevel LevelOf(string fileLine) =>
        fileLine.Contains("] ERROR: ") ? LogLevel.Error
        : fileLine.Contains("] AVISO: ") ? LogLevel.Warn
        : Log.LevelOf(fileLine[(fileLine.IndexOf("] ", StringComparison.Ordinal) + 2)..]);

    void OnLogLine(LogLine line)
    {
        if (_logAllHistory || !LogPasses(line.Level, line.Text)) return;
        LogBox.AppendText(line.Text + Environment.NewLine);
        LogBox.ScrollToEnd();
    }

    void RenderLog()
    {
        SetChip(_logAllHistory ? LogScopeAll : LogScopeSession, LogScopeSession, LogScopeAll);
        SetChip(_logLevel switch { "warn" => LogLevelWarn, "error" => LogLevelError, _ => LogLevelAll }, LogLevelAll, LogLevelWarn, LogLevelError);
        List<string> lines;
        int errors, warns;
        if (_logAllHistory)
        {
            var all = Log.Tail(4000).Select(l => (Level: LevelOf(l), Text: l)).ToList();
            errors = all.Count(x => x.Level == LogLevel.Error);
            warns = all.Count(x => x.Level == LogLevel.Warn);
            lines = all.Where(x => LogPasses(x.Level, x.Text)).Select(x => x.Text).ToList();
        }
        else
        {
            var all = Log.Session;
            errors = all.Count(x => x.Level == LogLevel.Error);
            warns = all.Count(x => x.Level == LogLevel.Warn);
            lines = all.Where(x => LogPasses(x.Level, x.Text)).Select(x => x.Text).ToList();
        }
        LogBox.Text = lines.Count == 0 ? L.T("(nada que mostrar con este filtro)") : string.Join(Environment.NewLine, lines) + Environment.NewLine;
        LogBox.ScrollToEnd();
        LogCount.Text = L.F("{0} líneas · {1} errores · {2} avisos", lines.Count, errors, warns);
    }

    void LogScope_Click(object sender, RoutedEventArgs e)
    {
        _logAllHistory = sender is Button { Tag: "all" };
        RenderLog();
    }

    void LogLevel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string t }) _logLevel = t;
        RenderLog();
    }

    void LogSearch_Changed(object sender, TextChangedEventArgs e)
    {
        LogSearchHint.Visibility = LogSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (IsLoaded) RenderLog();
    }

    void LogCopy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(LogBox.Text); ShowToast(L.T("Registro copiado al portapapeles.")); }
        catch (Exception ex) { ShowToast(L.T("No se pudo copiar: ") + ex.Message); }
    }

    void LogFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{TweakEngine.DataDir}\"") { UseShellExecute = true }); }
        catch (Exception ex) { ShowToast(L.T("No se pudo abrir la carpeta: ") + ex.Message); }
    }

    async void SupportReport_Click(object sender, RoutedEventArgs e)
    {
        string text = "";
        await RunBusy(L.T("Preparando el informe para soporte…"), async progress =>
        {
            progress(L.T("Reuniendo datos del equipo, diagnósticos y registro"));
            var diag = _insights.Diag;
            var video = _videoReport;
            text = await Task.Run(() =>
            {
                var sb = new StringBuilder();
                sb.AppendLine(L.F("WinRaptor {0} · Informe para soporte · {1:dd/MM/yyyy HH:mm}", typeof(MainWindow).Assembly.GetName().Version?.ToString(3), DateTime.Now));
                sb.AppendLine(new string('=', 64));
                try
                {
                    var i = SystemTools.SystemInfo();
                    sb.AppendLine(L.F("Sistema: {0} · {1}", i.Os, i.Build));
                    sb.AppendLine(L.F("CPU: {0} · {1}", i.Cpu, i.Threads));
                    sb.AppendLine(L.F("RAM: {0} ({1:0} %) · Disco: {2} · Encendido: {3}", i.Ram, i.RamPct, i.Disk, i.Uptime));
                }
                catch (Exception ex) { sb.AppendLine(L.T("Sistema: no disponible (") + ex.Message + ")"); }
                sb.AppendLine(L.F("Ajustes aplicados: {0} de {1}", _all.Count(v => v.IsApplied), _all.Count));

                sb.AppendLine().AppendLine(diag.Count == 0 ? L.T("Diagnóstico: no se ha ejecutado.") : L.F("Diagnóstico ({0:dd/MM HH:mm}):", _insights.DiagAt));
                foreach (var d in diag) sb.AppendLine($"  [{VideoDiag.LevelName(d.Level)}] {d.Title}: {d.Detail}");

                sb.AppendLine();
                sb.AppendLine(video is null ? L.T("Problemas de pantalla: no se ha analizado.") : video.ToText());

                sb.AppendLine().AppendLine(L.T("Registro de actividad (últimas 800 líneas):"));
                foreach (var l in Log.Tail(800)) sb.AppendLine("  " + l);
                return sb.ToString();
            });
        });
        if (text.Length > 0) SaveToDesktop($"WinRaptor-soporte-{DateTime.Now:yyyyMMdd-HHmm}.txt", text);
    }
}

using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using SharpHook.Data;
using Velopack;

namespace PoeAncientsPriceHelper;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private Market.MarketService? _market;
    private Market.MarketViewModel? _marketVm;

    private readonly AppConfig _config;
    private PriceRepository? _repo;
    private IconCache? _icons;
    private ScanEngine? _engine;
    // Rumour helper: bundled data + a dedicated capture backend, plus the WORLD-gated auto-detect loop
    // (#35). Created once on load; the loop runs in the background (idle off the Atlas map).
    private RumourRepository? _rumours;
    private RumourScanner? _rumourScanner;
    private IScreenCaptureBackend? _rumourCapture;
    private RumourScanEngine? _rumourEngine;
    // Ritual chime helper (test branch): a dedicated capture backend + scanner, the always-watching
    // counter loop, and the chime player. Created once on load, independent of the price repo/icons.
    private RitualScanner? _ritualScanner;
    private IScreenCaptureBackend? _ritualCapture;
    private RitualScanEngine? _ritualEngine;
    private RitualChime? _ritualChime;
    // 15s cap so a stalled poe.ninja/poecdn connection can't hang a whole fetch cycle for the
    // default 100s. Per-fetch cancellation (shutdown) is handled inside PriceRepository.
    // HTTP/2 + compression enabled for faster parallel fetches (5 concurrent requests multiplexed
    // over a single connection instead of 5 separate TCP handshakes).
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        MaxConnectionsPerServer = 4,
        // Happy Eyeballs (#16): race IPv4/IPv6 connects so a dead IPv6 path (Starlink/CGNAT) falls
        // back to IPv4 in a fraction of a second instead of stalling out the 15s timeout below.
        ConnectCallback = static (context, ct) => HappyEyeballs.ConnectAsync(context.DnsEndPoint, ct)
    })
    {
        Timeout = TimeSpan.FromSeconds(15),
        DefaultRequestVersion = HttpVersion.Version20,
        DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
    };
    private bool _loading;
    // Reentrancy guard for LeagueBox_SelectionChanged → StartupAsync (rapid league changes could
    // otherwise overlap and dispose repo/icons mid-fetch).
    private bool _startingUp;
    private bool _pricesReady;   // false while StartupAsync replaces the repo/icons the scanner depends on

    // Minimize-to-tray (#2). The window hides to a tray icon on minimize and restores from it; the X
    // button still fully exits. Scanning is independent of this window, so it keeps running in the tray.
    private System.Windows.Forms.NotifyIcon? _trayIcon;

    // The hotkeys (Debug, Calibrate, Ritual area) live on the App-level SharpHook hook and are
    // user-configurable — no Win32 RegisterHotKey here anymore.

    public MainWindow()
    {
        _config = ConfigStore.Load();
        App.SetUiLanguage(_config.UiLanguage);
        InitializeComponent();
        var build = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        VersionLabel.Text = ThaiUpdates.VersionLabel(build?.InformationalVersion);
        Loaded += OnLoaded;
        StateChanged += OnStateChanged;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppPaths.LogActivity($"app started {VersionLabel.Text} debug={App.DebugMode} calibrated={_config.IsCalibrated}");
        PopulateFields();
        InitMarket();
        // When already running in debug mode the relaunch is pointless — repurpose the link to open the
        // folder the logs land in. App.DebugMode is settled by now (it's set in App.OnStartup, before the
        // window's Loaded fires).
        if (App.DebugMode)
        {
            DiagnosticsLink.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "OpenLogs");
            DiagnosticsLink.SetResourceReference(ToolTipProperty, "LogsTip");
        }
        // Price service outages should not prevent app updates.
        _updateTimer.Tick += (_, _) => _ = CheckForUpdatesAsync();
        _updateTimer.Start();
        _ = CheckForUpdatesAsync();
        await StartupAsync();
        InitRumourHelper();
        InitRitualHelper();
        InitCampaign();
        // With a calibrated region and the option enabled, drop straight to the tray, so the user just
        // opens the app and it runs. Skipped under --debug (keep the window and console visible for troubleshooting) and
        // when not calibrated (the user has to calibrate first, so the window must stay up for input).
        // Also skipped when the selected OCR is unavailable: the window stays up with the instructions.
        bool ocrReady = _engine is not null || IsOcrReady();
        if (_config.AutoStart && _config.IsCalibrated && !App.DebugMode && ocrReady)
            WindowState = WindowState.Minimized;   // stays on the taskbar; OnStateChanged adds the tray icon
        if (!ocrReady) ShowOcrMissingMessage();
    }

    private readonly System.Windows.Threading.DispatcherTimer _updateTimer = new()
    {
        Interval = TimeSpan.FromMinutes(30)
    };
    private UpdateManager? _updateManager;
    private UpdateInfo? _stagedUpdate;
    // Never overlap a slow download with the next timer tick.
    private int _updateCheckInFlight;

    private async Task CheckForUpdatesAsync()
    {
        if (_stagedUpdate is not null) return;
        if (Interlocked.Exchange(ref _updateCheckInFlight, 1) == 1) return;
        try
        {
            var mgr = ThaiUpdates.Create(ThaiUpdates.Source());
            if (!mgr.IsInstalled || mgr.AppId != ThaiUpdates.PackageId || mgr.CurrentVersion is not { } current)
                return; // plain dotnet publish and unpackaged development builds
            AppPaths.LogUpdate($"checking Thai releases from {current}");
            var info = await mgr.CheckForUpdatesAsync();
            if (info is null) { AppPaths.LogUpdate("no update available"); return; }
            if (!ThaiUpdates.Accepts(info.TargetFullRelease, current))
            {
                AppPaths.LogUpdate("ignored unexpected package or version");
                return;
            }

            AppPaths.LogUpdate($"found v{info.TargetFullRelease.Version}; downloading…");
            await mgr.DownloadUpdatesAsync(info);   // stage now so applying is instant
            _updateManager = mgr;
            _stagedUpdate = info;
            App.PendingUpdateManager = mgr;   // App.OnExit reads these — MainWindow is already gone by then
            App.PendingUpdate = info;
            AppPaths.LogUpdate($"staged v{info.TargetFullRelease.Version} — ready to apply");

            ShowUpdateLink();
        }
        catch (Exception ex) { AppPaths.LogUpdate($"check failed: {ex.GetType().Name}: {ex.Message}"); }
        finally { Interlocked.Exchange(ref _updateCheckInFlight, 0); }
    }

    private void ShowUpdateLink()
    {
        if (_stagedUpdate is not { } update) return;
        UpdateLink.Text = UiText.Format("UpdateReady", update.TargetFullRelease.Version);
        UpdateLink.Visibility = Visibility.Visible;
    }

    private void CreditsLink_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        new CreditsWindow { Owner = this }.ShowDialog();
    }

    private void UpdateLink_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => ApplyUpdateNow();

    // "Diagnostics" link. In a normal run it offers to restart with --debug so the user can capture
    // scan_log.txt / debug_ocr.png for a bug report (the old debug.cmd no longer ships with the Velopack
    // build). When already running in debug mode it instead opens the folder those files land in.
    private void DiagnosticsLink_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (App.DebugMode) { OpenDataFolder(); return; }

        var choice = System.Windows.MessageBox.Show(this,
            UiText.Get("DebugQuestion"),
            UiText.Get("Diagnostics"), System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Question);
        if (choice != System.Windows.MessageBoxResult.OK) return;

        if (App.RelaunchWithDebug())
            Close();   // routes through Window_Closing for a clean shutdown; the new --debug copy takes over
        else
            System.Windows.MessageBox.Show(this,
                UiText.Get("DebugError"),
                UiText.Get("Diagnostics"), System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
    }

    private void OpenDataFolder()
    {
        try
        {
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(AppPaths.DataDir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Diagnostics] open data folder failed: {ex.Message}");
        }
    }

    // Apply the already-staged update and relaunch into the new version. Invoked by the "Update now"
    // link. Closing normally uses the existing apply-on-exit path.
    internal void ApplyUpdateNow()
    {
        if (_updateManager is null || _stagedUpdate is null) return;
        try
        {
            AppPaths.LogUpdate($"applying v{_stagedUpdate.TargetFullRelease.Version} + restart (Update now)");
            _updateManager.ApplyUpdatesAndRestart(_stagedUpdate);   // instant — already staged
        }
        catch (Exception ex)
        {
            AppPaths.LogUpdate($"apply-now failed: {ex.GetType().Name}: {ex.Message}");
            Console.Error.WriteLine($"[Update] apply failed: {ex.Message}");
        }
    }

    private void PopulateFields()
    {
        _loading = true;
        LeagueBox.ItemsSource = _config.AvailableLeagues;
        LeagueBox.SelectedItem = _config.AvailableLeagues.Contains(_config.LeagueName)
            ? _config.LeagueName
            : _config.AvailableLeagues.FirstOrDefault();
        // Arm the global hook with the persisted bindings. The keybind UI lives in the Settings
        // window now, but the hook must be armed at startup so the hotkeys work before it's ever opened.
        App.SetDebugChord(HotkeyBinding.ParseChord(_config.DebugHotkey, HotkeyBinding.DefaultDebug));
        App.SetCalibrateChord(HotkeyBinding.ParseChord(_config.CalibrateHotkey, HotkeyBinding.DefaultCalibrate));
        App.SetRitualCalibrateChord(HotkeyBinding.ParseChord(_config.RitualCalibrateHotkey, HotkeyBinding.DefaultRitualCalibrate));
        App.SetIconScanChord(HotkeyBinding.ParseChord(_config.IconScanHotkey, HotkeyBinding.DefaultIconScan));
        App.SetCraftChord(HotkeyBinding.ParseChord(_config.CraftHotkey, HotkeyBinding.DefaultCraft));
        UpdateRegionLabel();
        ThemePresets.Apply(ThemePresets.Resolve(_config.Theme));
        _loading = false;
    }

    // Opens the modal Settings window. It edits the same _config instance and persists each change, so
    // little needs syncing back here: theme is applied app-wide live and hotkey rebinds re-arm the hook.
    // The capture mode, OCR recognizer/translator and scroll tracking are chosen once when the scanner
    // starts, so a change to any of them restarts it.
    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var uiLanguage = _config.UiLanguage;
        var before = (_config.GameLanguage, _config.ScrollTrackingEnabled, _config.CaptureBackend);
        new SettingsWindow(_config, RefreshRumourDataAsync) { Owner = this }.ShowDialog();
        if (before != (_config.GameLanguage, _config.ScrollTrackingEnabled, _config.CaptureBackend))
            RestartScanning("settings changed");
        RefreshHotkeyList();
        if (uiLanguage != _config.UiLanguage)
        {
            ShowUpdateLink();
            UpdateScanStatus();
            UpdateRegionLabel();
            if (_showingStalePrices) ShowStaleStatus();
            else if (_repo is { ItemCount: > 0 })
                UpdateStatusLabel();
            if (_trayIcon?.ContextMenuStrip is { } menu)
            {
                menu.Items[0].Text = UiText.Get("TrayShow");
                menu.Items[1].Text = UiText.Get("TrayExit");
            }
        }
    }

    // Opens the bundled HTML guide (docs\README.html, shipped next to the exe) in the default browser.
    // Falls back to the online README if the local copy is somehow missing.
    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        var local = System.IO.Path.Combine(AppContext.BaseDirectory, "docs", App.ThaiUi ? "README.th.html" : "README.html");
        var target = System.IO.File.Exists(local)
            ? local
            : "https://github.com/Thevi99/-poe2-toolkit#readme";
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Help] failed to open guide: {ex.Message}");
        }
    }

    // "Refresh from sheet" (#37): pull the latest rumour CSV, cache it, and swap it into the running
    // scanner so it applies live. On failure the existing data is kept; the result message is shown in
    // Settings.
    internal async Task<RumourRefreshResult> RefreshRumourDataAsync()
    {
        InitRumourHelper();
        var result = await RumourRefresher.RefreshAsync(_http);
        if (result is { Success: true, Repository: not null })
            _rumourScanner?.UseData(result.Repository);   // null without an OCR pack; the cached data loads next launch
        return result;
    }

    private void UpdateRegionLabel()
    {
        RegionLabel.Text = _config.IsCalibrated
            ? $"x={_config.RegionX} y={_config.RegionY} {_config.RegionWidth}×{_config.RegionHeight}"
            : UiText.Get("Uncalibrated");
    }

    private async Task StartupAsync()
    {
        _showingStalePrices = false;
        StatusLabel.Foreground = StatusNormalBrush;
        StatusLabel.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "Fetching");
        _pricesReady = false;
        UpdateScanStatus();

        // Stop the scanner before disposing the repo/icons it depends on (league change, initial load).
        // Otherwise a running ScanEngine keeps referencing the OLD repo (stale prices) and icons
        // (disposed IconCache → crashes/stale icons).
        StopScanning();

        _repo?.Dispose();
        _icons?.Dispose();

        _repo = new PriceRepository(_http);
        _repo.PricesUpdated += OnPricesUpdated;   // keep the "last fetch" label live on each refresh
        _repo.FetchFailed += OnFetchFailed;       // flag a failed fetch (red/amber) in the status label
        _icons = new IconCache(_http);

        await Task.WhenAll(
            _repo.InitialFetchAsync(_config),
            _icons.LoadAsync());

        _repo.StartAutoRefresh(_config);

        UpdateStatusLabel();
        _pricesReady = true;
        EnsureScanning(explainOcr: false);   // OnLoaded explains a missing OCR pack once at launch
    }

    // The 30-min background refresh fires on a thread-pool thread — marshal to the UI thread
    // before touching the label. (Previously the label was set once at startup and never updated,
    // so it stayed frozen at the launch-time fetch even though prices kept refreshing.)
    private void OnPricesUpdated()
    {
        Dispatcher.BeginInvoke(UpdateStatusLabel);
    }

    // Status-label colors: normal (matches the XAML default), amber when a refresh failed but prices
    // from an earlier fetch are still showing, red when no prices have ever loaded.
    private static readonly System.Windows.Media.Brush StatusNormalBrush = FrozenBrush(0x99, 0x99, 0x99);
    private static readonly System.Windows.Media.Brush StatusStaleBrush = FrozenBrush(0xE0, 0xB0, 0x60);
    private static readonly System.Windows.Media.Brush StatusFailBrush = FrozenBrush(0xFF, 0x55, 0x55);

    private static System.Windows.Media.Brush FrozenBrush(byte r, byte g, byte b)
    {
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private bool _showingStalePrices;

    private void UpdateStatusLabel()
    {
        if (_repo is null) return;
        _showingStalePrices = false;
        // Called after a fetch completes (initial load + each successful refresh). If we still have no
        // prices, the fetch failed — show the red state (the repo is retrying every 30s) rather than a
        // misleading "0 items loaded". This also avoids a successful-path call clobbering the failure.
        if (_repo.ItemCount == 0)
        {
            StatusLabel.Foreground = StatusFailBrush;
            StatusLabel.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "FetchFailed");
            return;
        }
        string fetched = _repo.LastFetchedAt is { } t ? t.ToString("MMM d HH:mm") : UiText.Get("Never");
        StatusLabel.Foreground = StatusNormalBrush;
        StatusLabel.Text = UiText.Format("Fetched", _repo.ItemCount, fetched);
    }

    private void ShowStaleStatus()
    {
        _showingStalePrices = true;
        var fetched = _repo?.LastFetchedAt is { } at ? at.ToString("MMM d HH:mm") : UiText.Get("Earlier");
        StatusLabel.Foreground = StatusStaleBrush;
        StatusLabel.Text = UiText.Format("Stale", fetched);
    }

    // A fetch failed (network error or 0 items). Prices already loaded from a prior fetch are kept, so
    // distinguish "couldn't refresh, still showing the last set" (amber) from "never got any" (red).
    // The repository retries every 30s until it succeeds, when OnPricesUpdated restores the normal label.
    private void OnFetchFailed()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_repo is null) return;
            if (_repo.ItemCount > 0)
            {
                ShowStaleStatus();
            }
            else
            {
                UpdateStatusLabel();
            }
        });
    }

    private void DonateButton_Click(object sender, RoutedEventArgs e)
    {
        const string url = "https://www.paypal.com/donate/?business=pedro.levi.magic%40gmail.com&currency_code=USD&item_name=PoeAncientsPriceHelper";
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Donate] failed to open browser: {ex.Message}");
        }
    }

    // internal so the App-level hook (configurable Calibrate key) can trigger it too.
    internal void RunCalibration()
    {
        // The scan loop pauses itself while the picker is open and resumes on its own if it is cancelled.
        var rect = CalibrationOverlay.RunOnStaThread();
        if (rect is null) return;
        _config.RegionRect = rect.Value;
        ConfigStore.Save(_config);
        UpdateRegionLabel();
        // Restart rather than just resume: the overlay window is created for one region (and one monitor),
        // so without this prices would keep being drawn next to the old area.
        RestartScanning("area calibrated");
    }

    private void CalibrateButton_Click(object sender, RoutedEventArgs e) => RunCalibration();

    // Ritual region calibration (test branch). Drag a box over the ritual "N/M" tribute counter; the
    // rect is saved in absolute physical px (like RegionRect) and the always-watching loop reads it live.
    // internal so the F6 App hook can trigger it too. Instruction text points the user at the counter.
    internal void RunRitualCalibration()
    {
        var rect = CalibrationOverlay.RunOnStaThread(
            UiText.Get("OverlayRitual"));
        if (rect is null) return;
        _config.RitualRegionRect = rect.Value;
        ConfigStore.Save(_config);
    }

    // The OCR reader for the two helpers: the Windows profile/English recognizer, or the game language's
    // when that is the only pack installed. Null when there is none at all, in which case the helpers
    // stay off instead of taking the whole app down at launch (#72, #75).
    private OcrScanner? CreateHelperOcr() =>
        OcrScanner.IsAvailable() ? new OcrScanner()
        : OcrScanner.IsAvailable(_config.GameLanguage) ? new OcrScanner(gameLanguage: _config.GameLanguage)
        : null;

    // Creates the ritual helper (dedicated capture backend + scanner + chime) and starts the counter
    // loop. Idempotent and independent of the price repo/icons, so it's created once on load and never
    // torn down on a league change. The loop reads config live each tick (enabled + region), so toggling
    // the feature or re-calibrating the region in Settings takes effect without a restart.
    private void InitRitualHelper()
    {
        if (_ritualScanner is not null || CreateHelperOcr() is not { } ocr) return;
        _ritualCapture = CreateCaptureBackend();
        _ritualScanner = new RitualScanner(_ritualCapture, ocr);
        _ritualChime = new RitualChime(() => _config.RitualChimePath, RitualDiag.Log);
        _ritualEngine = new RitualScanEngine(
            _ritualScanner, _ritualChime,
            () => _config.RitualHelperEnabled,
            () => _config.IsRitualCalibrated ? _config.RitualRegionRect : (System.Drawing.Rectangle?)null);
        _ritualEngine.Start();
    }

    // Creates the rumour helper (bundled data + dedicated capture backend + scanner) and starts the
    // WORLD-gated auto-detect loop (#35). Idempotent and independent of the price repo/icons, so it is
    // created once on load and not torn down on a league change.
    private void InitRumourHelper()
    {
        if (_rumourScanner is not null || CreateHelperOcr() is not { } ocr) return;
        _rumours = RumourRepository.Load();   // refreshed cache if present, else bundled snapshot
        _rumourCapture = CreateCaptureBackend();
        _rumourScanner = new RumourScanner(_rumourCapture, ocr, _rumours);
        _rumourEngine = new RumourScanEngine(_rumourScanner, RumourScreen,
            () => _config.RumourHelperEnabled, () => _config.RumourScanIntervalMs, ManualWorldRegion);
        _rumourEngine.Start();
    }

    // The screen the rumour loop watches: the monitor PoE runs on (derived from the calibrated price
    // region when available), else the primary monitor.
    // The manual WORLD gate region (#45), or null to let the loop auto-detect it. Read live each gate
    // tick, so toggling auto-detect or re-marking the region in Settings takes effect without a restart.
    private System.Drawing.Rectangle? ManualWorldRegion() =>
        !_config.RumourWorldAutoDetect && _config.HasManualWorldRegion ? _config.RumourWorldRect : null;

    private System.Drawing.Rectangle RumourScreen() =>
        _config.IsCalibrated
            ? System.Windows.Forms.Screen.FromRectangle(_config.RegionRect).Bounds
            : (System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080));

    // Debug-only one-shot rumour read (#34 spine): detect the Island Rumours panel now and show the
    // ratings next to it. Wired to F8 via the App hook under --debug; the auto-detect loop (#35) is the
    // real interaction. Capture + OCR run off the UI thread.
    internal void RunRumourScanOnce()
    {
        InitRumourHelper();
        if (_rumourScanner is not { } scanner) return;   // no OCR pack installed
        var screen = RumourScreen();
        Task.Run(() =>
        {
            try
            {
                var result = scanner.ReadOnce(screen);
                if (result is { Rows.Count: > 0 })
                    RumourOverlayManager.Show(result.Rows, result.PanelBounds);
                else
                    RumourOverlayManager.HideNow();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[Rumour] scan failed: {ex.Message}");
            }
        });
    }

    // Selects the screen-capture backend based on config. "GDI" forces legacy BitBlt;
    // "Auto"/"WGC" use Windows Graphics Capture (GPU) with built-in GDI fallback per call.
    private IScreenCaptureBackend CreateCaptureBackend() =>
        _config.CaptureBackend == "GDI"
            ? new GdiScreenCaptureBackend()
            : new WgcScreenCaptureBackend();

    private bool IsRussianClient => _config.GameLanguage is "ru" or "ru-RU";

    // The Thai price panel uses bundled OpenThai. Other clients need Windows OCR.
    private bool IsOcrReady()
    {
        if (PricePanelScanner.IsThai(_config.GameLanguage))
        {
            try
            {
                if (!NameTranslator.ForLanguage("th").HasEntries)
                    throw new InvalidDataException("locales/th.json");
                using var probe = PricePanelScanner.Create("th");
                return true;
            }
            catch (Exception ex)
            {
                AppPaths.LogActivity($"Thai OCR unavailable: {ex.Message}");
                return false;
            }
        }
        if (!OcrScanner.IsAvailable(_config.GameLanguage)) return false;
        if (!IsRussianClient) return true;
        try { return Windows.Media.Ocr.OcrEngine.IsLanguageSupported(new Windows.Globalization.Language("ru-RU")); }
        catch { return false; }
    }

    private void ShowOcrMissingMessage()
    {
        if (OcrPackHelp.InstallCommand(_config.GameLanguage) is not { } command)
        {
            System.Windows.MessageBox.Show(this, UiText.Get("ThaiOcrMissing"),
                UiText.Get("GameLanguage"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!IsRussianClient)
        {
            var message = App.ThaiUi ? UiText.Format("WindowsOcrHelp", command) : OcrPackHelp.Message(command);
            var choice = System.Windows.MessageBox.Show(this, message,
                UiText.Get("WindowsOcrTitle"), MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (choice != MessageBoxResult.OK) return;
            // Another program can hold the clipboard open; the command is also readable in the message.
            try { System.Windows.Clipboard.SetText(command); }
            catch (Exception ex) { Console.Error.WriteLine($"[OCR] copy failed: {ex.Message}"); }
            return;
        }
        System.Windows.MessageBox.Show(
            "В Windows не установлен русский модуль распознавания текста (OCR).\n\n" +
            "Откройте PowerShell от имени администратора и выполните:\n" +
            "Add-WindowsCapability -Online -Name Language.OCR~~~ru-RU~0.0.1.0\n\n" +
            "После установки перезапустите программу. Язык самой Windows менять не нужно.",
            "Нужен русский OCR", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // Scanning has no on/off switch: it runs whenever it can (region calibrated, prices loaded, OCR pack
    // present) and the loop pauses itself while the game isn't in front or a region is being picked. This
    // starts it if it isn't running yet, and is a no-op otherwise. UI thread only.
    private void EnsureScanning(bool explainOcr)
    {
        bool ocrMissing = false;
        if (_engine is null && _pricesReady && _config.IsCalibrated && _repo is not null && _icons is not null)
        {
            ocrMissing = !IsOcrReady();
            if (ocrMissing)
            {
                // Never start a scanner that can't read anything.
                AppPaths.LogActivity($"scan not started: OCR unavailable for language={_config.GameLanguage}");
            }
            else
            {
                _engine = new ScanEngine(_config, _repo, _icons, CreateCaptureBackend());
                _engine.PausedForChanged += () => Dispatcher.BeginInvoke(UpdateScanStatus);
                _engine.Start();
            }
        }
        UpdateScanStatus();
        if (ocrMissing && explainOcr) ShowOcrMissingMessage();
    }

    private void StopScanning()
    {
        if (_engine is null) return;
        _engine.StopAndWait(TimeSpan.FromSeconds(2));
        _engine.Dispose();
        _engine = null;
        UpdateScanStatus();
    }

    private void RestartScanning(string why)
    {
        AppPaths.LogActivity($"scan restarting: {why}");
        StopScanning();
        EnsureScanning(explainOcr: true);
    }

    private void UpdateScanStatus()
    {
        ScanStatusLabel.Text = UiText.Get(ScanStatusKey());
        SideScanStatus.Text = ScanStatusLabel.Text;
        ScanDot.Fill = (System.Windows.Media.Brush)FindResource(_engine switch
        {
            { PausedFor: null } => "Ds.Up",
            not null => "Ds.Gold",
            _ when !_config.IsCalibrated || !_pricesReady => "Ds.TextFaint",
            _ => "Ds.Down",
        });
    }

    private string ScanStatusKey() => (_engine switch
        {
            { PausedFor: ScanEngine.PauseReason.Calibrating } => "ScanCalibrating",
            { PausedFor: ScanEngine.PauseReason.GameNotInFront } => "ScanWaitGame",
            not null => "ScanActive",
            _ when !_config.IsCalibrated => "ScanNeedRegion",
            _ when !_pricesReady => "ScanStarting",
            _ when PricePanelScanner.IsThai(_config.GameLanguage) => "ScanThaiMissing",
            _ => "ScanWindowsMissing",
        });

    // Minimize keeps the taskbar button (hiding the window made the app look like it had closed).
    // The tray icon is shown as well, as a second way back and for tray notifications.
    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized) return;
        EnsureTrayIcon();
        _trayIcon!.Visible = true;
    }

    private void EnsureTrayIcon()
    {
        if (_trayIcon is not null) return;
        var exe = Environment.ProcessPath;
        var icon = exe is not null
            ? System.Drawing.Icon.ExtractAssociatedIcon(exe)
            : System.Drawing.SystemIcons.Application;
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = icon,
            Text = "Poe Ancients Price Helper",
            Visible = false,
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add(UiText.Get("TrayShow"), null, (_, _) => RestoreFromTray());
        menu.Items.Add(UiText.Get("TrayExit"), null, (_, _) => ExitFromTray());
        _trayIcon.ContextMenuStrip = menu;
    }

    internal void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        if (_trayIcon is not null) _trayIcon.Visible = false;
    }

    private void ExitFromTray()
    {
        if (_trayIcon is not null) _trayIcon.Visible = false;
        Close();   // routes through Window_Closing for the normal shutdown/cleanup
    }

    // Live market tab: its own poe.ninja feed (all categories, sparklines, history) on a fast cadence.
    private void InitMarket()
    {
        if (_market is not null) return;
        // Brand accent for WPF-UI controls (checkboxes, focus rings, progress) instead of the Windows accent.
        Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply(System.Windows.Media.Color.FromRgb(0x7C, 0x9C, 0xFF), Wpf.Ui.Appearance.ApplicationTheme.Dark);
        LiveChartsCore.LiveCharts.Configure(c => LiveChartsCore.SkiaSharpView.ThemesExtensions.AddDarkTheme(c, null));
        _market = new Market.MarketService(_http);
        _marketVm = new Market.MarketViewModel(_config, _market, new Market.ItemImageCache(_http), Dispatcher);
        _marketVm.AlertRaised += OnMarketAlert;
        MarketPage.DataContext = _marketVm;
        AlertsToggle.IsChecked = _config.MarketAlertsEnabled;
        RefreshHotkeyList();
        _marketVm.Start(_config.LeagueName);
    }

    private void OnMarketAlert(string title, string body)
    {
        MarketPage.ShowToast(title, body);
        System.Media.SystemSounds.Asterisk.Play();
        // When the window is hidden in the tray (or behind the game) surface it as a Windows balloon too.
        if (!IsVisible || !IsActive)
        {
            EnsureTrayIcon();
            bool wasVisible = _trayIcon!.Visible;
            _trayIcon.Visible = true;
            _trayIcon.ShowBalloonTip(5000, title, body, System.Windows.Forms.ToolTipIcon.Info);
            if (!wasVisible && IsVisible) _trayIcon.Visible = false;
        }
    }

    private void AlertsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _market is null) return;
        _config.MarketAlertsEnabled = AlertsToggle.IsChecked == true;
        ConfigStore.Save(_config);
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (MarketPage is null || ScannerPage is null || CraftPage is null || ExpeditionPage is null || CampaignPage is null) return;
        MarketPage.Visibility = sender == NavMarket ? Visibility.Visible : Visibility.Collapsed;
        ScannerPage.Visibility = sender == NavScanner ? Visibility.Visible : Visibility.Collapsed;
        CraftPage.Visibility = sender == NavCraft ? Visibility.Visible : Visibility.Collapsed;
        ExpeditionPage.Visibility = sender == NavExpedition ? Visibility.Visible : Visibility.Collapsed;
        CampaignPage.Visibility = sender == NavCampaign ? Visibility.Visible : Visibility.Collapsed;
        if (sender == NavCraft) { EnsureCraft(); CraftPage.SyncPlan(); }
        if (sender == NavExpedition) EnsureExpedition();
        if (sender == NavCampaign) EnsureCampaign();
    }

    // ---- Campaign checklist ---------------------------------------------------------------------
    // The service starts with the window (reminders work without opening the page); the page binds lazily.
    private Campaign.CampaignService? _campaign;
    private bool _campaignReady;

    private void InitCampaign()
    {
        try { _campaign = new Campaign.CampaignService(_config, Campaign.CampaignData.Load()); }
        catch (Exception ex) { AppPaths.LogActivity($"campaign: start failed {ex.Message}"); }
    }

    private void EnsureCampaign()
    {
        if (_campaign is null) return;
        if (_campaignReady) { CampaignPage.OnShown(); return; }
        _campaignReady = true;
        CampaignPage.Init(_campaign, _config);
    }

    // ---- Expedition page -----------------------------------------------------------------------
    private bool _expeditionReady;

    private void EnsureExpedition()
    {
        if (_expeditionReady) { ExpeditionPage.OnShown(); return; }
        _expeditionReady = true;
        ExpeditionPage.Init(_config, EnsureCraft(), Crafting.ExpeditionData.Load(), () => _market?.Current);
    }

    // ---- Map crafting: Waystone / Precursor Tablet mod check -----------------------------------
    private Crafting.CraftService? _craft;
    private readonly System.Windows.Threading.DispatcherTimer _craftHideTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private DateTime _craftHideAt = DateTime.MaxValue;
    private System.Drawing.Point _craftCursor;
    private bool _craftBusy;

    private Crafting.CraftService EnsureCraft()
    {
        if (_craft is not null) return _craft;
        _craft = new Crafting.CraftService(() => _market?.Current);
        CraftPage.Init(_config, _craft);
        return _craft;
    }

    private string CraftHotkeyLabel() =>
        HotkeyBinding.Display(HotkeyBinding.ParseChord(_config.CraftHotkey, HotkeyBinding.DefaultCraft));

    // Hotkey: copy the hovered item from the game, evaluate it, and show the card next to the cursor.
    // Pressing it again while the card is up closes it.
    internal async void RunCraftCheck()
    {
        if (Crafting.CraftOverlayManager.IsShowing) { HideCraftCard(); return; }
        if (_craftBusy) return;
        if (!GameWindow.TryGet(out var gw) || !gw.IsForeground) return;   // only ever copy from the game
        _craftBusy = true;
        try
        {
            var craft = EnsureCraft();
            GetCursorPos(out var pt);
            _craftCursor = new System.Drawing.Point(pt.X, pt.Y);
            var text = await Crafting.ItemCopier.CopyHoveredItemAsync(_config.CraftAdvancedCopy);
            var item = Crafting.ItemText.Parse(text);
            bool thai = App.ThaiUi;
            if (item is null || !(item.IsWaystone || item.IsTablet))
            {
                string msg = item is null ? UiText.Get("CraftNoItem") : UiText.Format("CraftNotMap", item.BaseType);
                ShowCraftCard(new Crafting.CraftCard(UiText.Get("NavCraft"), msg, "?", System.Drawing.Color.Gray, "", [],
                    UiText.Get("CraftHowTo"), ""), TimeSpan.FromSeconds(4));
                return;
            }
            var eval = craft.Evaluate(item, _config);
            ShowCraftCard(craft.BuildCard(eval, thai, CraftHotkeyLabel()), TimeSpan.FromSeconds(Math.Clamp(_config.CraftCardSeconds, 3, 120)));
            CraftPage.ShowEvaluation(text!, eval);
            AppPaths.LogActivity($"craft check: {item.BaseType} T{item.Tier} {item.Rarity} mods={eval.Mods.Count} grade={eval.Grade}");
        }
        catch (Exception ex)
        {
            AppPaths.LogActivity($"craft check failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally { _craftBusy = false; }
    }

    private void ShowCraftCard(Crafting.CraftCard card, TimeSpan life)
    {
        Crafting.CraftOverlayManager.Present(card, _craftCursor);
        _craftHideAt = DateTime.Now + life;
        if (!_craftHideTimer.IsEnabled)
        {
            _craftHideTimer.Tick -= CraftHideTick;
            _craftHideTimer.Tick += CraftHideTick;
            _craftHideTimer.Start();
        }
    }

    private void HideCraftCard()
    {
        _craftHideTimer.Stop();
        Crafting.CraftOverlayManager.HideNow();
    }

    // The card must never linger over gameplay: hide on timeout or when the game loses focus.
    private void CraftHideTick(object? sender, EventArgs e)
    {
        if (!Crafting.CraftOverlayManager.IsShowing) { _craftHideTimer.Stop(); return; }
        bool gameFront = GameWindow.TryGet(out var g) && g.IsForeground;
        if (DateTime.Now >= _craftHideAt || !gameFront) HideCraftCard();
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);

    private void RefreshHotkeyList()
    {
        string K(string stored, Chord fallback) => HotkeyBinding.Display(HotkeyBinding.ParseChord(stored, fallback));
        HotkeyList.ItemsSource = new[]
        {
            new KeyValuePair<string, string>(K(_config.CalibrateHotkey, HotkeyBinding.DefaultCalibrate), UiText.Get("CalibrateKey")),
            new KeyValuePair<string, string>(K(_config.DebugHotkey, HotkeyBinding.DefaultDebug), UiText.Get("DebugKey")),
            new KeyValuePair<string, string>(K(_config.RitualCalibrateHotkey, HotkeyBinding.DefaultRitualCalibrate), UiText.Get("RitualKey")),
            new KeyValuePair<string, string>(K(_config.IconScanHotkey, HotkeyBinding.DefaultIconScan), UiText.Get("IconScanHint")),
            new KeyValuePair<string, string>(K(_config.CraftHotkey, HotkeyBinding.DefaultCraft), UiText.Get("CraftKeyDesc")),
            new KeyValuePair<string, string>("Ctrl + F", UiText.Get("MkSearch")),
        };
    }

    // ---- F7 icon scan: price every recognised slot of a Ritual / inventory / stash grid -------------
    // Ported from poe-price-check (Nokranger, MIT). Uses the live market snapshot for prices + icon art.
    private IconPrice.IconStore? _iconStore;
    private CancellationTokenSource? _iconScanCts;
    private bool _iconScanBusy;
    private readonly System.Windows.Threading.DispatcherTimer _iconHideTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private DateTime _iconHideAt = DateTime.MaxValue;

    internal void ToggleIconScan()
    {
        if (IconPrice.IconPriceOverlayManager.IsShowingResult) { HideIconOverlay(); return; }
        if (_iconScanBusy) return;
        _ = RunIconScanAsync();
    }

    private void HideIconOverlay()
    {
        _iconHideTimer.Stop();
        IconPrice.IconPriceOverlayManager.HideNow();
    }

    private void ShowIconStatus(System.Drawing.Rectangle area, string status, string detail, TimeSpan? autoHide = null)
    {
        IconPrice.IconPriceOverlayManager.Present(area, [], _config.DisplayCurrency, status, detail, _icons, isResult: false);
        _iconHideAt = autoHide is { } t ? DateTime.Now + t : DateTime.MaxValue;
        EnsureIconHideTimer();
    }

    private void EnsureIconHideTimer()
    {
        if (_iconHideTimer.IsEnabled) return;
        _iconHideTimer.Tick -= IconHideTick;
        _iconHideTimer.Tick += IconHideTick;
        _iconHideTimer.Start();
    }

    // Tags must never linger over gameplay: hide when the game loses focus, or when a status card expires.
    private void IconHideTick(object? sender, EventArgs e)
    {
        if (_iconScanBusy) return;
        bool gameFront = GameWindow.TryGet(out var g) && g.IsForeground;
        if (DateTime.Now >= _iconHideAt || (IconPrice.IconPriceOverlayManager.IsShowingResult && !gameFront))
            HideIconOverlay();
    }

    private async Task RunIconScanAsync()
    {
        _iconScanBusy = true;
        _iconScanCts = new CancellationTokenSource();
        var area = GameWindow.TryGet(out var gw) ? gw.ClientBounds
            : (System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080));
        try
        {
            if (_market?.Current is not { } snap)
            {
                ShowIconStatus(area, UiText.Get("IconNoPrices"), "", TimeSpan.FromSeconds(4));
                return;
            }
            // Capture first, before any status card is drawn over the game.
            var shot = await Task.Run(IconPrice.IconScan.Capture);
            var index = IconPrice.IconScan.BuildIndex(snap);
            _iconStore ??= new IconPrice.IconStore(_http);
            var started = DateTime.Now;
            var library = await _iconStore.LoadAsync(index.Keys, (done, total) => Dispatcher.BeginInvoke(() =>
                ShowIconStatus(area, UiText.Format("IconLoading", done, total), UiText.Get("IconLoadingHint"))),
                _iconScanCts.Token);
            if ((DateTime.Now - started).TotalSeconds > 1)
                ShowIconStatus(area, UiText.Get("IconScanning"), "");
            var result = await IconPrice.IconScan.ScanAsync(shot.Pixels, shot.Width, shot.Height, shot.Area, library, index);
            AppPaths.LogActivity($"icon scan: {result.Grids} grids, {result.Rows.Count} items, library {library.Count}");
            if (result.Rows.Count == 0)
            {
                ShowIconStatus(area, UiText.Get(result.Grids == 0 ? "IconNoGrid" : "IconNoItems"), UiText.Get("IconNoGridHint"),
                    TimeSpan.FromSeconds(5));
                return;
            }
            var cur = _config.DisplayCurrency;
            var total = result.Rows.Select(r => r.Price(cur)).Where(p => p is not null).Select(p => p!.Value).ToList();
            string key = UiText.Format("IconKeyHint", HotkeyBinding.Display(HotkeyBinding.ParseChord(_config.IconScanHotkey, HotkeyBinding.DefaultIconScan)));
            string detail = _iconStore.Failed > 0 ? key + " · " + UiText.Format("IconSomeFailed", _iconStore.Failed) : key;
            IconPrice.IconPriceOverlayManager.Present(result.Area, result.Rows, cur,
                UiText.Format("IconFound", result.Rows.Count), detail, _icons, isResult: true);
            _iconHideAt = DateTime.MaxValue;
            EnsureIconHideTimer();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppPaths.LogActivity($"icon scan failed: {ex.GetType().Name}: {ex.Message}");
            ShowIconStatus(area, UiText.Get("IconFailed"), ex.Message, TimeSpan.FromSeconds(5));
        }
        finally { _iconScanBusy = false; }
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        _updateTimer.Stop();
        _trayIcon?.Dispose();
        _engine?.StopAndWait(TimeSpan.FromSeconds(2));
        _engine?.Dispose();
        _rumourEngine?.Dispose();
        RumourOverlayManager.Close();
        _iconScanCts?.Cancel();
        IconPrice.IconPriceOverlayManager.Close();
        _rumourCapture?.Dispose();
        _ritualEngine?.Dispose();
        _ritualChime?.Dispose();
        _ritualCapture?.Dispose();
        _marketVm?.Dispose();
        _campaign?.Dispose();
        _market?.Dispose();
        _repo?.Dispose();
        _icons?.Dispose();
        _http.Dispose();
        System.Windows.Application.Current.Shutdown();
    }

    private async void LeagueBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading || LeagueBox.SelectedItem is not string league || league == _config.LeagueName) return;
        if (_startingUp) return;  // prevent overlapping StartupAsync calls (rapid league changes)
        _startingUp = true;
        try
        {
            LeagueBox.IsEnabled = false;  // disable during reload
            _config.LeagueName = league;
            ConfigStore.Save(_config);
            _marketVm?.Start(league);
            await StartupAsync();   // re-fetch prices for the newly selected league
        }
        finally
        {
            LeagueBox.IsEnabled = true;
            _startingUp = false;
        }
    }

}

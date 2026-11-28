using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed partial class Launcher : Form
{
    static readonly Color Surface = Color.FromArgb(23, 27, 34);
    static readonly Color Card = Color.FromArgb(36, 43, 54);
    static readonly Color Muted = Color.FromArgb(191, 200, 219);
    static readonly Color PoleBlue = Color.FromArgb(45, 81, 207);
    static readonly Color PoleRed = Color.FromArgb(236, 51, 81);
    static readonly Color SelectedTab = Color.FromArgb(37, 46, 67);
    static readonly Color SettingsDivider = Color.FromArgb(50, 56, 70);
    static readonly Color Blue = Color.FromArgb(56, 93, 200);
    static readonly string Base = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
    static readonly string DataFolder = Path.Combine(Base, "data");
    static readonly string LauncherDataFolder = Path.Combine(DataFolder, "launcher");
    static readonly string MemoryCardFolder = Path.Combine(DataFolder, "memory_card");
    static readonly string Gt1DataFolder = Path.Combine(DataFolder, "gt1");
    static readonly string GameFolder = Path.Combine(Base, "game");
    static readonly string ExtractFolder = Path.Combine(DataFolder, "launcher", "disc-work");
    static readonly string SystemFolder = Path.Combine(Base, "system");
    static readonly string RuntimeFolder = Path.Combine(SystemFolder, "runtime");
    readonly Button play = new LauncherButton();
    readonly Label status = new Label();
    readonly ToolTip tip = new ToolTip();
    static readonly string InstallFolder = GameFolder;
    const string DiscImportTempPrefix = ".gt-import-";
    readonly CheckBox metricSpeedometer = new CheckBox();
    // An image installed from a CHD is kept compressed: the runtime reads CHD directly.
    bool installed;
    bool busy;

    // Um erro inesperado vai para data\launcher-erro.log; erros da tela mostram um aviso em vez de fechar o launcher.
    static void LogCrash(Exception error)
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.AppendAllText(Path.Combine(DataFolder, "launcher-erro.log"),
                DateTime.Now.ToString("o") + Environment.NewLine + error + Environment.NewLine + Environment.NewLine);
        }
        catch (Exception) { }
    }

    [STAThread]
    static void Main(string[] args)
    {
        LoadStartupLanguage();
        if (WindowsBuild() < 10240 || !String.Equals(
            Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\ProductOptions", "ProductType", "") as string,
            "WinNT", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(Translate("O GT Recomp requer Windows 10 ou Windows 11."), "GT Recomp",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (sender, e) => {
            LogCrash(e.Exception);
            MessageBox.Show(Translate("Ocorreu um erro, registrado em data\\launcher-erro.log:") + "\n\n" + e.Exception.Message, "GT Recomp",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        AppDomain.CurrentDomain.UnhandledException += (sender, e) => LogCrash(e.ExceptionObject as Exception ?? new Exception(Convert.ToString(e.ExceptionObject)));
        // RetroAchievements exige TLS 1.2.
        try { System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072; }
        catch (NotSupportedException) { }
        ConfigureDpi();  // nitidez em telas com escala (GT-Settings-TV.cs); precisa vir antes da primeira janela
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool first;
        using (var session = new System.Threading.Mutex(true, "GTRecomp_Launcher_Session", out first))
        {
            if (first)
            {
                Application.Run(new Launcher(ParseLaunchDisc(args)));
            }
            else MessageBox.Show(Translate("O launcher já está aberto."), "GT Recomp");
        }
    }

    static int? ParseLaunchDisc(string[] args)
    {
        if (args.Length != 2) return null;
        if (args[0] == "--play-disc")
        {
            switch (args[1])
            {
                case "gt1": return -1;
                case "gt2-arcade": return 0;
                case "gt2-simulation": return 1;
            }
        }
        // Older preview builds use the numerical form.
        int mode;
        if (args[0] == "--winui-play" && Int32.TryParse(args[1], out mode) && mode >= -1 && mode <= 1)
            return mode;
        return null;
    }

    static readonly string Preferences = Path.Combine(LauncherDataFolder, "launcher-options.txt");
    // 3× e 6× só existem com a placa de vídeo desenhando; com o processador viram 2× e 4×
    static readonly int[] InternalScales = { 0, 1, 2, 3, 4, 6, 8 };
    static readonly bool ArmHost = IsArm64Host();
    static readonly bool X86Runtime = !Environment.Is64BitOperatingSystem || (ArmHost && WindowsBuild() < 22000);
    static readonly string RuntimeSuffix = X86Runtime ? "-x86" : "";
    static readonly string UnifiedRuntime = Path.Combine(RuntimeFolder, "gt-unified" + RuntimeSuffix + ".exe");
    static readonly string AchievementsRuntime = Path.Combine(RuntimeFolder, "gt-achievements" + RuntimeSuffix + ".exe");

    [DllImport("kernel32.dll")]
    static extern bool IsWow64Process2(IntPtr process, out ushort processMachine, out ushort nativeMachine);

    static bool IsArm64Host()
    {
        try
        {
            ushort processMachine, nativeMachine;
            return IsWow64Process2(new IntPtr(-1), out processMachine, out nativeMachine) && nativeMachine == 0xAA64;
        }
        catch (EntryPointNotFoundException) { return false; }
    }

    static int WindowsBuild()
    {
        var value = Microsoft.Win32.Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "");
        int build;
        return int.TryParse(value as string, out build) ? build : 0;
    }
    readonly ComboBox textureFilter = new ComboBox();
    readonly ComboBox colorGrade = new ComboBox();
    readonly CheckBox trueColor = new CheckBox();
    readonly ComboBox casStrength = new ComboBox();
    readonly Label profileSummary = new Label();
    readonly List<Button> profileButtons = new List<Button>();
    readonly ListBox savedStates = new ListBox();
    readonly List<string> savedStatePaths = new List<string>();
    readonly PictureBox statePreview = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom };
    static readonly string VulkanDirectory = Path.Combine(SystemFolder, "video-vulkan");
    readonly ComboBox videoAdapter = new ComboBox();
    readonly Label adapterStatus = new Label();
    readonly CheckBox perspectiveTextures = new CheckBox();
    readonly CheckBox smoothHud = new CheckBox();
    readonly CheckBox textureLod = new CheckBox();
    readonly CheckBox hdTextures = new CheckBox();
    readonly CheckBox races60 = new CheckBox();  // corridas a 60 fps (o código conhecido do GT1 USA, aplicado pelo motor)
    readonly CheckBox gpuAntiAliasing = new CheckBox();
    readonly CheckBox videoSync = new CheckBox();
    readonly ComboBox scale = new ComboBox();
    readonly Label filterHint = new Label();
    readonly ComboBox aspect = new ComboBox();
    readonly ComboBox rendererChoice = new ComboBox();
    readonly ComboBox monitorChoice = new ComboBox();
    readonly CheckBox showOverlayAtStartup = new CheckBox { Checked = true };
    readonly TrackBar defaultVolume = new TrackBar();
    readonly Label defaultVolumeLabel = new Label();
    readonly ComboBox movieFilter = new ComboBox();
    readonly CheckBox movieFourThree = new CheckBox();
    readonly CheckBox cropEdges = new CheckBox();
    static readonly string[] RenderDrivers = { "", "direct3d11", "direct3d", "software", "direct3d12", "opengl", "direct3d11" };
    static readonly string ChdTool = Path.Combine(SystemFolder, "tools", "chdman.exe");
    readonly CheckBox pgxp = new CheckBox();
    readonly Label memory = new Label();
    readonly Button backup = new LauncherButton();
    readonly Button backupSecond = new LauncherButton();
    readonly CheckBox enablePlayerTwo = new CheckBox();
    string[] deviceNames = new string[0];
    readonly Panel[] pages = new Panel[7];
    readonly Button[] tabs = new Button[7];
    bool loading = true;
    readonly CheckBox showFps = new CheckBox();
    readonly ComboBox fpsPosition = new ComboBox();
    readonly CheckBox integerScaling = new CheckBox();
    readonly CheckBox fullscreenAtStartup = new CheckBox();
    readonly Panel dashboard = new CircuitDashboard { Dock = DockStyle.Fill };
    readonly Hero hero = new Hero();
    static readonly Size DashboardMinimum = new Size(785, 525);
    const int SettingsX = 239;
    readonly Dictionary<Panel, GlassCard[]> settingsTiles = new Dictionary<Panel, GlassCard[]>();
    GlassCard profileTile;
    readonly Panel headingLine = new Panel();
    readonly System.Collections.Generic.List<Control> settingsChrome = new System.Collections.Generic.List<Control>();
    int currentPage;
    readonly Label settingsHeading = new Label();
    readonly Panel footerLine = new Panel();
    readonly Button dashboardFullscreenButton = new LauncherButton();
    readonly Button sessionMenu = new LauncherButton { RacePanel = true, Keycap = "Esc" };
    readonly ContextMenuStrip sessionActions = new ContextMenuStrip();
    bool dashboardFullscreen;
    bool restoreDashboardFullscreen;
    Rectangle dashboardBounds;
    FormWindowState dashboardWindowState;

    Launcher(int? previewMode)
    {
        Text = "GT Recomp";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        WindowState = FormWindowState.Maximized;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1190, 692);
        MinimumSize = DashboardMinimum;
        BackColor = Surface;
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10);

        string[] names = { "‹  Início", "Gráficos", "Disco", "Tela e áudio", "Controles", "Memory Card", "Sobre" };
        // o jogo vem instalado com o launcher: a página 2 (Disco) não tem mais aba
        int[] sectionOrder = { 1, 3, 4, 5, 6 };
        for (int i = 0; i < pages.Length; i++)
        {
            int index = i;
            tabs[i] = new LauncherButton { Navigation = true };
            StyleButton(tabs[i], names[i], 14, i == 0 ? 16 : 127 + Array.IndexOf(sectionOrder, i) * 37, 187, 34, Card);
            tabs[i].TabIndex = i == 0 ? 0 : Array.IndexOf(sectionOrder, i) + 1;
            tabs[i].Font = new Font("Segoe UI", 10, i == 0 ? FontStyle.Bold : FontStyle.Regular);
            tabs[i].Click += delegate { ShowPage(index); };
            if (i != 2)
            {
                Controls.Add(tabs[i]);
                settingsChrome.Add(tabs[i]);
            }
            pages[i] = i == 0 ? hero : new Panel { AutoScroll = true };
            pages[i].Bounds = new Rectangle(239, 74, 936, 496);
            Controls.Add(pages[i]);
        }
        headingLine.Bounds = new Rectangle(239, 61, 936, 1);
        headingLine.BackColor = SettingsDivider;
        footerLine.Bounds = new Rectangle(239, 590, 936, 1);
        footerLine.BackColor = SettingsDivider;
        settingsChrome.Add(headingLine);
        settingsChrome.Add(footerLine);
        settingsChrome.Add(new PictureBox {
            Bounds = new Rectangle(29, 58, 117, 66), Image = Hero.Logo,
            SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Transparent, AccessibleName = "Gran Turismo"
        });
        StyleLabel(settingsHeading, "", 239, 10, 640, 47, 23, Color.White, false);
        settingsChrome.Add(settingsHeading);
        foreach (Control item in settingsChrome)
            if (item.Parent == null) Controls.Add(item);

        BuildHome();
        BuildVideo();
        BuildControls();
        BuildCards();
        BuildDisplaySettings();
        BuildAbout();
        BuildQuality();
        foreach (Panel group in pages.Skip(1))
        {
            var tiles = group.Controls.OfType<GlassCard>().OrderBy(tile => tile.Top).ThenBy(tile => tile.Left).ToArray();
            settingsTiles.Add(group, tiles);
            foreach (var tile in tiles) tile.CaptureLayout();
        }

        StyleLabel(status, "", 221, 622, 502, 49, 10, Muted, false);
        status.AutoEllipsis = true;
        Controls.Add(status);
        StyleButton(play, "▶  Jogar", 926, 622, 229, 49, Blue);
        play.AccessibleName = "Iniciar jogo";
        play.Click += async delegate { await PrimaryAction(); };
        Controls.Add(play);
        StyleButton(dashboardFullscreenButton, "Tela cheia  F11", 23, 620, 167, 49, Card);
        dashboardFullscreenButton.Click += delegate { ToggleDashboardFullscreen(); };
        Controls.Add(dashboardFullscreenButton);
        foreach (var item in Controls.Cast<Control>().ToArray()) dashboard.Controls.Add(item);
        Controls.Add(dashboard);

        dashboard.SizeChanged += delegate { SizeCircuitLayout(); };
        SizeCircuitLayout();
        BuildGameView();
        BuildFocusRing();
        BuildTvSettings();
        BuildTitleBar();
        StartControllerNavigation();
        Shown += async delegate {
            ApplyStartupMonitor();
            await Task.WhenAll(RefreshInstalledDiscs(), ListDevices());
            if (previewMode.HasValue && !IsDisposed) await PrimaryAction(previewMode.Value, discListFresh: true);
        };

        preferenceWriteTimer.Tick += delegate { FlushPendingPreferences(); };
        FormClosing += delegate(object sender, FormClosingEventArgs args) {
            FlushPendingPreferences();
            if (busy && args.CloseReason == CloseReason.UserClosing)
            {
                args.Cancel = true;
                if (discImportFile != null && !discImportFinished)
                    MessageBox.Show(this, Translate("A instalação do disco está em andamento. Aguarde a conclusão antes de fechar."),
                        Translate("Instalação do disco"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                else CloseGame();
            }
        };
        Activated += delegate { RefreshMemory(); };

        LoadPreferences();
        UpdateInstallControls();
        loading = false;
        UpdateQualityControls();
        UpdateSessionSummary();
        RefreshMemory();
        ShowPage(0);
    }

    void ShowPage(int index)
    {
        currentPage = index;
        ringTarget = null;
        UpdateFocusRing();
        if (index != 0)
        {
            ShowTvSettings(index);
            pages[0].Visible = false;
            return;
        }

        foreach (Control item in settingsChrome) item.Visible = false;
        for (int i = 1; i < pages.Length; i++) pages[i].Visible = false;
        play.Visible = status.Visible = dashboardFullscreenButton.Visible = false;
        pages[0].Controls.Add(status);
        SizeCircuitLayout();
        pages[0].Visible = true;
        pages[0].BringToFront();
        tv.Visible = false;
        UpdateInstallControls();
        pictureHome.RestoreFocus();
    }

    void UpdateInstallControls()
    {
        play.Text = Translate(installed ? "▶  Jogar" : "Selecionar disco");
        if (pictureHome != null) pictureHome.Invalidate();
        play.AccessibleName = play.Text;
        play.Enabled = !busy;
    }

    readonly string[] installedDiscs = new string[3];
    static readonly string[] DiscExtensions = { ".chd", ".cue", ".bin", ".iso" };

    readonly string[] americanDiscs = new string[3];
    readonly string[] europeanDiscs = new string[3];

    void SelectInstalledRegion()
    {
        for (int i = 0; i < installedDiscs.Length; i++)
            installedDiscs[i] = americanDiscs[i] ?? europeanDiscs[i];
        installed = installedDiscs[0] != null;
    }

    Task<string[]> discScan;
    bool choosingDisc, checkingPlayDisc;

    async Task RefreshInstalledDiscs(bool refreshAfterPending = false)
    {
        // An earlier scan may have captured the directory before an import committed.
        if (refreshAfterPending && discScan != null) await RefreshInstalledDiscs();
        if (IsDisposed || Disposing) return;
        var pending = discScan ?? (discScan = Task.Run((Func<string[]>)ScanInstalledDiscs));
        try
        {
            var discs = await pending;
            if (IsDisposed || Disposing || discScan != pending) return;
            ApplyInstalledDiscs(discs);
            UpdateInstallControls();
            if (tv != null && tv.Visible) tv.Rebuild(false);
        }
        finally
        {
            if (discScan == pending) discScan = null;
        }
    }

    void ApplyInstalledDiscs(string[] discs)
    {
        Array.Copy(discs, 0, americanDiscs, 0, americanDiscs.Length);
        Array.Copy(discs, americanDiscs.Length, europeanDiscs, 0, europeanDiscs.Length);
        SelectInstalledRegion();
    }

    static string[] ScanInstalledDiscs()
    {
        var discs = new string[6];
        if (!Directory.Exists(InstallFolder) || !File.Exists(UnifiedRuntime)) return discs;
        string[] files;
        try { files = Directory.GetFiles(InstallFolder); }
        catch (IOException) { return discs; }
        catch (UnauthorizedAccessException) { return discs; }

        var tested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string candidate in files
            .Where(path => !Path.GetFileName(path).StartsWith(DiscImportTempPrefix, StringComparison.OrdinalIgnoreCase)
                && DiscExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            .OrderBy(path => Array.FindIndex(DiscExtensions, ext => ext.Equals(Path.GetExtension(path), StringComparison.OrdinalIgnoreCase)))
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string image = Path.GetExtension(candidate).Equals(".cue", StringComparison.OrdinalIgnoreCase)
                    ? ResolveBin(candidate) : candidate;
                if (!Path.GetDirectoryName(image).Equals(InstallFolder, StringComparison.OrdinalIgnoreCase) || !tested.Add(image)) continue;
                int slot = IdentifyDisc(image);
                if (slot < 0) continue;
                if (discs[slot] == null) discs[slot] = image;
                if (discs.All(path => path != null)) break;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
        return discs;
    }

    static int IdentifyDisc(string image)
    {
        using (var probe = Process.Start(new ProcessStartInfo(UnifiedRuntime, "--identify-disc " + Quote(image)) {
            WorkingDirectory = Base, UseShellExecute = false, CreateNoWindow = true
        }))
        {
            if (!probe.WaitForExit(5000))
            {
                probe.Kill();
                probe.WaitForExit();
                return -1;
            }
            int code = probe.ExitCode;
            if (code >= 10 && code <= 12) return code - 10;
            return code >= 20 && code <= 22 ? code - 17 : -1;
        }
    }

    static GlassCard Tile(Control parent, string heading, int x, int y, int w, int h)
    {
        var panel = new GlassCard { Bounds = new Rectangle(x, y, w, h), BackColor = Surface };
        panel.Controls.Add(LabelAt(heading, 21, 10, w - 42, 31, 12, Color.White, true));
        panel.Controls.Add(new Panel { Bounds = new Rectangle(21, 44, w - 42, 1), BackColor = SettingsDivider });
        parent.Controls.Add(panel);
        return panel;
    }

    HubHome pictureHome;  // tela inicial (GT-Home.cs)

    void BuildHome()
    {
        pictureHome = new HubHome(this) { Dock = DockStyle.Fill, TabStop = true };
        pages[0].Controls.Add(pictureHome);
    }

    void BuildControls()
    {
        var input = Tile(pages[4], "Controle e teclado", 0, 0, 310, 224);
        StyleLabel(devices, "Procurando controles…", 21, 49, 185, 67, 9, Muted, false);
        enablePlayerTwo.Bounds = new Rectangle(21, 124, 185, 31);
        enablePlayerTwo.Text = "Ativar controle 2";
        enablePlayerTwo.ForeColor = Color.White; enablePlayerTwo.BackColor = Color.Transparent;
        enablePlayerTwo.Checked = true;
        enablePlayerTwo.CheckedChanged += delegate { DescribeDevices(); SavePreferences(); };
        input.Controls.Add(enablePlayerTwo);
        input.Controls.Add(devices);
        var refresh = new LauncherButton();
        StyleButton(refresh, "Atualizar controles", 21, 168, 185, 39, Color.FromArgb(48, 60, 79));
        refresh.Click += async delegate { refresh.Enabled = false; try { await ListDevices(); } finally { refresh.Enabled = true; } };
        input.Controls.Add(refresh);

        var keys = Tile(pages[4], "Atalhos e teclado", 328, 0, 608, 304);
        keys.Controls.Add(LabelAt("Teclado no jogo: setas  ·  Start: Enter  ·  Confirmar: C  ·  Voltar: V", 21, 53, 566, 36, 10, Muted, false));
        keys.Controls.Add(LabelAt("Tela cheia: F11  ·  Esc: sai da tela cheia ou abre o menu da sessão", 21, 91, 566, 36, 10, Muted, false));
        keys.Controls.Add(LabelAt("Salvar estado: F5  ·  Carregar estado: F6", 21, 129, 566, 36, 10, Muted, false));
        keys.Controls.Add(LabelAt("Controle no jogo: Select + Start abre o menu da sessão", 21, 167, 566, 36, 10, Muted, false));
        keys.Controls.Add(LabelAt("Launcher: direcional escolhe  ·  A/X confirma  ·  B/bola ou Select volta", 21, 205, 566, 36, 10, Muted, false));
        keys.Controls.Add(LabelAt("Launcher: LB/RB (L1/R1) trocam de seção  ·  Y/triângulo abre as opções", 21, 243, 566, 36, 10, Muted, false));

    }

    void BuildVideo()
    {
        var page = pages[1];
        var presets = profileTile = Tile(page, "Perfis", 0, 0, 906, 129);
        string[] profiles = TvProfileNames;
        for (int i = 0; i < profiles.Length; i++)
        {
            int profile = i;
            var button = new LauncherButton();
            StyleButton(button, profiles[i], 21 + i * 170, 49, 157, 34, Card);
            button.Font = new Font("Segoe UI", 9, FontStyle.Bold);
            button.Click += delegate { ApplyProfile(profile); };
            presets.Controls.Add(button);
            profileButtons.Add(button);
        }


        StyleLabel(profileSummary, "", 21, 89, 846, 27, 10, Muted, false);
        presets.Controls.Add(profileSummary);

        var image = Tile(page, "Imagem do jogo", 0, 141, 906, 766);
        AddVideoChoice(image, "Resolução interna", scale, 54, "Automática (ao iniciar)", "1× Nativa", "2× Nativa",
            "3× (2× no processador)", "4× Nativa", "6× (4× no processador)",
            X86Runtime ? "8× (4× se o processador desenhar)" : "8× Supersampling");
        AddVideoChoice(image, "Filtro de saída", outputFilter, 99, "Pixels originais (sem filtro)",
            "AMD FSR 1 · até 4×", "AMD FidelityFX CAS · 8×", "CRT (TV de tubo)", "Bilinear");
        AddVideoChoice(image, "Filtro de texturas", textureFilter, 144, "Pixels originais", "Bilinear (suave)", "JINC2 (nítido)");
        AddVideoChoice(image, "Cores", colorGrade, 189, "Original", "Vivo", "Cinema");
        foreach (var combo in new[] { scale, outputFilter, textureFilter, colorGrade })
        {
            combo.Width = combo.DropDownWidth = 275;
            combo.Left = image.Width - combo.Width - 28;
        }
        StyleLabel(filterHint, "", 21, 234, 875, 40, 9, Muted, false);
        image.Controls.Add(filterHint);
        scale.SelectedIndexChanged += delegate {
            UpdateQualityControls();
            // uma escala escolhida de novo vale mais que o ajuste automático da placa de vídeo
            if (!loading) ForgetGpuSpeedCheck();
        };
        textureFilter.SelectedIndexChanged += delegate { UpdateQualityControls(); };
        colorGrade.SelectedIndexChanged += delegate { UpdateQualityControls(); };
        AddToggle(image, trueColor, "Cor de 24 bits", "Degradês lisos no céu e nas sombras, sem a trama de pontos do PlayStation.", 285);
        AddToggle(image, pgxp, "Geometria estável (PGXP)", "Os polígonos param de tremer.", 348);
        AddToggle(image, perspectiveTextures, "Perspectiva correta (PGXP)",
            "Placas, faixas e asfalto sem distorção nas curvas e perto da câmera.", 411);
        AddToggle(image, smoothHud, "Letras e HUD suaves (xBR)",
            "Contornos arredondados nas letras, números, velocímetro e menus, sem os degraus dos pixels.", 474);
        AddToggle(image, gpuAntiAliasing, "Anti-serrilhado na GPU (FXAA)",
            "Suaviza as bordas dos carros e da pista na placa de vídeo, com custo quase zero.", 537);
        AddToggle(image, textureLod, "Menos cintilação ao longe",
            "Asfalto, cercas e placas distantes param de tremer com o carro em movimento.", 600);
        AddToggle(image, hdTextures, "Letras e menus HD",
            "Letras redesenhadas em alta resolução (a partir de 4×) e menus em resolução cheia, na próxima sessão.", 663);
        pgxp.CheckedChanged += delegate { UpdateQualityControls(); };
    }

    void BuildDisplaySettings()
    {
        var display = Tile(pages[3], "Tela e apresentação", 0, 0, 452, 560);
        AddVideoChoice(display, "Proporção", aspect, 54, "4:3 original", "16:9", "Preencher", "21:9 Ultrawide");
        AddVideoChoice(display, "Monitor do launcher", monitorChoice, 97,
            new[] { "Automático" }.Concat(Screen.AllScreens.Select((screen, index) =>
                (index + 1) + " · " + screen.Bounds.Width + " × " + screen.Bounds.Height +
                (screen.Primary ? " (principal)" : ""))).ToArray());
        AddCompactToggle(display, fullscreenAtStartup, "Jogar em tela cheia (Esc volta à janela; Select + Start abre o menu)", 146);
        fullscreenAtStartup.CheckedChanged += delegate { UpdateQualityControls(); };
        AddCompactToggle(display, showOverlayAtStartup, "Mostrar o painel ao jogar", 183);
        AddCompactToggle(display, metricSpeedometer, "Velocímetro em km/h", 222);
        AddCompactToggle(display, showFps, "Mostrar FPS de saída", 261);
        AddVideoChoice(display, "Posição do FPS", fpsPosition, 299,
            "Superior esquerdo", "Superior direito", "Rodapé central");
        display.Controls.Add(LabelAt("Conta os quadros apresentados pelo runtime.", 21, 343, 401, 26, 9, Muted, false));
        showFps.CheckedChanged += delegate { fpsPosition.Enabled = showFps.Checked; };

        BuildBezelSettings(display);

        var movies = Tile(pages[3], "Vídeos e áudio", 468, 0, 468, 616);
        AddVideoChoice(movies, "Escalonamento de FMV", movieFilter, 54, "Bilinear", "Vizinho mais próximo");
        AddCompactToggle(movies, movieFourThree, "Manter vídeos em 4:3", 111);
        AddCompactToggle(movies, cropEdges, "Recortar bordas do jogo (2,5% por lado)", 148);
        StyleLabel(defaultVolumeLabel, "Volume inicial · 100%", 21, 202, 409, 28, 10, Color.White, true);
        movies.Controls.Add(defaultVolumeLabel);
        defaultVolume.Bounds = new Rectangle(19, 236, 406, 45);
        defaultVolume.Maximum = 100;
        defaultVolume.Value = 100;
        defaultVolume.SmallChange = 5;
        defaultVolume.LargeChange = 10;
        defaultVolume.TickFrequency = 10;
        defaultVolume.AccessibleName = "Volume inicial do jogo";
        defaultVolume.ValueChanged += delegate {
            defaultVolumeLabel.Text = "Volume inicial · " + defaultVolume.Value + "%";
            SavePreferences();
        };
        movies.Controls.Add(defaultVolume);
        movies.Controls.Add(LabelAt("Prévia da moldura", 21, 296, 409, 28, 10, Color.White, true));
        bezelPreview.Bounds = new Rectangle(21, 328, 426, 240);
        bezelPreview.SizeMode = PictureBoxSizeMode.Zoom;
        bezelPreview.BackColor = Color.Black;
        bezelPreview.AccessibleName = "Prévia da moldura lateral";
        movies.Controls.Add(bezelPreview);
        movies.Controls.Add(LabelAt("Como a moldura fica em tela cheia num monitor 16:9.", 21, 574, 409, 26, 9, Muted, false));
        UpdateBezelPreview();
    }

    void BuildBezelSettings(Panel tile)
    {
        tile.Controls.Add(LabelAt("Moldura lateral", 21, 380, 140, 33, 10, Color.White, false));
        StyleCombo(bezelChoice, 170, 380);
        bezelChoice.Width = 260;
        tile.Controls.Add(LabelAt("Disponível em tela cheia na proporção 4:3 original.", 21, 420, 409, 28, 9, Muted, false));
        bezelChoice.AccessibleName = "Moldura lateral";
        tile.Controls.Add(bezelChoice);
        RefreshBezels(null);
        bezelChoice.SelectedIndexChanged += delegate {
            LoadBezelArtwork();
            UpdateBezelPreview();
            UpdateLiveBezelLabel();
            LayoutGame();
        };

        var import = new LauncherButton();
        StyleButton(import, "Importar PNG…", 21, 457, 155, 33, Card);
        import.Click += delegate { ImportBezels(); };
        tile.Controls.Add(import);
        AddVideoChoice(tile, "Posição do painel", panelPosition, 510, PanelPositions);
        panelPosition.SelectedIndex = 0;
        panelPosition.SelectedIndexChanged += delegate { LayoutGame(); };
    }

    void RefreshBezels(string selected)
    {
        bezelFiles.Clear();
        bezelChoice.Items.Clear();
        bezelChoice.Items.Add("Sem Moldura");
        bezelChoice.Items.AddRange(BuiltInBezelNames.Cast<object>().ToArray());
        if (Directory.Exists(BezelsFolder))
        {
            foreach (string file in Directory.GetFiles(BezelsFolder, "*.png").OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase))
            {
                bezelFiles.Add(file);
                string name = Path.GetFileNameWithoutExtension(file);
                bezelChoice.Items.Add(name);
            }
        }
        SelectBezel(selected);
    }

    void SelectBezel(string selected)
    {
        if (selected != null) selected = CurrentBezelKey(selected);
        int index = bezelFiles.FindIndex(path => String.Equals(Path.GetFileName(path), selected, StringComparison.OrdinalIgnoreCase));
        int builtIn = Array.IndexOf(BuiltInBezelKeys, selected);
        bezelChoice.SelectedIndex = index >= 0 ? index + FirstImportedBezel : builtIn >= 0 ? builtIn + 1 : 0;
    }

    void ImportBezels()
    {
        using (var dialog = new OpenFileDialog { Filter = "Molduras PNG (*.png)|*.png", Multiselect = true })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                Directory.CreateDirectory(BezelsFolder);
                string selected = null;
                foreach (string file in dialog.FileNames)
                {
                    using (var image = Image.FromFile(file))
                    {
                        if (image.RawFormat.Guid != System.Drawing.Imaging.ImageFormat.Png.Guid)
                            throw new IOException("Selecione um arquivo PNG válido.");
                    }
                    string name = Path.GetFileName(file);
                    string destination = Path.Combine(BezelsFolder, name);
                    if (!File.Exists(destination)) File.Copy(file, destination);
                    if (selected == null) selected = name;
                }
                RefreshBezels(selected);
                SavePreferences();
                status.Text = Translate("Moldura selecionada para a próxima sessão em tela cheia 4:3.");
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is OutOfMemoryException)) throw;
                status.Text = Translate("Não foi possível importar a moldura.") + " " + ex.Message;
            }
        }
    }

    void LoadBezelArtwork()
    {
        if (bezelArtwork != null) bezelArtwork.Dispose();
        bezelArtwork = null;
        int index = bezelChoice.SelectedIndex - FirstImportedBezel;
        if (index < 0 || index >= bezelFiles.Count) return;
        try
        {
            using (var image = Image.FromFile(bezelFiles[index]))
                bezelArtwork = new Bitmap(image);
        }
        catch (Exception ex)
        {
            if (!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is OutOfMemoryException)) throw;
            status.Text = Translate("Não foi possível abrir a moldura PNG.");
        }
    }

    [DllImport("dxgi.dll")]
    static extern int CreateDXGIFactory1(ref Guid interfaceId, out IntPtr factory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int EnumAdapter(IntPtr factory, uint index, out IntPtr adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int ReadAdapterDescription(IntPtr adapter, IntPtr description);

    static Delegate AdapterMethod(IntPtr instance, int slot, Type type)
    {
        var table = Marshal.ReadIntPtr(instance);
        return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table, slot * IntPtr.Size), type);
    }

    static string[] AdapterNames()
    {
        var names = new List<string>();
        var factoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        IntPtr factory;
        try { if (CreateDXGIFactory1(ref factoryId, out factory) < 0) return names.ToArray(); }
        catch (DllNotFoundException) { return names.ToArray(); }
        catch (EntryPointNotFoundException) { return names.ToArray(); }

        IntPtr description = IntPtr.Zero;
        try
        {
            // DXGI_ADAPTER_DESC starts with WCHAR Description[128]. Reserve the space for the whole struct.
            description = Marshal.AllocHGlobal(512);
            var enumerate = (EnumAdapter)AdapterMethod(factory, 7, typeof(EnumAdapter));
            for (uint index = 0; ; ++index)
            {
                IntPtr adapter;
                if (enumerate(factory, index, out adapter) < 0) break;
                try
                {
                    var read = (ReadAdapterDescription)AdapterMethod(adapter, 8, typeof(ReadAdapterDescription));
                    if (read(adapter, description) < 0) continue;
                    var name = Marshal.PtrToStringUni(description, 128).TrimEnd('\0');
                    if (!String.IsNullOrWhiteSpace(name) && name != "Microsoft Basic Render Driver")
                        names.Add(name);
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally
        {
            if (description != IntPtr.Zero) Marshal.FreeHGlobal(description);
            Marshal.Release(factory);
        }
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    void BuildQuality()
    {
        var quality = Tile(pages[1], "GPU e apresentação", 0, 864, 906, 262);
        // com duas placas (notebooks), "Economia de bateria" pede a integrada; a automática usa a mais rápida
        string[] cards = recommendedAdapters ?? (recommendedAdapters = AdapterNames());
        AddVideoChoice(quality, "Placa de vídeo", videoAdapter, 52,
            new[] { "Automática" }.Concat(cards.Length >= 2 ? new[] { PowerSavingChoice } : new string[0]).Concat(cards).ToArray());
        videoAdapter.Width = 307;
        videoAdapter.Left = quality.Width - 335;
        videoAdapter.DropDownWidth = 330;
        StyleLabel(adapterStatus, "", 21, 86, 854, 39, 9, Muted, false);
        quality.Controls.Add(adapterStatus);
        videoAdapter.SelectedIndexChanged += delegate { UpdateQualityControls(); };
        AddVideoChoice(quality, "Apresentação gráfica", rendererChoice, 132,
            "Direct3D 11 (recomendado)", "Vulkan (DXVK)");
        AddToggle(quality, videoSync, "Sincronização vertical (VSync)",
            "Evita cortes na imagem. Com G-SYNC, FreeSync ou Smooth Motion ligados no driver, pode ficar desligado.", 181);
        var advanced = Tile(pages[1], "Ajustes", 0, 1140, 906, 178);
        AddToggle(advanced, integerScaling, "Ajustar a altura em escala inteira", "Só com pixels originais ou CRT. FSR e CAS usam a tela inteira.", 53);
        AddVideoChoice(advanced, "Intensidade do CAS", casStrength, 117, "15%", "25%", "40%");
        outputFilter.SelectedIndexChanged += delegate { UpdateQualityControls(); };
        rendererChoice.SelectedIndexChanged += delegate { UpdateQualityControls(); };
    }

    void UpdateQualityControls()
    {
        bool modern = UseModernRuntime;
        videoAdapter.Enabled = true;
        rendererChoice.Enabled = !X86Runtime && !ArmHost;
        if (!modern)
            adapterStatus.Text = "A seleção é salva. O runtime do jogo não foi encontrado em system/runtime.";
        else if (!rendererChoice.Enabled)
            adapterStatus.Text = "Modo de compatibilidade: Direct3D 11.";
        else if (videoAdapter.Items.Count <= 1)
            adapterStatus.Text = "O Windows não informou placas de vídeo para seleção manual.";
        else if (videoAdapter.SelectedIndex <= 0)
            adapterStatus.Text = "Automática usa a placa mais rápida (a dedicada, nos notebooks com duas placas).";
        else if (PowerSavingSelected)
            adapterStatus.Text = "Usa a placa integrada para gastar menos bateria. Em 8× ela pode não dar conta: prefira 2× ou 4×.";
        else if (RendererValue == 6)
            adapterStatus.Text = "Vulkan (DXVK) usará a GPU selecionada.";
        else
            adapterStatus.Text = "Ao escolher uma placa, o jogo usa Direct3D 11, ou Vulkan (DXVK) se ele estiver selecionado abaixo.";
        metricSpeedometer.Enabled = modern;
        bool enhanced = modern;
        perspectiveTextures.Enabled = enhanced && pgxp.Checked;
        videoSync.Enabled = enhanced;
        textureFilter.Enabled = colorGrade.Enabled = trueColor.Enabled = modern;
        smoothHud.Enabled = textureLod.Enabled = gpuAntiAliasing.Enabled = modern;
        hdTextures.Enabled = races60.Enabled = modern;
        casStrength.Enabled = modern && outputFilter.SelectedIndex == 2;
        integerScaling.Enabled = !UsesFullScreenFilter;
        filterHint.Text = DescribeFilter(outputFilter.SelectedIndex, InternalScales[Math.Max(0, scale.SelectedIndex)]);
        FitText(filterHint, MenuFont);
        FitText(adapterStatus, MenuFont);
    }

    // Explica o filtro escolhido e avisa quando a combinação com a resolução interna não é a ideal.
    static string DescribeFilter(int filter, int internalScale)
    {
        switch (filter)
        {
            case 0:
                return "Pixels do PlayStation sem suavização. Combina com 1× para o visual original.";
            case 1:
                return internalScale >= 6
                    ? "Com 6× ou 8× a imagem já é maior que a tela e o FSR só reduz. Para 8×, escolha AMD FidelityFX CAS."
                    : "Amplia até a tela reconstruindo as bordas e aplica nitidez. Melhor com 2× ou 4×.";
            case 2:
                return internalScale >= 4
                    ? "Supersampling: renderiza acima da tela, reduz e aplica nitidez. Se o 8× deixar o jogo lento, ele volta sozinho para 4×."
                    : "O CAS só aplica nitidez. Com 1× ou 2×, o AMD FSR 1 amplia melhor.";
            case 4:
                return "Suavização leve na saída. Indicada para máquinas antigas.";
            default:
                return "Simula as linhas e a máscara de uma TV de tubo. Fica melhor em tela cheia com 2× ou mais.";
        }
    }

    void BuildAbout()
    {
        var about = Tile(pages[6], "GT Recomp", 0, 0, 936, 288);
        about.Controls.Add(LabelAt("Gran Turismo · PlayStation · SCUS-94194 · USA Rev 1", 21, 58, 851, 32, 11, Color.White, true));
        about.Controls.Add(LabelAt("Jogo recompilado para Windows x64, pronto para jogar. Projeto independente.", 21, 101, 870, 37, 10, Muted, false));
        var openFolder = new LauncherButton();
        StyleButton(openFolder, "Abrir pasta do jogo", 21, 168, 192, 41, Card);
        openFolder.Click += delegate { OpenLocalItem(Base); };
        about.Controls.Add(openFolder);
        var log = new LauncherButton();
        StyleButton(log, "Abrir log do jogo", 226, 168, 182, 41, Card);
        log.Click += delegate { OpenLocalItem(Path.Combine(Gt1DataFolder, "gt.log")); };
        about.Controls.Add(log);
    }

    void OpenLocalItem(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                status.Text = Translate("O arquivo ainda não foi criado. Inicie o jogo primeiro.");
                return;
            }
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception ex) { status.Text = ex.Message; }
    }

    void ApplyStartupMonitor()
    {
        var screens = Screen.AllScreens;
        int index = monitorChoice.SelectedIndex - 1;
        if (index < 0 || index >= screens.Length) return;
        var area = screens[index].WorkingArea;
        WindowState = FormWindowState.Normal;
        Bounds = new Rectangle(area.Left, area.Top, Math.Min(area.Width, 1190), Math.Min(area.Height, 692));
        WindowState = FormWindowState.Maximized;
    }

    void AddVideoChoice(Panel panel, string text, ComboBox combo, int y, params string[] items)
    {
        panel.Controls.Add(LabelAt(text, 21, y - 2, 222, 33, 10, Color.White, false));
        StyleCombo(combo, panel.Width - 202, y, items);
        panel.Controls.Add(new Panel { Bounds = new Rectangle(21, y + 35, panel.Width - 42, 1), BackColor = SettingsDivider });
        combo.Width = 174;
        combo.AccessibleName = text;
        panel.Controls.Add(combo);
    }

    void AddCompactToggle(Panel panel, CheckBox check, string text, int y)
    {
        check.Bounds = new Rectangle(21, y, 415, 29);
        check.Text = text;
        check.ForeColor = Color.White;
        check.BackColor = Color.Transparent;
        check.CheckedChanged += delegate { SavePreferences(); };
        panel.Controls.Add(check);
    }

    // Perfis prontos: 0 Leve (gráfico integrado ou poucos núcleos), 1 Equilibrado, 2 Máximo.
    // Todos usam cor de 24 bits, PGXP com perspectiva correta e cores "Vivo"; o que muda é o custo.
    const int CompatibilityProfile = 3;
    static readonly int[] ProfileScale = { 2, 4, 6 };    // índices de 2×, 4× e 8× em InternalScales
    static readonly int[] ProfileFilter = { 1, 1, 2 };   // FSR 1, FSR 1, CAS
    static readonly int[] ProfileTexture = { 1, 2, 1 };  // bilinear, JINC2, bilinear (8x já suaviza)

    void ApplyProfile(int profile)
    {
        bool starting = loading;
        loading = true;
        if (profile == CompatibilityProfile)
        {
            scale.SelectedIndex = Array.IndexOf(InternalScales, 1);
            outputFilter.SelectedIndex = 4;
            textureFilter.SelectedIndex = colorGrade.SelectedIndex = 0;
            colorLut = bloomLevel = 0;
            trueColor.Checked = pgxp.Checked = perspectiveTextures.Checked = false;
            smoothHud.Checked = textureLod.Checked = gpuAntiAliasing.Checked = false;
            hdTextures.Checked = races60.Checked = integerScaling.Checked = false;
            loading = starting;
            UpdateQualityControls();
            SavePreferences();
            SaveTvPreferences();
            if (!starting) status.Text = Translate("Perfil Compatibilidade aplicado à próxima sessão.");
            return;
        }
        scale.SelectedIndex = ProfileScale[profile];
        outputFilter.SelectedIndex = ProfileFilter[profile];
        textureFilter.SelectedIndex = ProfileTexture[profile];
        colorGrade.SelectedIndex = 1;
        colorLut = 0;  // Cores = Vivo (o filtro de cor faz parte da mesma escolha)
        casStrength.SelectedIndex = 1;
        trueColor.Checked = pgxp.Checked = perspectiveTextures.Checked = true;
        smoothHud.Checked = textureLod.Checked = gpuAntiAliasing.Checked = true;
        integerScaling.Checked = false;
        loading = starting;
        UpdateQualityControls();
        SavePreferences();
        if (!starting) status.Text = Translate("Perfil aplicado à próxima sessão.");
    }

    int MatchingProfile()
    {
        if (scale.SelectedIndex == Array.IndexOf(InternalScales, 1) && outputFilter.SelectedIndex == 4 &&
            textureFilter.SelectedIndex == 0 && colorGrade.SelectedIndex == 0 && colorLut == 0 && bloomLevel == 0 &&
            !trueColor.Checked && !pgxp.Checked && !perspectiveTextures.Checked && !smoothHud.Checked &&
            !textureLod.Checked && !gpuAntiAliasing.Checked && !hdTextures.Checked && !races60.Checked &&
            !integerScaling.Checked)
            return CompatibilityProfile;
        for (int i = 0; i < ProfileScale.Length; i++)
            if (scale.SelectedIndex == ProfileScale[i] && outputFilter.SelectedIndex == ProfileFilter[i] &&
                textureFilter.SelectedIndex == ProfileTexture[i] && colorGrade.SelectedIndex == 1 && colorLut == 0 &&
                (ProfileFilter[i] != 2 || casStrength.SelectedIndex == 1) && trueColor.Checked && pgxp.Checked &&
                perspectiveTextures.Checked && smoothHud.Checked && textureLod.Checked && gpuAntiAliasing.Checked &&
                !integerScaling.Checked)
                return i;
        return -1;
    }

    // Sugestão pelo hardware: o desenho do jogo roda na CPU, e FSR, CAS e CRT rodam em qualquer
    // GPU com Direct3D 11 (AMD, NVIDIA ou Intel, dedicada ou integrada).
    static int recommendedProfile = -1;
    static string recommendedReason = "";
    static string[] recommendedAdapters;
    static bool ProfileForProcessor;  // "Desenho do jogo" = Processador: o perfil indicado segue os núcleos
    static int RecommendedProfile()
    {
        int threads = Environment.ProcessorCount;
        if (recommendedAdapters == null) recommendedAdapters = AdapterNames();
        string dedicated = recommendedAdapters.FirstOrDefault(IsDedicatedGpu);
        // com a placa de vídeo desenhando, a resolução pesa na placa: uma dedicada dá conta do 8×
        // e uma integrada do 4×; com o processador desenhando, o que conta são os núcleos
        recommendedProfile = !ProfileForProcessor
            ? (dedicated != null ? 2 : threads >= 4 ? 1 : 0)
            : (dedicated == null || threads < 8 ? 0 : threads >= 16 ? 2 : 1);
        // Compatibilidade só para o processador fraco desenhando sozinho: com até 2 threads e o
        // desenho no processador, ou com a placa de vídeo sem poder desenhar na última sessão.
        // (A lista de placas vazia não conta: o Windows às vezes não informa, mesmo com placa.)
        string lastDrawing = LastDrawing() ?? "";
        if (threads <= 2 && (ProfileForProcessor || lastDrawing.Contains("não pôde")))
            recommendedProfile = CompatibilityProfile;
        recommendedReason = (dedicated ?? recommendedAdapters.FirstOrDefault() ?? "GPU integrada") + " · " + threads + " threads";
        return recommendedProfile;
    }

    static bool IsDedicatedGpu(string name)
    {
        string n = name.ToLowerInvariant();
        if (n.Contains("microsoft") || n.Contains("basic render")) return false;
        if (n.Contains("nvidia") || n.Contains("geforce") || n.Contains("quadro")) return true;
        if (n.Contains("radeon")) return n.Contains(" rx") || n.Contains("pro w") || n.Contains("vii");
        if (n.Contains("arc")) return !n.Contains("graphics");  // Intel Arc dedicada; "Arc Graphics" é integrada
        return false;
    }


    void StyleCombo(ComboBox combo, int x, int y, params string[] items)
    {
        combo.Bounds = new Rectangle(x, y, 163, 33);
        combo.DropDownStyle = ComboBoxStyle.DropDownList;
        combo.FlatStyle = FlatStyle.Flat;
        combo.BackColor = Color.FromArgb(31, 36, 47);
        combo.ForeColor = Color.White;
        // With visual styles a DropDownList ignores BackColor and is drawn white; draw it ourselves
        // so the lists match the dark theme (closed box and open list alike).
        combo.DrawMode = DrawMode.OwnerDrawFixed;
        combo.ItemHeight = 22;
        combo.DrawItem += DrawDarkComboItem;
        combo.Items.AddRange(items);
        combo.SelectedIndexChanged += delegate { SavePreferences(); };
    }

    static void DrawDarkComboItem(object sender, DrawItemEventArgs e)
    {
        var combo = (ComboBox)sender;
        bool selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
        Color back = !combo.Enabled ? Color.FromArgb(40, 44, 54) : selected ? Blue : Color.FromArgb(31, 36, 47);
        using (var brush = new SolidBrush(back))
            e.Graphics.FillRectangle(brush, e.Bounds);
        if (e.Index >= 0)
        {
            Color fore = combo.Enabled ? Color.White : Color.FromArgb(135, 148, 168);
            TextRenderer.DrawText(e.Graphics, combo.GetItemText(combo.Items[e.Index]), combo.Font,
                new Rectangle(e.Bounds.X + 4, e.Bounds.Y, e.Bounds.Width - 4, e.Bounds.Height), fore,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    void AddToggle(Panel parent, CheckBox check, string title, string detail, int y)
    {
        check.Bounds = new Rectangle(21, y, 405, 29);
        check.Text = title;
        check.ForeColor = Color.White; check.BackColor = Color.Transparent;
        check.Font = new Font("Segoe UI", 11, FontStyle.Bold);
        check.CheckedChanged += delegate { SavePreferences(); };
        parent.Controls.Add(check);
        parent.Controls.Add(LabelAt(detail, 41, y + 29, Math.Min(700, parent.Width - 62), 30, 10, Muted, false));
    }

    void LoadPreferences()
    {
        scale.SelectedIndex = 2;
        fpsPosition.SelectedIndex = 0;
        fpsPosition.Enabled = showFps.Checked;
        videoAdapter.SelectedIndex = 0;
        aspect.SelectedIndex = 0;
        rendererChoice.SelectedIndex = 0;
        movieFilter.SelectedIndex = 0;
        movieFourThree.Checked = true;
        outputFilter.SelectedIndex = 1;
        casStrength.SelectedIndex = 1;
        monitorChoice.SelectedIndex = 0;
        pgxp.Checked = true;
        trueColor.Checked = true;
        perspectiveTextures.Checked = true;
        smoothHud.Checked = textureLod.Checked = gpuAntiAliasing.Checked = true;
        textureFilter.SelectedIndex = 0;
        colorGrade.SelectedIndex = 0;
        colorLut = 0;
        SelectBezel(DefaultBezelFor(1));  // o GT1 começa com a GT1 · Clássica
        try
        {
            bool launcherFile = File.Exists(Preferences);
            var path = launcherFile ? Preferences : Path.Combine(Gt1DataFolder, "gt.cfg");
            if (!File.Exists(path))
            {
                ApplyProfile(RecommendedProfile());  // primeira execução
                return;
            }
            bool stablePreferences = false;
            foreach (string line in File.ReadLines(path))
            {
                var entry = line.Split(new[] { '=' }, 2);
                if (entry.Length == 2 && entry[0] == "bezel")
                {
                    SelectBezel(entry[1]);
                    continue;
                }
                if (entry.Length == 2 && entry[0] == "video_adapter")
                {
                    int device = videoAdapter.FindStringExact(entry[1]);
                    if (device >= 0) videoAdapter.SelectedIndex = device;
                    continue;
                }
                int value;
                if (entry.Length != 2 || !Int32.TryParse(entry[1], out value)) continue;
                if (entry[0] == "scale")
                {
                    int index = Array.IndexOf(InternalScales, value);
                    if (index >= 0) scale.SelectedIndex = index;
                }
                else if (entry[0] == "aspect" && value >= 0 && value < aspect.Items.Count) aspect.SelectedIndex = value;
                else if (entry[0] == "pgxp") pgxp.Checked = value != 0;
                else if (entry[0] == "true_color") trueColor.Checked = value != 0;
                else if (entry[0] == "smooth_hud") smoothHud.Checked = value != 0;
                else if ((entry[0] == "hd_textures" || entry[0] == "hd_arcade_text") && value != 0) hdTextures.Checked = true;
                else if (entry[0] == "races_60") races60.Checked = value != 0;
                else if (entry[0] == "texture_lod") textureLod.Checked = value != 0;
                else if (entry[0] == "gpu_aa") gpuAntiAliasing.Checked = value != 0;
                else if (entry[0] == "nearest") outputFilter.SelectedIndex = value != 0 ? 0 : 1;
                else if (entry[0] == "output_filter" && value >= 0 && value < SavedFilterToMenu.Length) outputFilter.SelectedIndex = SavedFilterToMenu[value];
                else if (entry[0] == "cas_strength" && value >= 0 && value < casStrength.Items.Count) casStrength.SelectedIndex = value;
                else if (entry[0] == "linear_polygons" && value != 0 && textureFilter.SelectedIndex == 0) textureFilter.SelectedIndex = 1;
                else if (entry[0] == "texture_filter" && value >= 0 && value <= 2) textureFilter.SelectedIndex = value;
                else if (entry[0] == "color_grade" && value >= 0 && value <= 2) colorGrade.SelectedIndex = value;
                else if (entry[0] == "pgxp_textures") perspectiveTextures.Checked = value != 0;
                else if (entry[0] == "video_sync") videoSync.Checked = value != 0;
                else if (entry[0] == "stability_tuned") stablePreferences = value == 1;
                else if (entry[0] == "metric_speedometer") metricSpeedometer.Checked = value != 0;
                else if (entry[0] == "show_fps") showFps.Checked = value != 0;
                else if (entry[0] == "fps_position" && value >= 0 && value < fpsPosition.Items.Count)
                    fpsPosition.SelectedIndex = value;
                else if (entry[0] == "classic_bezels") SelectBezel(value != 0 ? "classic" : null);
                else if (entry[0] == "integer_scale") integerScaling.Checked = value != 0;
                else if (entry[0] == "renderer" && value >= 0 && value < RendererToMenu.Length) rendererChoice.SelectedIndex = RendererToMenu[value];
                else if (entry[0] == "movie_filter" && value >= 0 && value < 2) movieFilter.SelectedIndex = value;
                else if (entry[0] == "movie_4_3") movieFourThree.Checked = value != 0;
                else if (entry[0] == "crop_edges") cropEdges.Checked = value != 0;
                else if (entry[0] == "fullscreen_start") fullscreenAtStartup.Checked = value != 0;
                else if (entry[0] == "driver_fullscreen" && value != 0) fullscreenAtStartup.Checked = true;  // opção antiga
                else if (entry[0] == "startup_monitor" && value >= 0 && value < monitorChoice.Items.Count) monitorChoice.SelectedIndex = value;
                else if (entry[0] == "overlay_open") showOverlayAtStartup.Checked = value != 0;
                else if (entry[0] == "panel_position" && value >= 0 && value < PanelPositions.Length) panelPosition.SelectedIndex = value;
                else if (entry[0] == "initial_volume") defaultVolume.Value = Math.Max(0, Math.Min(100, value));
                else if (entry[0] == "player_two") enablePlayerTwo.Checked = value != 0;
            }
            if (!launcherFile || !stablePreferences)
            {
                // primeira execução: começa no perfil indicado para este computador
                rendererChoice.SelectedIndex = 0;
                ApplyProfile(RecommendedProfile());
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    readonly Timer preferenceWriteTimer = new Timer { Interval = 250 };
    bool preferencesPending, tvPreferencesPending;

    void SchedulePreferenceWrite()
    {
        preferenceWriteTimer.Stop();
        preferenceWriteTimer.Start();
    }

    void FlushPendingPreferences()
    {
        preferenceWriteTimer.Stop();
        if (preferencesPending)
        {
            preferencesPending = false;
            WritePreferences();
            UpdateSessionSummary();
        }
        if (tvPreferencesPending)
        {
            tvPreferencesPending = false;
            WriteTvPreferences();
        }
    }

    void SavePreferences()
    {
        if (loading) return;
        preferencesPending = true;
        SchedulePreferenceWrite();
    }

    void WritePreferences()
    {
        try
        {
            Directory.CreateDirectory(LauncherDataFolder);
            var lines = new[] {
                "video_adapter=" + (videoAdapter.SelectedIndex > 0 ? videoAdapter.Text : ""),  // inclui "Economia de bateria"
                "pgxp_textures=" + (perspectiveTextures.Checked ? "1" : "0"),
                "true_color=" + (trueColor.Checked ? "1" : "0"),
                "smooth_hud=" + (smoothHud.Checked ? "1" : "0"),
                "hd_textures=" + (hdTextures.Checked ? "1" : "0"),
                "races_60=" + (races60.Checked ? "1" : "0"),
                "texture_lod=" + (textureLod.Checked ? "1" : "0"),
                "gpu_aa=" + (gpuAntiAliasing.Checked ? "1" : "0"),
                "texture_filter=" + textureFilter.SelectedIndex,
                "color_grade=" + colorGrade.SelectedIndex,
                "video_sync=" + (videoSync.Checked ? "1" : "0"),
                "show_fps=" + (showFps.Checked ? "1" : "0"),
                "fps_position=" + fpsPosition.SelectedIndex,
                "bezel=" + (bezelChoice.SelectedIndex >= FirstImportedBezel ? Path.GetFileName(bezelFiles[bezelChoice.SelectedIndex - FirstImportedBezel])
                    : bezelChoice.SelectedIndex >= 1 ? BuiltInBezelKeys[bezelChoice.SelectedIndex - 1] : ""),


                "stability_tuned=1",
                "metric_speedometer=" + (metricSpeedometer.Checked ? "1" : "0"),
                "cas_strength=" + casStrength.SelectedIndex,

                "scale=" + InternalScales[scale.SelectedIndex], "aspect=" + aspect.SelectedIndex,
                "pgxp=" + (pgxp.Checked ? "1" : "0"), "output_filter=" + MenuFilterToSaved[outputFilter.SelectedIndex], "integer_scale=" + (integerScaling.Checked ? "1" : "0"), "renderer=" + RendererValue, "movie_filter=" + movieFilter.SelectedIndex, "movie_4_3=" + (movieFourThree.Checked ? "1" : "0"), "crop_edges=" + (cropEdges.Checked ? "1" : "0"), "fullscreen_start=" + (fullscreenAtStartup.Checked ? "1" : "0"), "player_two=" + (enablePlayerTwo.Checked ? "1" : "0"), "startup_monitor=" + monitorChoice.SelectedIndex, "overlay_open=" + (showOverlayAtStartup.Checked ? "1" : "0"), "panel_position=" + Math.Max(0, panelPosition.SelectedIndex), "initial_volume=" + defaultVolume.Value
            };
            WriteAtomic(Preferences, Encoding.UTF8.GetBytes(String.Join(Environment.NewLine, lines) + Environment.NewLine), false);
        }
        catch (IOException) { status.Text = Translate("Não foi possível salvar as configurações nesta pasta."); }
        catch (UnauthorizedAccessException) { status.Text = Translate("Sem permissão para salvar as configurações nesta pasta."); }
    }

    // IDs 2 and 3 are Sharp and Adaptive in the existing preference file.
    // Valores salvos: 0 vizinho, 1 bilinear, 2 nitidez leve, 3 adaptativo, 4 CAS, 5 FSR 1, 6 CRT.
    // Bilinear e adaptativo viram FSR 1; nitidez leve vira CAS.
    static readonly int[] SavedFilterToMenu = { 0, 1, 2, 1, 2, 1, 3, 4 };
    static readonly int[] MenuFilterToSaved = { 0, 5, 4, 6, 7 };
    // Valores salvos seguem RenderDrivers. Tudo que não é Vulkan usa Direct3D 11, onde os filtros de GPU funcionam
    // (a opção "Automática" do SDL escolhia Direct3D 9).
    static readonly int[] RendererToMenu = { 0, 0, 0, 0, 0, 0, 1 };
    static readonly int[] MenuToRenderer = { 1, 6 };
    bool UsesFullScreenFilter { get { return outputFilter.SelectedIndex == 1 || outputFilter.SelectedIndex == 2; } }
    int RendererValue { get { return MenuToRenderer[Math.Max(0, rendererChoice.SelectedIndex)]; } }
    bool UseModernRuntime { get { return File.Exists(UnifiedRuntime); } }

    string SelectedRuntime()
    {
        return raToken == null ? UnifiedRuntime : AchievementsRuntime;
    }

    void UpdateSessionSummary()
    {
        int profileIndex = MatchingProfile();
        bool preset = profileIndex >= 0;
        string[] names = TvProfileNames;
        string profile = preset ? names[profileIndex] : "Personalizado";
        int recommended = RecommendedProfile();
        profileSummary.Text = "Perfil atual · " + profile + "   ·   Indicado para este PC: " + names[recommended] +
            " (" + recommendedReason + ")";
        for (int i = 0; i < profileButtons.Count; i++)
        {
            bool active = preset && i == profileIndex;
            profileButtons[i].BackColor = active ? Blue : Card;
            profileButtons[i].FlatAppearance.MouseOverBackColor = ControlPaint.Light(active ? Blue : Card, 0.18f);
        }
    }

    int EffectiveRenderDriver()
    {
        int selected = RendererValue;
        return selected == 6 && !X86Runtime && !ArmHost ? 6 : 1;
    }

    string GameOptions(bool gt2 = false, bool pal = false)
    {
        int selectedScale = InternalScales[scale.SelectedIndex];
        if (selectedScale == 0)
        {
            var monitor = Screen.FromControl(this);
            var area = dashboardFullscreen || fullscreenAtStartup.Checked ? monitor.Bounds.Size :
                new Size(Math.Max(1, ClientSize.Width - (showOverlayAtStartup.Checked ? 291 : 24)),
                    Math.Max(1, ClientSize.Height - CaptionHeight - 70));
            int height = area.Height;
            // com a placa de vídeo desenhando, a escala que mais se aproxima da altura da tela
            // (1080p: 4×, 1440p: 6×, 4K: 8×); com o processador, o de antes
            selectedScale = drawMode != 2 ? Math.Max(2, Math.Min(8, height / 240 == 5 || height / 240 == 7 ? height / 240 - 1 : height / 240))
                : height <= 240 ? 1 : height <= 1080 ? 2 : 4;
            if (videoAdapter.SelectedIndex > 0 && videoAdapter.Text == PowerSavingChoice)
                selectedScale = Math.Min(2, selectedScale);
        }
        // o motor de 32 bits não tem memória para o 8× quando o processador desenha
        // (com a placa de vídeo a imagem fica na memória dela; se a placa faltar, o motor volta a 4×)
        if (X86Runtime && selectedScale > 4 && drawMode == 2) selectedScale = 4;
        bool modern = gt2 || UseModernRuntime;
        int driver = EffectiveRenderDriver();

        return " --scale " + selectedScale
            + " --aspect " + new[] { "4:3", "16:9", "fill", "21:9" }[aspect.SelectedIndex]
            + (pgxp.Checked ? " --pgxp" : " --no-pgxp")
            + (modern && trueColor.Checked ? " --true-color --no-dither" : " --dither")
            + new[] { " --nearest-filter", " --fsr",
                " --cas --cas-strength " + new[] { "15", "25", "40" }[Math.Max(0, casStrength.SelectedIndex)],
                " --crt-shader", " --bilinear-filter" }[Math.Max(0, outputFilter.SelectedIndex)]
            + (modern && textureFilter.SelectedIndex > 0
                ? " --linear-polygons --texture-filter " + (textureFilter.SelectedIndex == 2 ? "jinc2" : "bilinear") : "")
            + (modern && smoothHud.Checked ? " --smooth-hud" : "")
            + (modern && hdTextures.Checked ? " --hd-menu-images" : "")  // letras e HUD em HD: GT1 e GT2
            + (gt2 && gt2DrawDistance ? " --gt2-draw-distance" : "")
            + (modern && !pal && races60.Checked ? " --gt60-rev1" : "")  // corridas a 60 fps: GT1 e GT2
            + (modern && textureLod.Checked ? " --texture-lod" : "")
            + (modern && gpuAntiAliasing.Checked ? " --gpu-aa" : "")
            + (modern && colorGrade.SelectedIndex > 0 && colorLut == 0 ? " --color-grade " + (colorGrade.SelectedIndex == 1 ? "vivid" : "cinema") : "")
            + (modern && !pal && metricSpeedometer.Checked ? " --kmh" : "")  // km/h (e kg, m) também no GT2
            + (modern && videoSync.Checked ? " --vsync" : "")
            + (modern && pgxp.Checked && perspectiveTextures.Checked ? " --pgxp-textures" : "")
            + (modern && pgxp.Checked && perspectiveTextures.Checked ? " --pgxp-colors" : "")
            + (enablePlayerTwo.Checked ? "" : " --disable-player-two")
            + (integerScaling.Checked && !UsesFullScreenFilter ? " --integer-scale" : "")
            + (driver == 0 ? "" : " --video-driver " + RenderDrivers[driver])
            + (movieFilter.SelectedIndex == 0 ? "" : " --nearest-fmv")
            + (movieFourThree.Checked ? "" : " --fmv-follow-aspect")
            + (cropEdges.Checked ? " --crop-overscan" : "")
            + TvEffectOptions();  // SMAA, brilho das luzes e filtro de cor (GT-Settings-TV.cs)
    }

    void RefreshMemory()
    {
        if (!loading) UpdateSessionSummary();
        string folder = MemoryCardFolder;
        bool first = File.Exists(Path.Combine(folder, "memcard1.mcd"));
        bool second = File.Exists(Path.Combine(folder, "memcard2.mcd"));
        memory.Text = first && second ? "2 cartões disponíveis.\nGravação automática." : "Cartões criados ao jogar.\nGravação automática.";
        backup.Enabled = first && !busy;
        backupSecond.Enabled = second && !busy;
    }

    void BackupMemory(int slot)
    {
        using (var dialog = new SaveFileDialog())
        {
            dialog.Filter = "Memory Card (*.mcd)|*.mcd";
            dialog.FileName = "Gran Turismo - cartão " + slot + ".mcd";
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                string folder = MemoryCardFolder;
                File.Copy(Path.Combine(folder, "memcard" + slot + ".mcd"), dialog.FileName, true);
                status.Text = Translate("Cópia do Memory Card exportada.");
            }
            catch (IOException ex) { status.Text = ex.Message; }
            catch (UnauthorizedAccessException ex) { status.Text = ex.Message; }
        }
    }

    static Label LabelAt(string text, int x, int y, int w, int h, int size, Color color, bool bold)
    {
        var label = new Label();
        StyleLabel(label, text, x, y, w, h, size, color, bold);
        return label;
    }

    static void StyleLabel(Label label, string text, int x, int y, int w, int h, int size, Color color, bool bold)
    {
        label.Bounds = new Rectangle(x, y, w, h);
        label.Text = text;
        label.TextAlign = ContentAlignment.MiddleLeft;
        label.ForeColor = color;
        label.BackColor = Color.Transparent;
        label.Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
    }

    static void StyleButton(Button button, string text, int x, int y, int w, int h, Color color)
    {
        button.Bounds = new Rectangle(x, y, w, h);
        button.Text = Translate(text);
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = ControlPaint.Light(color, 0.18f);
        button.BackColor = color;
        button.ForeColor = Color.White;
        button.Font = new Font("Segoe UI", 11, FontStyle.Bold);
        button.Cursor = Cursors.Hand;
    }

    string discImportFile, discImportMessage, discImportError;
    int discImportPercent = -1;
    int discImportMode = -1;
    bool discImportFinished, discImportSucceeded;

    void ShowDiscImport(string message, int percent, bool finished = false, bool succeeded = false)
    {
        discImportMessage = message;
        discImportPercent = percent;
        discImportFinished = finished;
        discImportSucceeded = succeeded;
        pictureHome.RefreshDiscImport();
    }

    async Task PrimaryAction(int gt2Mode = -1, bool discListFresh = false)
    {
        if (busy || choosingDisc || checkingPlayDisc) return;
        choosingDisc = true;
        try
        {
            if (!discListFresh) await RefreshInstalledDiscs();
            if (IsDisposed || Disposing || busy) return;
            int slot = gt2Mode + 1;
            if (installedDiscs[slot] != null) { await Play(gt2Mode, discListFresh: true); return; }
            using (var picker = new OpenFileDialog {
                Title = Translate("Selecionar disco de Gran Turismo"),
                Filter = Translate("Disco de Gran Turismo") + "|*.bin;*.cue;*.chd;*.iso"
            })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                string source = picker.FileName;
                busy = true;
                discImportMode = gt2Mode;
                discImportFile = Path.GetFileName(source);
                discImportError = null;
                ShowDiscImport("Validando imagem…", -1);
                var progress = new Progress<int>(percent => {
                    if (!IsDisposed && !discImportFinished && discImportPercent >= -1)
                        ShowDiscImport("Copiando imagem…", percent);
                });
                try
                {
                    var target = await Task.Run(() => InstallOwnDisc(source, slot, progress));
                    ShowDiscImport("Confirmando disco…", -2);
                    if (!await ConfirmImportedDisc(target, slot))
                        throw new IOException("A imagem copiada não foi reconhecida na pasta game.");
                    ShowDiscImport("Disco instalado", 100, true, true);
                }
                catch (Exception ex)
                {
                    discImportError = ex.Message;
                    ShowDiscImport("Instalação não concluída", -1, true);
                }
                finally { busy = false; UpdateInstallControls(); }
            }
        }
        finally { choosingDisc = false; }
    }

    async Task<bool> ConfirmImportedDisc(string target, int slot)
    {
        await RefreshInstalledDiscs(refreshAfterPending: true);
        if (String.Equals(americanDiscs[slot], target, StringComparison.OrdinalIgnoreCase) ||
            String.Equals(europeanDiscs[slot], target, StringComparison.OrdinalIgnoreCase)) return true;
        // A preferred copy of this edition may win the scan.
        int edition = await Task.Run(() => IdentifyDisc(target));
        return (edition == slot && americanDiscs[slot] != null) ||
            (edition == slot + 3 && europeanDiscs[slot] != null);
    }

    static string InstallOwnDisc(string source, int expectedSlot, IProgress<int> progress)
    {
        string image = Path.GetExtension(source).Equals(".cue", StringComparison.OrdinalIgnoreCase) ? ResolveBin(source) : source;
        int slot = IdentifyDisc(image);
        if (slot != expectedSlot && slot != expectedSlot + 3)
            throw new IOException("A imagem não corresponde ao jogo ou modo selecionado. Use um disco compatível em CHD, BIN, CUE ou ISO de 2352 bytes.");
        Directory.CreateDirectory(InstallFolder);
        string target = Path.Combine(InstallFolder, Path.GetFileName(image));
        if (image.Equals(target, StringComparison.OrdinalIgnoreCase)) return target;
        string partial = Path.Combine(InstallFolder, DiscImportTempPrefix + Guid.NewGuid().ToString("N") + Path.GetExtension(image));
        try
        {
            using (var input = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[1024 * 1024];
                long copied = 0, total = input.Length;
                int reported = 0, count;
                progress.Report(0);
                while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, count);
                    copied += count;
                    int percent = Math.Min(99, (int)(copied * 100 / total));
                    if (percent != reported) progress.Report(reported = percent);
                }
            }
            if (IdentifyDisc(partial) != slot)
                throw new IOException("A cópia temporária do disco não passou na validação.");
            File.Move(partial, target);
        }
        finally { if (File.Exists(partial)) File.Delete(partial); }
        return target;
    }

    static string ResolveBin(string path)
    {
        if (Path.GetExtension(path).Equals(".cue", StringComparison.OrdinalIgnoreCase))
        {
            string cue = File.ReadAllText(path);
            var files = Regex.Matches(cue, @"^\s*FILE[ \t]+(?:""([^""]+)""|([^\s""]+))[ \t]+BINARY[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            var tracks = Regex.Matches(cue, @"^[ \t]*TRACK[ \t]+\d+[ \t]+([^\r\n]+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            if (files.Count != 1 || tracks.Count != 1 || !tracks[0].Groups[1].Value.Trim().Equals("MODE2/2352", StringComparison.OrdinalIgnoreCase) ||
                !Regex.IsMatch(cue, @"^[ \t]*INDEX[ \t]+01[ \t]+00:00:00[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.IgnoreCase))
                throw new IOException("Use um CUE com uma faixa MODE2/2352 iniciando em 00:00:00.");
            var name = files[0].Groups[1].Success ? files[0].Groups[1].Value : files[0].Groups[2].Value;
            string folder = Path.GetDirectoryName(Path.GetFullPath(path));
            string prefix = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            const string invalidPath = "O CUE deve referenciar um BIN dentro da pasta do disco.";
            if (Path.IsPathRooted(name) || name.IndexOf(':') >= 0) throw new IOException(invalidPath);
            path = Path.GetFullPath(Path.Combine(folder, name));
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || path.Length == prefix.Length)
                throw new IOException(invalidPath);
            // A child junction or symbolic link could redirect an otherwise local reference.
            string current = folder;
            foreach (string part in path.Substring(prefix.Length).Split(Path.DirectorySeparatorChar))
            {
                current = Path.Combine(current, part);
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new IOException(invalidPath);
            }
        }
        var info = new FileInfo(path);
        if (!info.Exists) throw new IOException("O arquivo BIN referenciado pelo CUE não foi encontrado.");
        if (info.Length < 2352 || info.Length % 2352 != 0)
            throw new IOException("O BIN precisa conter setores brutos de 2352 bytes.");
        return path;
    }

    Action<int> discRegionController;

    string ChooseDiscRegion(string title, string american, string european)
    {
        using (var dialog = new Form {
            Text = title, ClientSize = new Size(410, 112), AutoScaleMode = AutoScaleMode.Dpi,
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
            BackColor = Color.FromArgb(18, 24, 33), ForeColor = Color.White
        })
        {
            dialog.Controls.Add(LabelAt(Translate("Qual versão você quer jogar?"), 18, 12, 375, 30, 11, Color.White, true));
            var usa = new LauncherButton();
            var pal = new LauncherButton();
            StyleButton(usa, Translate("Estados Unidos"), 18, 52, 180, 42, Blue);
            StyleButton(pal, Translate("Europa"), 212, 52, 180, 42, Color.FromArgb(137, 36, 53));
            usa.DialogResult = DialogResult.Yes;
            pal.DialogResult = DialogResult.No;
            dialog.Controls.AddRange(new Control[] { usa, pal });
            dialog.ActiveControl = usa;
            dialog.KeyPreview = true;
            dialog.KeyDown += (sender, e) => {
                if (e.KeyCode == Keys.Escape) dialog.DialogResult = DialogResult.Cancel;
                else if (e.KeyCode == Keys.Left) usa.Focus();
                else if (e.KeyCode == Keys.Right) pal.Focus();
            };
            discRegionController = pressed => {
                if ((pressed & PadLeft) != 0) usa.Focus();
                if ((pressed & PadRight) != 0) pal.Focus();
                if ((pressed & PadBack) != 0) dialog.DialogResult = DialogResult.Cancel;
                else if ((pressed & PadConfirm) != 0) dialog.DialogResult = pal.Focused ? DialogResult.No : DialogResult.Yes;
            };
            try
            {
                var result = dialog.ShowDialog(this);
                return result == DialogResult.Yes ? american : result == DialogResult.No ? european : null;
            }
            finally { discRegionController = null; }
        }
    }

    async Task Play(int gt2Disc = -1, string resumeDisc = null, bool discListFresh = false)
    {
        bool gt2 = gt2Disc >= 0;
        if (busy) return;
        string title = gt2 ? "Gran Turismo 2" : "Gran Turismo";
        int slot = gt2 ? gt2Disc + 1 : 0;
        if (checkingPlayDisc) return;
        if (!discListFresh)
        {
            checkingPlayDisc = true;
            try { await RefreshInstalledDiscs(); }
            finally { checkingPlayDisc = false; }
            if (IsDisposed || Disposing || busy) return;
        }
        string discPath = resumeDisc;
        if (resumeDisc != null && resumeDisc != americanDiscs[slot] && resumeDisc != europeanDiscs[slot])
        {
            resumeNext = false;
            status.Text = Translate("O disco da sessão não está mais disponível.");
            return;
        }
        if (discPath == null)
        {
            string american = americanDiscs[slot], european = europeanDiscs[slot];
            discPath = american ?? european;
            if (american != null && european != null)
            {
                string pickerTitle = gt2 ? (gt2Disc == 0 ? "Gran Turismo 2 — Arcade" : Translate("Gran Turismo 2 — Simulação")) : title;
                discPath = ChooseDiscRegion(pickerTitle, american, european);
                if (discPath == null) return;
            }
        }
        bool pal = discPath != null && discPath == europeanDiscs[slot];
        string runtime = pal || (gt2 && gt2DrawDistance) ? UnifiedRuntime : SelectedRuntime();
        string workingFolder = GameSessionFolder(gt2Disc, pal);
        string error = !File.Exists(runtime) ? Translate("Motor indisponível:") + " " + Path.GetFileName(runtime)
            : !File.Exists(discPath) ? Translate("Disco compatível ausente na pasta game.") : null;
        if (error != null)
        {
            status.Text = error;
            if (gt2) MessageBox.Show(this, error, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        busy = true;
        // GT1 e GT2 usam os mesmos cartões 1 e 2 (data\memory_card\memcard1/2.mcd, sincronizados com a pasta escolhida)
        bool cardConflict;
        if (!SyncMemoryCards(true) || !ShareSessionCards(workingFolder, true, out cardConflict)) { busy = false; return; }
        SavePreferences();
        FlushPendingPreferences();
        sessionGt2 = gt2;
        sessionPal = pal;
        sessionFolder = workingFolder;
        UpdateLiveBezelLabel();
        bool modern = gt2 || UseModernRuntime;
        string options = GameOptions(gt2, pal) + (gt2 ? " --gt2-disc" : "") + (resumeNext ? " --load-state 99" : "");
        bool vulkan = modern && EffectiveRenderDriver() == 6;
        string adapter = modern && videoAdapter.SelectedIndex > 0 ? videoAdapter.Text : null;
        RefreshMemory();
        play.Enabled = false;
        status.Text = String.Format(Translate("Abrindo {0}…"), title);
        // Tela cheia ao iniciar usa a mesma sessão do jogo em janela: Esc volta para a janela com o painel.
        bool startFullscreen = modern && (fullscreenAtStartup.Checked || (resumeNext && relaunchFullscreen));
        resumeNext = false;
        try
        {
            BeginGameView();
            var host = gameView.Handle;
            await Task.Run(() => RunDisk(discPath, options, host, runtime, workingFolder, vulkan, adapter, child => BeginInvoke(new Action(() => {
                activeWindow = child;
                if (volume.Value != 100) SendGameCommand(13, volume.Value);
                overlayTimer.Start();
                gameNotice.Text = String.Format(Translate("{0} em execução"), title);
                fullButton.Enabled = stopButton.Enabled = sessionMenu.Enabled = true;
                if ((restoreDashboardFullscreen || startFullscreen) && !fullscreen) ToggleFullscreen();
                LayoutGame();
                FocusGame();
            }))));
            status.Text = Translate("Pronto para jogar novamente.");
        }
        catch (Exception ex)
        {
            status.Text = ex.Message;
            MessageBox.Show(this, ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            gameSettingsOpen = false;
            EndGameView();
            if (ShareSessionCards(workingFolder, false, out cardConflict)) SyncMemoryCards(false);
            else if (cardConflict)
                MessageBox.Show(this, Translate("O cartão da sessão e o cartão global foram preservados. Abra o mesmo jogo para escolher qual versão usar."),
                    "Memory Card", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            CheckEightTimesFallback(workingFolder);
            sessionGt2 = sessionPal = false;
            sessionFolder = null;
            busy = false;
            RefreshMemory();
            UpdateInstallControls();
            if (relaunchAfterGame)
            {
                // configurações aplicadas por cima do jogo: abre de novo, do ponto em que estava
                relaunchAfterGame = false;
                resumeNext = relaunchFromState;
                BeginInvoke(new Action(async () => await Play(gt2Disc, discPath)));
            }
            else
            {
                foreach (string path in ResumeStates(workingFolder))
                {
                    try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }
    }

    static string Quote(string value) { return "\"" + value + "\""; }

    static void ExtractChd(string path, string cue, string bin)
    {
    var extract = new ProcessStartInfo(ChdTool,
        "extractcd -i " + Quote(path) + " -o " + Quote(cue) + " -ob " + Quote(bin));
    extract.UseShellExecute = false;
    extract.CreateNoWindow = true;
    extract.RedirectStandardError = true;
    using (var tool = Process.Start(extract))
    {
        var error = tool.StandardError.ReadToEnd();
        tool.WaitForExit();
        if (tool.ExitCode != 0)
        {
            var detail = error.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(line => !line.Contains("%"));
            throw new IOException("Falha ao extrair o CHD." + (detail == null ? "" : " " + detail.Trim()));
        }
    }
    }

    const string PowerSavingChoice = "Economia de bateria (placa integrada)";
    bool PowerSavingSelected { get { return videoAdapter.SelectedIndex > 0 && videoAdapter.Text == PowerSavingChoice; } }

    static void RunDisk(string path, string options, IntPtr host, string runtime, string workingFolder, bool vulkan, string adapter, Action<IntPtr> started)
    {
        // "Economia de bateria": o motor pede ao Windows a placa que gasta menos (a integrada)
        bool powerSaving = adapter == PowerSavingChoice;
        if (powerSaving) adapter = null;
        bool standalone = host == IntPtr.Zero;
        var game = new ProcessStartInfo(runtime,
            Quote(path) + options + (standalone ? "" : " --launcher-host " + host.ToInt64()));
        Directory.CreateDirectory(workingFolder);
        game.WorkingDirectory = workingFolder;
        game.UseShellExecute = false;
        // O modo nativo experimental só fica disponível ao executar o motor diretamente.
        game.EnvironmentVariables.Remove("GT2_NATIVE");
        game.EnvironmentVariables.Remove("GT_RA_USER");
        game.EnvironmentVariables.Remove("GT_RA_TOKEN");
        // jogo e launcher na mesma escala do Windows: a janela embutida não fica deslocada nem ampliada
        if (DpiAware) game.EnvironmentVariables["SDL_WINDOWS_DPI_AWARENESS"] = "system";
        if (vulkan)
        {
            string dxgi = Path.Combine(VulkanDirectory, "dxgi.dll");
            string d3d11 = Path.Combine(VulkanDirectory, "d3d11.dll");
            if (!File.Exists(dxgi) || !File.Exists(d3d11))
                throw new IOException("Os componentes Vulkan (DXVK) precisam estar em system/video-vulkan.");
            game.EnvironmentVariables["GT_DXVK_DXGI"] = dxgi;
            game.EnvironmentVariables["GT_DXVK_D3D11"] = d3d11;
            if (adapter != null) game.EnvironmentVariables["DXVK_FILTER_DEVICE_NAME"] = adapter;
        }
        else if (adapter != null) game.EnvironmentVariables["GT_DXGI_ADAPTER"] = adapter;
        if (powerSaving) game.EnvironmentVariables["GT_GPU_POWER_SAVING"] = "1";
        if (vulkan || adapter != null) game.EnvironmentVariables["GT_REQUIRE_VIDEO_BACKEND"] = "1";
        File.WriteAllLines(Path.Combine(workingFolder, "launcher-session.log"), new[] {
            DateTimeOffset.Now.ToString("o"), "Runtime SHA256: " + HashFile(runtime),
            "Requested: " + game.Arguments, "GPU: " + (adapter ?? (powerSaving ? "Economia de bateria" : "Auto")),
            "Backend: " + (vulkan ? "Vulkan via DXVK" : "Direct3D 11"),
            "Effective settings: gt.log"
        });
        if (runtime == AchievementsRuntime)
        {
            game.EnvironmentVariables["GT_RA_USER"] = raUser;
            game.EnvironmentVariables["GT_RA_TOKEN"] = raToken;
        }
        Process startedProcess;
        try { startedProcess = Process.Start(game); }
        finally
        {
            game.EnvironmentVariables.Remove("GT_RA_USER");
            game.EnvironmentVariables.Remove("GT_RA_TOKEN");
        }
        using (var process = startedProcess)
        {
            if (standalone)
            {
                for (int attempt = 0; attempt < 400 && !process.HasExited; ++attempt)
                {
                    process.Refresh();
                    IntPtr windowHandle = process.MainWindowHandle;
                    if (windowHandle != IntPtr.Zero)
                    {
                        started(windowHandle);
                        break;
                    }
                    System.Threading.Thread.Sleep(100);
                }
                process.WaitForExit();
                if (process.ExitCode != 0)
                    throw new IOException("O jogo encerrou com erro. Consulte gt.log em Sobre.");
                return;
            }
            IntPtr window = IntPtr.Zero;
            // até 40 s: em PCs lentos ou em 8× o jogo pode demorar para criar a janela
            for (int i = 0; i < 400 && !process.HasExited; i++)
            {
                window = GetWindow(host, 5);
                if (window != IntPtr.Zero) break;
                System.Threading.Thread.Sleep(100);
            }
            if (window == IntPtr.Zero)
            {
                if (!process.HasExited) process.Kill();
                process.WaitForExit();
                throw new IOException(vulkan || adapter != null
                    ? "A apresentação selecionada não iniciou. Confira o driver e a GPU em Qualidade de vídeo, ou escolha Direct3D 11 com GPU automática. Consulte o log do jogo em Sobre."
                    : "O jogo não abriu dentro do launcher. Consulte o log em Sobre e confira a revisão da imagem.");
            }
            started(window);
            process.WaitForExit();
            if (process.ExitCode == 74) throw new IOException("Falha ao gravar o Memory Card. Confira o espaço e as permissões da pasta data.");
            if (process.ExitCode != 0)
                throw new IOException("O jogo encerrou com erro. Confira a revisão da imagem e consulte o log em Sobre.");
        }
    }

    readonly Panel gameView = new Panel { BackColor = Color.Black };
    static readonly string BezelsFolder = Path.Combine(DataFolder, "overlays");
    readonly ComboBox bezelChoice = new ComboBox();
    readonly List<string> bezelFiles = new List<string>();
    readonly PictureBox bezelPreview = new PictureBox();
    // ---- molduras laterais ------------------------------------------------------------------
    // Sete estilos, cada um em versão GT1 e GT2 (só o logotipo muda): logotipo do jogo à esquerda,
    // "GT RECOMP" à direita. O desenho é feito para 1080 linhas e escala com a altura da tela.
    static readonly string[] BezelStyles = { "classic", "pista", "carbono", "neon", "prata", "vermelho", "arena" };
    static readonly string[] BezelStyleNames = { "Clássica", "Pista Azul", "Carbono", "Noite Neon", "Prata", "Vermelho Corrida", "Arena" };
    static readonly string[] BuiltInBezelKeys = BezelStyles.Concat(BezelStyles.Select(style => style + "-gt2")).ToArray();
    static readonly string[] BuiltInBezelNames =
        BezelStyleNames.Select(name => "GT1 · " + name).Concat(BezelStyleNames.Select(name => "GT2 · " + name)).ToArray();
    static readonly int FirstImportedBezel = 1 + BuiltInBezelKeys.Length;
    // moldura de cada jogo quando nenhuma foi escolhida: a Clássica do próprio jogo
    static string DefaultBezelFor(int game) { return game == 2 ? "classic-gt2" : "classic"; }
    // nomes das molduras de versões anteriores
    static string CurrentBezelKey(string key)
    {
        switch (key)
        {
            case "grafite": return "carbono";
            case "corrida": return "pista";
            default: return key;
        }
    }
    static readonly Color BezelBlue = Color.FromArgb(47, 107, 255), BezelRed = Color.FromArgb(232, 33, 58);

    static Action<Graphics, Rectangle, bool> BuiltInBezelPainter(int selectedIndex)
    {
        string key = BuiltInBezelKeys[Math.Max(0, Math.Min(BuiltInBezelKeys.Length - 1, selectedIndex - 1))];
        int game = key.EndsWith("-gt2") ? 2 : 1;
        string style = game == 2 ? key.Substring(0, key.Length - 4) : key;
        return (graphics, bounds, left) => PaintBezel(graphics, bounds, left, style, game);
    }

    static void FillVertical(Graphics g, Rectangle r, params object[] stops)
    {
        using (var brush = new LinearGradientBrush(new Rectangle(r.X, r.Y - 1, Math.Max(1, r.Width), r.Height + 2), Color.Black, Color.Black, 90f))
        {
            int n = stops.Length / 2;
            var blend = new ColorBlend(n) { Colors = new Color[n], Positions = new float[n] };
            for (int i = 0; i < n; i++) { blend.Positions[i] = (float)stops[i * 2]; blend.Colors[i] = (Color)stops[i * 2 + 1]; }
            brush.InterpolationColors = blend;
            g.FillRectangle(brush, r);
        }
    }

    static void Sheen(Graphics g, Rectangle r, bool left, int alpha)
    {
        using (var brush = new LinearGradientBrush(new Rectangle(r.X - 1, r.Y, r.Width + 2, r.Height),
            Color.FromArgb(alpha, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), left ? 0f : 180f))
            g.FillRectangle(brush, r);
    }

    // Faixa vertical junto do jogo: offset é a distância até a borda interna, em pixels de 1080 linhas.
    static void Stripe(Graphics g, Rectangle r, bool left, float scale, float offset, float width, Color color)
    {
        int w = Math.Max(1, (int)Math.Round(width * scale));
        int d = (int)Math.Round(offset * scale);
        int x = left ? r.Right - d - w : r.Left + d;
        using (var brush = new SolidBrush(color)) g.FillRectangle(brush, x, r.Top, w, r.Height);
    }

    static void GlowEdge(Graphics g, Rectangle r, bool left, Color color)
    {
        float inner = left ? r.Right - 2 : r.Left + 1;
        for (int width = 22; width >= 2; width -= 5)
            using (var pen = new Pen(Color.FromArgb(width == 2 ? 255 : 30, color), width))
                g.DrawLine(pen, inner, r.Top, inner, r.Bottom);
    }

    static GraphicsPath RoundedPath(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    static void DrawBezelLogo(Graphics g, Rectangle r, float shift, float scale, int game, Color? plate)
    {
        Bitmap art = game == 2 ? Hero.Logo2 : Hero.Logo;
        if (art == null) return;
        float width = Math.Min(150 * scale, r.Width - 26);
        if (width < 20) return;
        float height = width * art.Height / art.Width;
        float x = r.Left + shift * scale + (r.Width - width) / 2, y = r.Top + (r.Height - height) / 2;
        if (plate.HasValue)
        {
            // a placa tem o tamanho do logotipo do GT1, para as duas versões ficarem iguais
            Bitmap reference = Hero.Logo ?? art;
            float plateHeight = width * reference.Height / reference.Width;
            var box = new RectangleF(x - 14 * scale, r.Top + (r.Height - plateHeight) / 2 - 12 * scale, width + 28 * scale, plateHeight + 24 * scale);
            using (var path = RoundedPath(box, 14 * scale))
            using (var brush = new SolidBrush(plate.Value)) g.FillPath(brush, path);
        }
        var quality = g.InterpolationMode;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(art, x, y, width, height);
        g.InterpolationMode = quality;
    }

    // "GT" grande com "RECOMP" espaçado embaixo, entre dois filetes.
    // gt: cor do GT, ou nulo para azul e vermelho, ou metal para o prateado.
    static void DrawWordmark(Graphics g, Rectangle r, float shift, float scale, Color? gt, bool metal, Color? shadow,
        Color? outline, Color? glow, Color text, Color line)
    {
        float s = Math.Min(scale, (r.Width - 24) / 150f);
        if (s < .25f) return;
        float cx = r.Left + shift * scale + r.Width / 2f, cy = r.Top + r.Height / 2f;
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        FontFamily family = null;
        foreach (string name in new[] { "Segoe UI Black", "Arial Black" })
        {
            try { family = new FontFamily(name); break; }
            catch (ArgumentException) { }
        }
        if (family == null) family = new FontFamily(System.Drawing.Text.GenericFontFamilies.SansSerif);
        using (family)
        using (var format = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center })
        using (var path = new GraphicsPath())
        {
            float size = 84 * s;
            path.AddString("GT", family, (int)FontStyle.Italic, size, new PointF(0, 0), format);
            RectangleF box = path.GetBounds();
            using (var move = new Matrix()) { move.Translate(cx - (box.Left + box.Width / 2), cy - box.Bottom); path.Transform(move); }
            box = path.GetBounds();
            if (glow.HasValue)
                for (int width = 26; width >= 6; width -= 6)
                    using (var pen = new Pen(Color.FromArgb(40, glow.Value), width * s) { LineJoin = LineJoin.Round })
                        g.DrawPath(pen, path);
            if (shadow.HasValue)
                using (var move = new Matrix())
                using (var copy = (GraphicsPath)path.Clone())
                using (var brush = new SolidBrush(shadow.Value))
                {
                    move.Translate(5 * s, 5 * s);
                    copy.Transform(move);
                    g.FillPath(brush, copy);
                }
            Brush fill;
            if (metal)
            {
                var gradient = new LinearGradientBrush(new RectangleF(box.X, box.Y - 1, box.Width, box.Height + 2), Color.White, Color.White, 90f);
                gradient.InterpolationColors = new ColorBlend(3) {
                    Colors = new[] { Color.White, Color.FromArgb(143, 151, 166), Color.FromArgb(227, 231, 239) },
                    Positions = new[] { 0f, .55f, 1f } };
                fill = gradient;
            }
            else if (gt.HasValue) fill = new SolidBrush(gt.Value);
            else
            {
                var split = new LinearGradientBrush(new RectangleF(box.X - 1, box.Y, box.Width + 2, box.Height), BezelBlue, BezelRed, 0f);
                split.InterpolationColors = new ColorBlend(4) {
                    Colors = new[] { BezelBlue, BezelBlue, BezelRed, BezelRed }, Positions = new[] { 0f, .48f, .52f, 1f } };
                fill = split;
            }
            using (fill) g.FillPath(fill, path);
            if (outline.HasValue)
                using (var pen = new Pen(outline.Value, 3 * s)) g.DrawPath(pen, path);
        }
        // RECOMP com letras espaçadas
        using (var font = new Font("Segoe UI", 25 * s, FontStyle.Bold | FontStyle.Italic, GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(text))
        {
            const string word = "RECOMP";
            float spacing = 6 * s;
            var widths = word.Select(c => g.MeasureString(c.ToString(), font, 200, StringFormat.GenericTypographic).Width).ToArray();
            float total = widths.Sum() + spacing * (word.Length - 1), x = cx - total / 2;
            for (int i = 0; i < word.Length; i++)
            {
                g.DrawString(word[i].ToString(), font, brush, x, cy + 12 * s, StringFormat.GenericTypographic);
                x += widths[i] + spacing;
            }
        }
        using (var brush = new SolidBrush(line))
        {
            g.FillRectangle(brush, cx - 62 * s, cy - 92 * s, 124 * s, Math.Max(1, 2 * s));
            g.FillRectangle(brush, cx - 62 * s, cy + 54 * s, 124 * s, Math.Max(1, 2 * s));
        }
        g.SmoothingMode = old;
    }

    static void PaintBezel(Graphics g, Rectangle r, bool left, string style, int game)
    {
        if (r.Width < 1 || r.Height < 1) return;
        float scale = r.Height / 1080f;
        var state = g.Save();
        g.SetClip(r);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        switch (style)
        {
            case "pista":
                FillVertical(g, r, 0f, Color.FromArgb(29, 71, 173), .55f, Color.FromArgb(13, 37, 99), 1f, Color.FromArgb(4, 11, 34));
                Sheen(g, r, left, 36);
                using (var dash = new SolidBrush(Color.FromArgb(20, 255, 255, 255)))
                    for (float y = r.Top + r.Height * .66f; y < r.Bottom; y += 60 * scale)
                        g.FillRectangle(dash, r.Left + r.Width / 2f - 4 * scale, y, 8 * scale, 34 * scale);
                Stripe(g, r, left, scale, 22, 8, Color.FromArgb(238, 241, 247));
                Stripe(g, r, left, scale, 4, 16, BezelRed);
                Stripe(g, r, left, scale, 0, 3, Color.FromArgb(5, 9, 20));
                if (left) DrawBezelLogo(g, r, -12, scale, game, null);
                else DrawWordmark(g, r, 12, scale, Color.White, false, Color.FromArgb(230, BezelRed), null, null, Color.White, Color.FromArgb(115, 255, 255, 255));
                break;
            case "carbono":
                using (var dark = new SolidBrush(Color.FromArgb(24, 25, 29)))
                using (var light = new SolidBrush(Color.FromArgb(34, 36, 41)))
                {
                    g.FillRectangle(dark, r);
                    int cell = Math.Max(4, (int)Math.Round(12 * scale));
                    for (int y = r.Top, row = 0; y < r.Bottom; y += cell, row++)
                        for (int x = r.Left, col = 0; x < r.Right; x += cell, col++)
                            if (((row + col) & 1) == 1) g.FillRectangle(light, x, y, cell, cell);
                }
                FillVertical(g, r, 0f, Color.FromArgb(0, 0, 0, 0), 1f, Color.FromArgb(140, 0, 0, 0));
                using (var metal = new LinearGradientBrush(new Rectangle(r.X, r.Y - 1, r.Width, r.Height + 2), Color.White, Color.White, 90f))
                {
                    metal.InterpolationColors = new ColorBlend(3) {
                        Colors = new[] { Color.FromArgb(217, 221, 229), Color.FromArgb(142, 149, 163), Color.FromArgb(199, 204, 214) },
                        Positions = new[] { 0f, .5f, 1f } };
                    int w = Math.Max(1, (int)Math.Round(10 * scale));
                    g.FillRectangle(metal, left ? r.Right - w : r.Left, r.Top, w, r.Height);
                }
                Stripe(g, r, left, scale, 10, 8, left ? BezelBlue : BezelRed);
                if (left) DrawBezelLogo(g, r, -8, scale, game, null);
                else DrawWordmark(g, r, 8, scale, null, true, Color.FromArgb(150, 0, 0, 0), null, null, Color.FromArgb(213, 218, 228), Color.FromArgb(90, 213, 218, 228));
                break;
            case "neon":
                FillVertical(g, r, 0f, Color.FromArgb(12, 13, 28), 1f, Color.FromArgb(3, 3, 8));
                using (var grid = new Pen(Color.FromArgb(26, 90, 140, 255)))
                {
                    float step = 24 * scale;
                    for (float x = r.Left; x < r.Right; x += step) g.DrawLine(grid, x, r.Top, x, r.Bottom);
                    for (float y = r.Top; y < r.Bottom; y += step) g.DrawLine(grid, r.Left, y, r.Right, y);
                }
                {
                    Color glow = left ? Color.FromArgb(70, 140, 255) : Color.FromArgb(255, 70, 110);
                    GlowEdge(g, r, left, glow);
                    for (int i = 0; i < 3; i++)
                        using (var pen = new Pen(Color.FromArgb(153 - i * 46, glow), 2 * scale))
                        {
                            float top = r.Top + r.Height * .16f + i * 14 * scale, bottom = r.Top + r.Height * .84f - i * 14 * scale;
                            g.DrawLine(pen, r.Left + 20 * scale, top, r.Right - 20 * scale, top);
                            g.DrawLine(pen, r.Left + 20 * scale, bottom, r.Right - 20 * scale, bottom);
                        }
                }
                if (left) DrawBezelLogo(g, r, 0, scale, game, null);
                else DrawWordmark(g, r, 0, scale, Color.FromArgb(230, 20, 8, 16), false, null, Color.FromArgb(255, 122, 149),
                    Color.FromArgb(255, 70, 110), Color.FromArgb(255, 179, 194), Color.FromArgb(153, 255, 70, 110));
                break;
            case "prata":
                FillVertical(g, r, 0f, Color.FromArgb(226, 228, 234), .6f, Color.FromArgb(185, 189, 199), 1f, Color.FromArgb(143, 148, 160));
                using (var brushed = new SolidBrush(Color.FromArgb(13, 0, 0, 0)))
                    for (float y = r.Top; y < r.Bottom; y += 3 * Math.Max(1, scale)) g.FillRectangle(brushed, r.Left, y, r.Width, Math.Max(1, scale));
                Stripe(g, r, left, scale, 0, 6, Color.FromArgb(92, 97, 109));
                Stripe(g, r, left, scale, 12, 6, BezelRed);
                if (left) DrawBezelLogo(g, r, -6, scale, game, Color.FromArgb(42, 45, 54));
                else DrawWordmark(g, r, 6, scale, null, false, Color.FromArgb(46, 0, 0, 0), null, null, Color.FromArgb(42, 45, 54), Color.FromArgb(90, 42, 45, 54));
                break;
            case "vermelho":
                FillVertical(g, r, 0f, Color.FromArgb(200, 22, 42), .6f, Color.FromArgb(125, 11, 23), 1f, Color.FromArgb(51, 4, 10));
                Sheen(g, r, left, 41);
                Stripe(g, r, left, scale, 12, 14, Color.White);
                Stripe(g, r, left, scale, 0, 6, Color.White);
                using (var black = new SolidBrush(Color.FromArgb(17, 17, 17)))
                using (var white = new SolidBrush(Color.FromArgb(242, 242, 242)))
                {
                    float cell = 20 * scale, top = r.Bottom - 4 * cell;
                    for (int row = 0; row < 4; row++)
                        for (int col = 0; r.Left + col * cell < r.Right; col++)
                            g.FillRectangle(((row + col) & 1) == 1 ? black : white, r.Left + col * cell, top + row * cell, cell + .5f, cell + .5f);
                }
                if (left) DrawBezelLogo(g, r, -12, scale, game, Color.FromArgb(217, 10, 10, 14));
                else DrawWordmark(g, r, 12, scale, Color.White, false, Color.FromArgb(115, 0, 0, 0), null, null, Color.White, Color.FromArgb(128, 255, 255, 255));
                break;
            case "arena":
                FillVertical(g, r, 0f, Color.FromArgb(17, 10, 20), 1f, Color.FromArgb(4, 2, 5));
                {
                    Color tone = left ? Color.FromArgb(47, 107, 255) : Color.FromArgb(232, 33, 58);
                    for (int i = -10; i < 40; i++)
                    {
                        float y = r.Top + i * 46 * scale;
                        using (var pen = new Pen(Color.FromArgb(i % 3 == 0 ? 56 : 20, tone), (i % 3 == 0 ? 3 : 1) * scale))
                            g.DrawLine(pen, r.Left, y, r.Right, y - r.Width * .6f);
                    }
                    GlowEdge(g, r, left, left ? Color.FromArgb(70, 140, 255) : Color.FromArgb(255, 60, 80));
                }
                if (left) DrawBezelLogo(g, r, 0, scale, game, null);
                else DrawWordmark(g, r, 0, scale, null, false, null, null, Color.FromArgb(255, 255, 255), Color.FromArgb(232, 234, 242), Color.FromArgb(90, 232, 234, 242));
                break;
            default:  // clássica
                FillVertical(g, r, 0f, OverlayTop, 1f, OverlayBottom);
                Stripe(g, r, left, 1, 0, Math.Min(4, r.Width), left ? PoleBlue : PoleRed);
                if (left) DrawBezelLogo(g, r, 0, scale, game, null);
                else DrawWordmark(g, r, 0, scale, null, false, null, null, null, Color.FromArgb(195, 202, 216), Color.FromArgb(90, 195, 202, 216));
                break;
        }
        g.Restore(state);
    }

    Bitmap bezelArtwork;
    Rectangle gameViewport;
    readonly Button fullButton = new LauncherButton { RacePanel = true, Keycap = "F11" };
    readonly Button stopButton = new LauncherButton { RacePanel = true };
    readonly Label gameNotice = new Label();
    readonly Label devices = new Label();
    readonly ComboBox outputFilter = new ComboBox();
    IntPtr activeWindow;
    FpsBadge fpsBadge;

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    sealed class FpsBadge : Label
    {
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0084) { message.Result = new IntPtr(-1); return; }
            base.WndProc(ref message);
        }
    }

    void UpdateFpsBadge(string info)
    {
        if (fpsBadge == null) return;
        int end = info.IndexOf(" fps", StringComparison.Ordinal);
        double rate;
        if (end > 0 && Double.TryParse(info.Substring(0, end), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out rate) && rate > 0)
            fpsBadge.Text = rate.ToString("0.0") + " FPS";
    }

    void PositionFpsBadge(Rectangle output)
    {
        if (!showFps.Checked || activeWindow == IntPtr.Zero) return;
        if (fpsBadge == null)
        {
            fpsBadge = new FpsBadge {
                Text = "— FPS", BackColor = Surface, ForeColor = Color.White,
                Size = new Size(D(91), D(27)), Font = new Font("Consolas", 11, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter, TabStop = false, AccessibleName = "FPS de saída"
            };
            gameView.Controls.Add(fpsBadge);
        }

        int margin = D(12);
        int x = output.Left + margin, y = output.Top + margin;
        if (fpsPosition.SelectedIndex == 1)
        {
            x = output.Right - fpsBadge.Width - margin;
            var menuInGame = gameView.RectangleToClient(sessionMenu.RectangleToScreen(sessionMenu.ClientRectangle));
            if (fullscreen && menuInGame.IntersectsWith(new Rectangle(x, y, fpsBadge.Width, fpsBadge.Height)))
                y = menuInGame.Bottom + 8;
        }
        else if (fpsPosition.SelectedIndex == 2)
        {
            x = output.Left + (output.Width - fpsBadge.Width) / 2;
            y = output.Bottom - fpsBadge.Height - margin;
        }
        fpsBadge.Location = new Point(Math.Max(0, x), Math.Max(0, y));
        SetWindowPos(fpsBadge.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0013); // Top, no move/resize/activation.
    }
    bool fullscreen;
    Rectangle previousBounds;
    FormWindowState previousState;
    const uint CloseMessage = 0x0010;

    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] static extern bool MoveWindow(IntPtr window, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window, uint msg, IntPtr wParam, IntPtr lParam);

    void ToggleDashboardFullscreen()
    {
        if (dashboardFullscreen)
        {
            dashboardFullscreen = false;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = dashboardBounds;
            WindowState = dashboardWindowState;
            dashboardFullscreenButton.Text = Translate("Tela cheia  F11");
        }
        else
        {
            var screen = Screen.FromControl(this);
            dashboardWindowState = WindowState;
            dashboardBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            dashboardFullscreen = true;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = screen.Bounds;
            dashboardFullscreenButton.Text = Translate("Sair da tela cheia");
        }
    }

    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr processId);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint source, uint target, bool attach);
    [DllImport("user32.dll")] static extern IntPtr SetFocus(IntPtr window);

    void FocusGame()
    {
        if (activeWindow == IntPtr.Zero) return;
        uint launcherThread = GetCurrentThreadId();
        uint gameThread = GetWindowThreadProcessId(activeWindow, IntPtr.Zero);
        if (gameThread == launcherThread) { SetFocus(activeWindow); return; }
        if (gameThread == 0 || !AttachThreadInput(launcherThread, gameThread, true)) return;
        try { SetFocus(activeWindow); }
        finally { AttachThreadInput(launcherThread, gameThread, false); }
    }

    // Menu pelo controle (o jogo envia os botões enquanto o menu está aberto):
    // 0 marca a primeira opção, 1 sobe, 2 desce, 3 confirma (X / A), 4 volta (bolinha / B / Start)
    void MenuNavigate(int code)
    {
        if (!sessionActions.Visible) return;
        ToolStripDropDown drop = sessionActions;
        while (true)
        {
            var open = drop.Items.OfType<ToolStripMenuItem>().FirstOrDefault(i => i.HasDropDownItems && i.DropDown.Visible);
            if (open == null) break;
            drop = open.DropDown;
        }
        var items = drop.Items.OfType<ToolStripMenuItem>().Where(i => i.Enabled && i.Available).ToList();
        if (items.Count == 0) return;
        int current = items.FindIndex(i => i.Selected);
        if (code == 0) items[0].Select();
        else if (code == 1 || code == 2)
            items[current < 0 ? 0 : (current + (code == 2 ? 1 : items.Count - 1)) % items.Count].Select();
        else if (code == 3)
        {
            var item = items[Math.Max(0, current)];
            if (item.HasDropDownItems)
            {
                item.ShowDropDown();
                var first = item.DropDown.Items.OfType<ToolStripMenuItem>().FirstOrDefault(i => i.Enabled && i.Available);
                if (first != null) first.Select();
                return;
            }
            sessionActions.Close();
            item.PerformClick();
            if (activeWindow != IntPtr.Zero) FocusGame();
        }
        else if (code == 4)
        {
            var owner = drop.OwnerItem as ToolStripMenuItem;
            if (drop != sessionActions && owner != null)
            {
                owner.HideDropDown();
                owner.Select();
                return;
            }
            sessionActions.Close();
        }
    }

    void OpenSessionMenu()
    {
        if (activeWindow == IntPtr.Zero) return;
        if (sessionActions.Visible) { sessionActions.Close(); return; }
        idleSince = DateTime.Now;
        if (chromeHidden) { chromeHidden = false; LayoutGame(); }
        sessionActions.Show(sessionMenu, new Point(sessionMenu.Width, sessionMenu.Height), ToolStripDropDownDirection.BelowLeft);
    }

    readonly Panel livePanel = new ClassicOverlayPanel { BackColor = Card, AutoScroll = true };
    readonly Panel gameToolbar = new ClassicOverlayPanel();
    readonly LauncherButton overlayButton = new LauncherButton { RacePanel = true };
    readonly Label liveStatus = new Label();
    readonly GameVolumeSlider volume = new GameVolumeSlider();
    readonly Label volumeLabel = new Label();
    readonly Timer overlayTimer = new Timer { Interval = 400 };
    bool overlayOpen;
    // tela cheia: o botão de menu e o painel somem após 10 s sem mexer o mouse
    bool chromeHidden;
    Point idleCursor;
    DateTime idleSince = DateTime.Now;
    int sessionAspect;
    readonly LauncherButton liveBezelButton = new LauncherButton { RacePanel = true, CheckIndicator = true };
    readonly Button liveClose = new LauncherButton { RacePanel = true };
    readonly Button liveMove = new LauncherButton { RacePanel = true };
    readonly ComboBox panelPosition = new ComboBox();
    // posição do painel de jogo: 0 direita, 1 esquerda
    static readonly string[] PanelPositions = { "Direita", "Esquerda" };
    static int LivePanelWidth { get { return D(300); } }
    readonly ContextMenuStrip liveBezelMenu = new ContextMenuStrip();
    readonly ContextMenuStrip liveAspectMenu = new ContextMenuStrip();
    readonly LauncherButton liveAspect = new LauncherButton { RacePanel = true, SplitLabel = "Proporção" };
    static readonly string[] LiveAspects = { "Original 4:3", "16:9", "Preencher", "21:9" };

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(IntPtr window, StringBuilder text, int maximum);

    void BuildLivePanel()
    {
        AddLocalizedPanelPlate("Painel de jogo", 14, 188, 29, 15, Color.Empty);
        StyleButton(liveMove, "✥", 211, 14, 32, 29, Card);
        liveMove.AccessibleName = "Mudar a posição do painel";
        liveMove.Click += delegate {
            panelPosition.SelectedIndex = (panelPosition.SelectedIndex + 1) % PanelPositions.Length;
            FocusGame();
        };
        tip.SetToolTip(liveMove, Translate("Mudar a posição do painel"));
        livePanel.Controls.Add(liveMove);
        StyleButton(liveClose, "×", 249, 14, 32, 29, Card);
        liveClose.AccessibleName = "Fechar o painel";
        liveClose.Click += delegate { if (overlayOpen) ToggleLivePanel(); };
        tip.SetToolTip(liveClose, Translate("Fechar o painel"));
        livePanel.Controls.Add(liveClose);
        StyleLabel(liveStatus, Translate("Aguardando o jogo"), 15, 46, 266, 23, 10, Color.FromArgb(173, 185, 204), false);
        liveStatus.BackColor = Color.Transparent;
        livePanel.Controls.Add(liveStatus);
        AddLocalizedPanelPlate("VÍDEO", 74, 266, 34, 11, Color.FromArgb(173, 185, 204));
        StyleButton(liveAspect, LiveAspects[0], 15, 111, 266, 34, Card);
        liveAspect.Font = new Font("Segoe UI", 10);
        liveAspectMenu.Renderer = new ToolStripProfessionalRenderer(new LauncherMenuColors());
        liveAspect.Click += delegate {
            while (liveAspectMenu.Items.Count > 0) liveAspectMenu.Items[0].Dispose();
            for (int i = 0; i < (sessionGt2 ? LiveAspects.Length : LiveAspects.Length - 1); i++)
            {
                int selected = i;
                var option = new ToolStripMenuItem(Translate(LiveAspects[i])) { Checked = i == sessionAspect, ForeColor = Color.White };
                option.Click += delegate {
                    SendGameCommand(14, 0);
                    for (int step = 0; step < selected; step++) SendGameCommand(7, 0);
                    FocusGame();
                };
                liveAspectMenu.Items.Add(option);
            }
            liveAspectMenu.Show(liveAspect, new Point(0, liveAspect.Height));
        };
        livePanel.Controls.Add(liveAspect);
        LiveCommand("PGXP", 8, 15, 152, 128);
        LiveCommand("Dithering", 9, 151, 152, 130);
        LiveCommand("Escala inteira", 12, 15, 192, 266);
        LiveCommand("Recortar bordas", 15, 15, 232, 266);
        AddLocalizedPanelPlate("SESSÃO", 275, 266, 34, 11, Color.FromArgb(173, 185, 204));
        LiveCommand("Pausa", 1, 15, 312, 128);
        LiveCommand("Avanço rápido", 2, 151, 312, 130);
        LiveCommand("Salvar estado", 3, 15, 352, 128);
        LiveCommand("Carregar", 4, 151, 352, 130);
        LiveCommand("Próximo slot", 5, 15, 392, 266);
        StyleLabel(volumeLabel, "Volume · 100%", 15, 438, 266, 24, 10, Color.White, false);
        volumeLabel.BackColor = Color.Transparent;
        livePanel.Controls.Add(new RaceDivider { Bounds = new Rectangle(15, 431, 266, 1) });
        livePanel.Controls.Add(volumeLabel);
        volume.Bounds = new Rectangle(15, 464, 266, 28);
        volume.AccessibleName = "Volume do jogo";
        volume.ValueChanged += delegate {
            volumeLabel.Text = String.Format(Translate("Volume · {0}%"), volume.Value);
            SendGameCommand(13, volume.Value);
        };
        livePanel.Controls.Add(volume);
        livePanel.Controls.Add(new RaceDivider { Bounds = new Rectangle(15, 501, 266, 1) });
        StyleButton(liveBezelButton, "Moldura lateral", 15, 508, 266, 34, Card);
        liveBezelButton.AccessibleName = "Selecionar moldura lateral";
        liveBezelButton.Font = new Font("Segoe UI", 10);
        liveBezelMenu.Renderer = new ToolStripProfessionalRenderer(new LauncherMenuColors());
        liveBezelMenu.ForeColor = Color.White;
        liveBezelButton.Click += delegate {
            FillBezelMenu(liveBezelMenu.Items);
            liveBezelMenu.Show(liveBezelButton, new Point(0, 0), ToolStripDropDownDirection.AboveRight);
        };
        livePanel.Controls.Add(liveBezelButton);
        UpdateLiveBezelLabel();
        livePanel.AutoScrollMinSize = new Size(0, D(554));
        foreach (Control control in livePanel.Controls) FitText(control, MenuFont);
        liveStatus.AutoEllipsis = true;
        Controls.Add(livePanel);
        livePanel.Hide();
        StyleButton(overlayButton, "Painel", 0, 0, 75, 35, Card);
        overlayButton.Font = new Font("Segoe UI", 10);
        overlayButton.Click += delegate { ToggleLivePanel(); };
        gameToolbar.Controls.Add(overlayButton);
        overlayButton.Hide();
        overlayTimer.Tick += delegate {
            CheckIdleChrome();
            if (activeWindow == IntPtr.Zero) return;
            var title = new StringBuilder(512);
            if (GetWindowText(activeWindow, title, title.Capacity) == 0) return;
            const string prefix = "Gran Turismo (static recomp) - ";
            string info = title.ToString();
            if (info.StartsWith(prefix, StringComparison.Ordinal))
            {
                string data = info.Substring(prefix.Length);

                string reason = "";
                int drawStart = data.IndexOf(" | GT-DRAW:", StringComparison.Ordinal);
                if (drawStart >= 0)
                {
                    string[] draw = data.Substring(drawStart + " | GT-DRAW:".Length).Split(new[] { '|' }, 2);

                    if (draw.Length > 1)
                    {
                        reason = draw[1] == "scale" ? "Escala reduzida por falta de memória gráfica."
                            : draw[1] == "reset" ? "O driver reiniciou. Desenho transferido para a CPU."
                            : draw[1] == "blocked" ? "GPU desativada após uma falha anterior."
                            : draw[1].Length == 0 ? "" : "GPU indisponível. Consulte gt.log.";
                    }
                    data = data.Substring(0, drawStart);
                }
                UpdateFpsBadge(data);
                var aspectMatch = Regex.Match(data, @" fps - (4:3|16:9|fill|21:9) - ");
                if (aspectMatch.Success)
                {
                    string ratio = aspectMatch.Groups[1].Value;
                    int actual = ratio == "4:3" ? 0 : ratio == "16:9" ? 1 : ratio == "21:9" ? 3 : 2;
                    if (sessionAspect != actual)
                    {
                        sessionAspect = actual;
                        RefreshLiveAspect();
                        LayoutGame();
                    }
                }
                string summary = DescribeSession(data);
                string notice = TranslateSessionNotice(data);
                liveStatus.Text = notice.Length == 0 ? summary : notice;
                string details = notice.Length == 0 ? summary : summary + "\n" + notice;
                if (reason.Length != 0) details += "\n" + Translate(reason);
                if (tip.GetToolTip(liveStatus) != details) tip.SetToolTip(liveStatus, details);
            }
        };
    }

    static string TranslateSessionNotice(string data)
    {
        string[] parts = data.Split(new[] { " - " }, 7, StringSplitOptions.None);
        if (parts.Length < 7) return "";
        string notice = parts[6];
        if (notice == "save states are not available (see the log)") return Translate("Estados rápidos indisponíveis. Consulte o log.");
        if (notice.StartsWith("save failed:", StringComparison.Ordinal)) return Translate("Não foi possível salvar o estado. Consulte o log.");
        var slot = Regex.Match(notice, @"^(?:(saved slot|loaded slot|cannot load slot) (\d+)|slot (\d+) is empty)");
        if (slot.Success)
        {
            string action = slot.Groups[1].Value;
            string template = action == "saved slot" ? "Estado {0} salvo."
                : action == "loaded slot" ? "Estado {0} carregado."
                : action == "cannot load slot" ? "Não foi possível carregar o estado {0}. Consulte o log."
                : "O estado {0} está vazio.";
            return String.Format(Translate(template), slot.Groups[2].Success ? slot.Groups[2].Value : slot.Groups[3].Value);
        }
        if (notice == "RetroAchievements: falha no login") return "RetroAchievements: " + Translate("Falha no login.");
        if (notice == "RetroAchievements: falha ao carregar conquistas") return "RetroAchievements: " + Translate("Falha ao carregar conquistas.");
        if (notice == "RetroAchievements: falha na sincronização") return "RetroAchievements: " + Translate("Falha na sincronização.");
        return "";
    }

    static string DescribeSession(string data)
    {
        string[] parts = data.Split(new[] { " - " }, StringSplitOptions.None);
        if (parts.Length < 4) return Translate("Aguardando o jogo");
        string ratio = parts[1] == "fill" ? Translate("Tela preenchida") : parts[1];
        return ratio + " · " + parts[2].Split(' ')[0].Replace("x", "×") + " · " + parts[3].Replace("slot", "Slot");
    }

    Control PanelPlate(string text, int y, int width, int height, int fontSize, Color accent)
    {
        var label = LabelAt(text, 15, y, width, height, fontSize, Color.White, true);
        label.BackColor = Color.Transparent;
        if (accent.IsEmpty) return label;
        label.ForeColor = accent;
        label.Padding = new Padding(0, 5, 0, 0);
        label.Paint += delegate(object sender, PaintEventArgs e) {
            using (var edge = new Pen(Color.FromArgb(89, 100, 118)))
                e.Graphics.DrawLine(edge, 0, 0, label.Width - 1, 0);
        };
        return label;
    }

    static readonly Color RaceBlue = Color.FromArgb(44, 130, 239);
    static readonly Color OverlayTop = Color.FromArgb(36, 41, 52);
    static readonly Color OverlayBottom = Color.FromArgb(10, 13, 21);

    static GraphicsPath RaceOutline(Rectangle area, int cut)
    {
        var path = new GraphicsPath();
        path.AddPolygon(new[] {
            new Point(area.Left + cut, area.Top), new Point(area.Right - cut, area.Top),
            new Point(area.Right, area.Top + cut), new Point(area.Right, area.Bottom - cut),
            new Point(area.Right - cut, area.Bottom), new Point(area.Left + cut, area.Bottom),
            new Point(area.Left, area.Bottom - cut), new Point(area.Left, area.Top + cut)
        });
        return path;
    }

    sealed class ClassicOverlayPanel : Panel
    {
        public ClassicOverlayPanel() { DoubleBuffered = true; }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var area = ClientRectangle;
            if (area.Width < 2 || area.Height < 2) return;
            FillVertical(e.Graphics, area, 0f, OverlayTop, 1f, OverlayBottom);
            using (var border = new Pen(Color.FromArgb(62, 72, 91)))
                e.Graphics.DrawRectangle(border, 0, 0, area.Width - 1, area.Height - 1);
        }
    }

    sealed class RaceDivider : Control
    {
        public RaceDivider() { BackColor = Color.FromArgb(89, 100, 118); }
    }

    sealed class GameVolumeSlider : Control
    {
        int value = 100;
        public event EventHandler ValueChanged;

        public GameVolumeSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            AccessibleRole = AccessibleRole.Slider;
            TabStop = true;
        }

        public int Value
        {
            get { return value; }
            set
            {
                int next = Math.Max(0, Math.Min(100, value));
                if (this.value == next) return;
                this.value = next;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Left || key == Keys.Right || key == Keys.Home || key == Keys.End ||
                key == Keys.Up || key == Keys.Down || key == Keys.PageUp || key == Keys.PageDown || base.IsInputKey(key);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Left: case Keys.Down: Value -= 5; break;
                case Keys.Right: case Keys.Up: Value += 5; break;
                case Keys.PageDown: Value -= 10; break;
                case Keys.PageUp: Value += 10; break;
                case Keys.Home: Value = 0; break;
                case Keys.End: Value = 100; break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = true;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            Capture = true;
            SetPosition(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Capture && e.Button == MouseButtons.Left) SetPosition(e.X);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Capture = false;
        }

        void SetPosition(int x) { Value = Math.Max(0, x - 8) * 100 / Math.Max(1, Width - 16); }

        protected override void OnPaint(PaintEventArgs e)
        {
            int y = Height / 2, x = 8 + (Width - 16) * Value / 100;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var rail = new Pen(Color.FromArgb(72, 72, 72), 5))
            using (var fill = new Pen(RaceBlue, 5))
            {
                rail.StartCap = rail.EndCap = fill.StartCap = fill.EndCap = LineCap.Round;
                e.Graphics.DrawLine(rail, 8, y, Width - 8, y);
                e.Graphics.DrawLine(fill, 8, y, x, y);
            }
            using (var knob = new SolidBrush(Color.FromArgb(245, 245, 245)))
                e.Graphics.FillEllipse(knob, x - 6, y - 6, 12, 12);
            if (Focused) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle);
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }

    void UpdateLiveBezelLabel()
    {
        bool on = sessionGt2 ? gt2Bezel != "" : bezelChoice.SelectedIndex > 0;
        liveBezelButton.Text = Translate("Moldura lateral");
        liveBezelButton.CheckedIndicator = on;
        liveBezelButton.Invalidate();
        tip.SetToolTip(liveBezelButton, (sessionGt2 ? TvBezelName(gt2Bezel) : bezelChoice.Text) + " · " + Translate("4:3, 16:9 ou 21:9"));
    }

    void RefreshLiveAspect()
    {
        liveAspect.Text = Translate(LiveAspects[sessionAspect]);
        liveAspect.AccessibleName = Translate("Proporção") + " · " + liveAspect.Text;
    }

    void FillBezelMenu(ToolStripItemCollection items)
    {
        while (items.Count != 0) items[0].Dispose();
        if (sessionGt2)
        {
            // as molduras do GT2
            foreach (string key in TvBezelChoices(2))
            {
                string chosen = key;
                var option = new ToolStripMenuItem(Translate(TvBezelName(key))) { Checked = key == gt2Bezel, ForeColor = Color.White };
                option.Click += delegate {
                    gt2Bezel = chosen;
                    SaveTvPreferences();
                    UpdateLiveBezelLabel();
                    LayoutGame();
                    gameView.Invalidate();
                    FocusGame();
                };
                items.Add(option);
            }
            return;
        }
        for (int i = 0; i < bezelChoice.Items.Count; i++)
        {
            int index = i;
            var option = new ToolStripMenuItem(Translate(bezelChoice.Items[i].ToString())) {
                Checked = i == bezelChoice.SelectedIndex, ForeColor = Color.White
            };
            option.Click += delegate { bezelChoice.SelectedIndex = index; FocusGame(); };
            items.Add(option);
        }
    }

    void LiveCommand(string title, int command, int x, int y, int width)
    {
        var button = new LauncherButton { RacePanel = true };
        StyleButton(button, title, x, y, width, 34, Card);
        localizedPanelLabels.Add(button, title);
        button.Font = new Font("Segoe UI", 10);
        button.Click += delegate { SendGameCommand(command, 0); FocusGame(); };
        livePanel.Controls.Add(button);
    }

    void SendGameCommand(int command, int value)
    {
        if (activeWindow != IntPtr.Zero)
            PostMessage(activeWindow, 0x8000 + 42, new IntPtr(command), new IntPtr(value));
    }

    // Se o runtime rebaixou o 8× por lentidão, a escolha passa a ser 4× para não travar de novo.
    void CheckEightTimesFallback(string workingFolder)
    {
        try
        {
            string log = Path.Combine(workingFolder, "gt.log");
            if (InternalScales[Math.Max(0, scale.SelectedIndex)] != 8 || !File.Exists(log)) return;
            if (!File.ReadAllText(log).Contains("8x internal resolution is too slow")) return;
            scale.SelectedIndex = Array.IndexOf(InternalScales, 4);
            if (outputFilter.SelectedIndex == 2) outputFilter.SelectedIndex = 1;  // CAS era para o 8×; no 4× o FSR 1 é melhor
            SavePreferences();
            status.Text = Translate("O 8× ficou lento neste computador. A resolução interna passou para 4× com FSR 1.");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    void ToggleLivePanel()
    {
        if (activeWindow == IntPtr.Zero) return;
        overlayOpen = !overlayOpen;
        LayoutGame();
        FocusGame();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NavigationPadState
    {
        public uint Packet;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LeftX, LeftY, RightX, RightY;
    }

    [DllImport("xinput9_1_0.dll")]
    static extern uint XInputGetState(uint index, out NavigationPadState state);

    [StructLayout(LayoutKind.Sequential)]
    struct JoystickState
    {
        public uint Size, Flags, X, Y, Z, R, U, V, Buttons, ButtonNumber, Pov, Reserved1, Reserved2;
    }

    [DllImport("winmm.dll")]
    static extern uint joyGetPosEx(uint index, ref JoystickState state);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct JoystickCaps
    {
        public ushort Mid, Pid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public uint XMin, XMax, YMin, YMax, ZMin, ZMax, NumButtons, PeriodMin, PeriodMax, RMin, RMax, UMin, UMax, VMin, VMax,
            Caps, MaxAxes, NumAxes, MaxButtons;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string RegKey;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string OemVxd;
    }

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    static extern uint joyGetDevCapsW(UIntPtr index, ref JoystickCaps caps, uint size);

    // Ações do controle no launcher, iguais para Xbox (XInput), PlayStation e controles genéricos (DirectInput)
    const int PadUp = 1, PadDown = 2, PadLeft = 4, PadRight = 8, PadConfirm = 16, PadBack = 32,
        PadPrevious = 64, PadNext = 128, PadStart = 256, PadSettings = 512;
    const int PadDirections = PadUp | PadDown | PadLeft | PadRight;

    readonly Timer navigationTimer = new Timer { Interval = 40 };
    // o ponteiro do mouse some enquanto o controle é usado e volta quando o mouse se move
    bool padCursorHidden;
    Point padCursorAt;

    void PadCursor(bool controllerUsed)
    {
        if (controllerUsed && !padCursorHidden && ContainsFocus && (activeWindow == IntPtr.Zero || gameSettingsOpen))
        {
            Cursor.Hide();
            padCursorHidden = true;
            padCursorAt = Cursor.Position;
        }
        else if (padCursorHidden)
        {
            Point now = Cursor.Position;
            if (Math.Abs(now.X - padCursorAt.X) + Math.Abs(now.Y - padCursorAt.Y) > 20 || !ContainsFocus)
            {
                Cursor.Show();
                padCursorHidden = false;
            }
        }
    }
    int padHeld, padRepeatAt;
    string padDevice = "Teclado e mouse", padModel;
    readonly string[] joystickNames = new string[16];
    // XInput: entradas vazias são lentas de consultar, então só são testadas uma vez por segundo
    readonly bool[] xinputPresent = new bool[4];
    readonly int[] xinputRetryAt = new int[4];
    int joystickNamesAt = -100000;
    bool joystickActive;
    Point padMouse;
    int padLastInput;

    // Ações seguradas agora em todos os controles conectados
    int ReadControllers()
    {
        int held = 0;
        bool xbox = false;
        try
        {
            for (uint slot = 0; slot < 4; slot++)
            {
                NavigationPadState pad;
                if (!xinputPresent[slot] && unchecked(Environment.TickCount - xinputRetryAt[slot]) < 0) continue;
                if (XInputGetState(slot, out pad) != 0)
                {
                    xinputPresent[slot] = false;
                    xinputRetryAt[slot] = Environment.TickCount + 1000;
                    continue;
                }
                xinputPresent[slot] = true;
                xbox = true;
                int before = held;
                ushort b = pad.Buttons;
                if ((b & 0x0001) != 0 || pad.LeftY > 16000) held |= PadUp;
                if ((b & 0x0002) != 0 || pad.LeftY < -16000) held |= PadDown;
                if ((b & 0x0004) != 0 || pad.LeftX < -16000) held |= PadLeft;
                if ((b & 0x0008) != 0 || pad.LeftX > 16000) held |= PadRight;
                if ((b & 0x1000) != 0) held |= PadConfirm;
                if ((b & 0x2000) != 0 || (b & 0x0020) != 0) held |= PadBack;  // B ou View
                if ((b & 0x0100) != 0) held |= PadPrevious;
                if ((b & 0x0200) != 0) held |= PadNext;
                if ((b & 0x0010) != 0) held |= PadStart;
                if ((b & 0x8000) != 0) held |= PadSettings;
                if ((b & 0x4000) != 0) held |= PadOptions;     // X
                if (pad.LeftTrigger > 120) held |= PadGamePrevious;
                if (pad.RightTrigger > 120) held |= PadGameNext;
                if (held != before && (held & ~padHeld) != 0) { padDevice = "Controle Xbox"; padModel = null; }
            }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }

        // DirectInput: PlayStation e genéricos. Os nomes vêm do Windows; controles Xbox já foram lidos acima.
        bool any = false;
        try
        {
        if (unchecked(Environment.TickCount - joystickNamesAt) > 3000)
        {
            joystickNamesAt = Environment.TickCount;
            for (uint i = 0; i < joystickNames.Length; i++)
            {
                var caps = new JoystickCaps();
                joystickNames[i] = joyGetDevCapsW((UIntPtr)i, ref caps, (uint)Marshal.SizeOf(typeof(JoystickCaps))) == 0 ? caps.Name ?? "" : null;
            }
        }
        for (uint index = 0; index < joystickNames.Length; index++)
        {
            string name = joystickNames[index];
            if (name == null) continue;
            string lower = name.ToLowerInvariant();
            if (lower.Contains("xbox") || lower.Contains("xinput") || (xbox && lower.Contains("controller (")))
                continue;
            var state = new JoystickState { Size = 52, Flags = 0xFF };
            if (joyGetPosEx(index, ref state) != 0) continue;
            any = true;
            bool playstation = lower.Contains("wireless controller") || lower.Contains("dualsense") ||
                lower.Contains("dualshock") || lower.Contains("playstation");
            int before = held;
            uint b = state.Buttons;
            if (state.Pov == 0 || state.Pov == 31500 || state.Pov == 4500 || state.Y < 12000) held |= PadUp;
            if (state.Pov == 18000 || state.Pov == 13500 || state.Pov == 22500 || state.Y > 53000) held |= PadDown;
            if (state.Pov == 27000 || state.Pov == 22500 || state.Pov == 31500 || state.X < 12000) held |= PadLeft;
            if (state.Pov == 9000 || state.Pov == 4500 || state.Pov == 13500 || state.X > 53000) held |= PadRight;
            if (playstation)
            {
                // DualShock 4 / DualSense: 1 quadrado, 2 X, 3 bola, 4 triângulo, 5 L1, 6 R1, 9 Share/Create, 10 Options
                if ((b & 0x002) != 0) held |= PadConfirm;
                if ((b & 0x004) != 0 || (b & 0x100) != 0) held |= PadBack;
                if ((b & 0x008) != 0) held |= PadSettings;
                if ((b & 0x001) != 0) held |= PadOptions;       // quadrado
                if ((b & 0x010) != 0) held |= PadPrevious;
                if ((b & 0x020) != 0) held |= PadNext;
                if ((b & 0x040) != 0) held |= PadGamePrevious;  // L2
                if ((b & 0x080) != 0) held |= PadGameNext;      // R2
                if ((b & 0x200) != 0) held |= PadStart;
            }
            else
            {
                // genéricos: o primeiro e o terceiro botões confirmam; o segundo e o Select (9) voltam
                if ((b & 0x005) != 0) held |= PadConfirm;
                if ((b & 0x002) != 0 || (b & 0x100) != 0) held |= PadBack;
                if ((b & 0x008) != 0) held |= PadSettings;
                if ((b & 0x010) != 0) held |= PadPrevious;
                if ((b & 0x020) != 0) held |= PadNext;
                if ((b & 0x040) != 0) held |= PadGamePrevious;
                if ((b & 0x080) != 0) held |= PadGameNext;
                if ((b & 0x200) != 0) held |= PadStart;
            }
            if (held != before && (held & ~padHeld) != 0)
            {
                padDevice = playstation ? "Controle PlayStation" : "Controle genérico";
                padModel = name;
            }
        }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        if (xbox || any) joystickActive = true;
        else if (joystickActive)
        {
            joystickActive = false;
            padDevice = "Teclado e mouse";
            padModel = null;
            if (pictureHome != null) pictureHome.Device("Teclado e mouse");
        }
        return held;
    }

    void StartControllerNavigation()
    {
        navigationTimer.Tick += delegate {
            int held = ReadControllers();
            int pressed = held & ~padHeld;
            int now = Environment.TickCount;
            // direção segurada repete: primeiro após 400 ms, depois a cada 110 ms
            if ((held & PadDirections) != 0 && (pressed & PadDirections) == 0 && unchecked(now - padRepeatAt) >= 0)
            {
                pressed |= held & PadDirections;
                padRepeatAt = now + 110;
            }
            if ((pressed & PadDirections) != 0 && (padHeld & PadDirections) == 0) padRepeatAt = now + 400;
            padHeld = held;
            if (discRegionController != null)
            {
                discRegionController(pressed);
                return;
            }
            PadCursor(pressed != 0);
            if (focusRing != null && focusRing[0].Visible && padLastInput != 0 && unchecked(now - padLastInput) > 400)
            {
                Point mouse = Cursor.Position;
                if (Math.Abs(mouse.X - padMouse.X) > 20 || Math.Abs(mouse.Y - padMouse.Y) > 20) HideFocusRing();
            }
            if (pressed == 0 || !ContainsFocus || ((activeWindow != IntPtr.Zero || busy) && !gameSettingsOpen)) { UpdateFocusRing(); return; }
            padLastInput = now;
            padMouse = Cursor.Position;
            if (currentPage == 0)
            {
                pictureHome.Device(padDevice, padModel);
                pictureHome.Pad(pressed);
                return;
            }
            if (!TvHandlePad(pressed)) NavigateSettings(pressed);
        };
        navigationTimer.Start();
    }

    // ---- configurações pelo controle ----------------------------------------------------------
    // Cima/baixo percorrem as opções da página na ordem em que aparecem; esquerda/direita mudam o
    // valor de listas e barras; A/X confirma ou liga/desliga; B/bola volta ao início; LB/RB (L1/R1)
    // trocam de seção. A opção atual fica marcada por uma moldura azul.
    static readonly int[] SettingsSections = { 1, 3, 4, 5, 6 };
    Panel[] focusRing;
    Control ringTarget;

    List<Control> SettingControls()
    {
        var found = new List<Control>();
        var stack = new Stack<Control>();
        stack.Push(pages[currentPage]);
        while (stack.Count > 0)
        {
            Control parent = stack.Pop();
            foreach (Control child in parent.Controls)
            {
                if (!child.Visible || !child.Enabled) continue;
                if (child is Button || child is CheckBox || child is ComboBox || child is TrackBar || child is RadioButton ||
                    child is ListBox)
                    found.Add(child);
                else if (child.HasChildren) stack.Push(child);
            }
        }
        return found.OrderBy(c => c.PointToScreen(Point.Empty).Y / 12).ThenBy(c => c.PointToScreen(Point.Empty).X).ToList();
    }

    Control CurrentSetting(List<Control> controls)
    {
        Control focused = ActiveControl;
        while (focused is ContainerControl && ((ContainerControl)focused).ActiveControl != null)
            focused = ((ContainerControl)focused).ActiveControl;
        return focused != null && controls.Contains(focused) ? focused : null;
    }

    void FocusSetting(Control control)
    {
        if (control == null) return;
        control.Focus();
        var page = pages[currentPage] as ScrollableControl;
        if (page != null && page.AutoScroll) page.ScrollControlIntoView(control);
        ringTarget = control;
        UpdateFocusRing();
    }

    void FocusFirstSetting()
    {
        var controls = SettingControls();
        if (controls.Count > 0) FocusSetting(controls[0]);
    }

    void NavigateSettings(int pressed)
    {
        var controls = SettingControls();
        Control current = CurrentSetting(controls);
        if ((pressed & PadBack) != 0)
        {
            var open = current as ComboBox;
            if (open != null && open.DroppedDown) { open.DroppedDown = false; return; }
            HideFocusRing();
            ShowPage(0);
            return;
        }
        if ((pressed & (PadPrevious | PadNext)) != 0)
        {
            int at = Array.IndexOf(SettingsSections, currentPage);
            int next = (Math.Max(0, at) + ((pressed & PadNext) != 0 ? 1 : SettingsSections.Length - 1)) % SettingsSections.Length;
            ShowPage(SettingsSections[next]);
            FocusFirstSetting();
            return;
        }
        if (controls.Count == 0) return;
        if (current == null)
        {
            FocusSetting(controls[0]);
            return;
        }
        int index = controls.IndexOf(current);
        var combo = current as ComboBox;
        var bar = current as TrackBar;
        if ((pressed & (PadLeft | PadRight)) != 0)
        {
            int step = (pressed & PadRight) != 0 ? 1 : -1;
            if (combo != null && combo.Items.Count > 0)
            {
                combo.SelectedIndex = Math.Max(0, Math.Min(combo.Items.Count - 1, combo.SelectedIndex + step));
                UpdateFocusRing();
                return;
            }
            if (bar != null)
            {
                bar.Value = Math.Max(bar.Minimum, Math.Min(bar.Maximum, bar.Value + step * Math.Max(1, bar.SmallChange)));
                return;
            }
            var list = current as ListBox;
            if (list != null && list.Items.Count > 0)
            {
                list.SelectedIndex = Math.Max(0, Math.Min(list.Items.Count - 1, list.SelectedIndex + step));
                return;
            }
            // botões lado a lado: vai para o vizinho da mesma linha
            int row = current.PointToScreen(Point.Empty).Y / 12, target = index + step;
            if (target >= 0 && target < controls.Count && controls[target].PointToScreen(Point.Empty).Y / 12 == row)
                FocusSetting(controls[target]);
            return;
        }
        if ((pressed & (PadUp | PadDown)) != 0)
        {
            if (combo != null && combo.DroppedDown)
            {
                int step = (pressed & PadDown) != 0 ? 1 : -1;
                combo.SelectedIndex = Math.Max(0, Math.Min(combo.Items.Count - 1, combo.SelectedIndex + step));
                return;
            }
            int target = (pressed & PadDown) != 0 ? Math.Min(controls.Count - 1, index + 1) : Math.Max(0, index - 1);
            FocusSetting(controls[target]);
            return;
        }
        if ((pressed & PadConfirm) != 0)
        {
            var button = current as Button;
            var check = current as CheckBox;
            var radio = current as RadioButton;
            if (button != null) button.PerformClick();
            else if (check != null) check.Checked = !check.Checked;
            else if (radio != null) radio.Checked = true;
            else if (combo != null) combo.DroppedDown = !combo.DroppedDown;
            UpdateFocusRing();
        }
    }

    void UpdateFocusRing()
    {
        if (focusRing == null) return;
        Control target = ringTarget;
        bool show = target != null && currentPage != 0 && activeWindow == IntPtr.Zero && target.Visible &&
                    target.FindForm() == this && target.Parent != null;
        if (show)
        {
            Rectangle r = RectangleToClient(target.RectangleToScreen(target.ClientRectangle));
            Rectangle clip = RectangleToClient(pages[currentPage].RectangleToScreen(pages[currentPage].ClientRectangle));
            r.Inflate(4, 4);
            show = r.IntersectsWith(clip);
            if (show)
            {
                const int t = 3;
                focusRing[0].Bounds = new Rectangle(r.Left, r.Top, r.Width, t);
                focusRing[1].Bounds = new Rectangle(r.Left, r.Bottom - t, r.Width, t);
                focusRing[2].Bounds = new Rectangle(r.Left, r.Top, t, r.Height);
                focusRing[3].Bounds = new Rectangle(r.Right - t, r.Top, t, r.Height);
            }
        }
        foreach (var side in focusRing)
        {
            if (side.Visible != show) side.Visible = show;
            if (show && side.Parent != null && side.Parent.Controls.GetChildIndex(side) > 3) side.BringToFront();
        }
    }

    void HideFocusRing()
    {
        ringTarget = null;
        UpdateFocusRing();
    }

    void BuildFocusRing()
    {
        focusRing = new Panel[4];
        for (int i = 0; i < 4; i++)
        {
            focusRing[i] = new Panel { BackColor = Color.FromArgb(64, 170, 255), Visible = false, Enabled = false };
            Controls.Add(focusRing[i]);
        }
    }

    void BuildGameView()
    {
        gameView.Paint += PaintClassicBezels;
        Controls.Add(gameView);
        gameView.Visible = false;
        gameToolbar.BackColor = OverlayBottom;
        Controls.Add(gameToolbar);
        gameToolbar.Hide();
        StyleButton(fullButton, "Tela cheia  F11", 354, 7, 136, 35, Card);
        StyleButton(stopButton, "Fechar jogo", 497, 7, 100, 35, Card);
        fullButton.Font = stopButton.Font = new Font("Segoe UI", 10);
        fullButton.Click += delegate { ToggleFullscreen(); };
        stopButton.Click += delegate { CloseGame(); };
        gameToolbar.Controls.Add(fullButton);
        gameToolbar.Controls.Add(stopButton);
        StyleLabel(gameNotice, "", 14, 11, 294, 36, 10, Muted, true);
        Controls.Add(gameNotice);
        StyleButton(sessionMenu, "Menu  Esc", 251, 7, 96, 35, Card);
        sessionMenu.Font = fullButton.Font;
        sessionMenu.Click += delegate { OpenSessionMenu(); };
        gameToolbar.Controls.Add(sessionMenu);
        sessionMenu.Hide();
        sessionActions.Renderer = new ToolStripProfessionalRenderer(new LauncherMenuColors());
        sessionActions.ForeColor = Color.White;
        // com o menu aberto, o controle navega nele e o jogo deixa de receber os comandos do controle
        sessionActions.Opened += delegate { SendGameCommand(18, 1); };
        sessionActions.Closed += delegate {
            SendGameCommand(18, 0);
            BeginInvoke(new Action(delegate {
                if (activeWindow != IntPtr.Zero && !sessionActions.Visible && !gameSettingsOpen) FocusGame();
            }));
        };
        sessionActions.Items.Add("Retomar jogo", null, delegate { sessionActions.Close(); });
        sessionActions.Items.Add("Configurações", null, delegate { sessionActions.Close(); BeginInvoke(new Action(OpenGameSettings)); });
        sessionActions.Items.Add("Alternar painel lateral", null, delegate { ToggleLivePanel(); });
        sessionActions.Items.Add("Alternar tela cheia  (F11)", null, delegate { ToggleFullscreen(); });
        var bezelMenu = new ToolStripMenuItem("Moldura lateral") { ForeColor = Color.White };
        var placeholder = new ToolStripMenuItem("Sem moldura");
        bezelMenu.DropDownItems.Add(placeholder);
        bezelMenu.DropDownOpening += delegate { FillBezelMenu(bezelMenu.DropDownItems); };
        sessionActions.Items.Add(bezelMenu);
        sessionActions.Items.Add("Fechar jogo e voltar ao launcher", null, delegate { CloseGame(); });
        foreach (ToolStripItem item in sessionActions.Items) item.Tag = item.Text;
        sessionActions.Opening += delegate {
            foreach (ToolStripItem item in sessionActions.Items)
                item.Text = Translate(item.Tag as string);
        };
        BuildLivePanel();
        gameNotice.Hide();
        fullButton.Visible = stopButton.Visible = false;
        Resize += delegate { LayoutGame(); };
        KeyPreview = true;
        KeyDown += delegate(object sender, KeyEventArgs e) {
            if (gameSettingsOpen) return;  // as configurações por cima do jogo cuidam das próprias teclas
            if (e.KeyCode == Keys.Escape && activeWindow != IntPtr.Zero)
            {
                e.SuppressKeyPress = true;
                if (fullscreen) ToggleFullscreen();
                else OpenSessionMenu();
            }
            if (e.KeyCode != Keys.F11) return;
            e.SuppressKeyPress = true;
            if (activeWindow != IntPtr.Zero) ToggleFullscreen();
            else if (!busy) ToggleDashboardFullscreen();
        };
    }

    protected override void WndProc(ref Message message)
    {
        if (TitleBarMessage(ref message)) return;
        if (message.Msg == 0x8000 + 29 && busy && activeWindow != IntPtr.Zero)
        {
            ShowAchievementNotice(message.WParam.ToInt32());
            return;
        }

        if (message.Msg == 0x8000 + 23)
        {
            // Esc: em tela cheia volta para a janela; na janela abre o menu da sessão.
            if (fullscreen) ToggleFullscreen();
            else OpenSessionMenu();
            return;
        }
        if (message.Msg == 0x8000 + 25)
        {
            // Select + Start abre ou fecha o menu da sessão.
            if (gameSettingsOpen) return;
            bool open = !sessionActions.Visible;
            OpenSessionMenu();
            if (open && sessionActions.Visible) MenuNavigate(0);
            return;
        }
        if (message.Msg == 0x8000 + 26)
        {
            MenuNavigate(message.WParam.ToInt32());
            return;
        }
        if (message.Msg == 0x8000 + 22)
        {
            ToggleFullscreen();
            return;
        }
        base.WndProc(ref message);
    }

    void LayoutGame()
    {
        if (!gameView.Visible) return;
        int top = CaptionHeight;  // abaixo da barra de título (0 em tela cheia)
        int width = ClientSize.Width;
        int height = ClientSize.Height;
        bool showLivePanel = overlayOpen && !(fullscreen && chromeHidden);
        int position = Math.Max(0, panelPosition.SelectedIndex);
        livePanel.Visible = showLivePanel;
        overlayButton.Latched = showLivePanel;
        overlayButton.Invalidate();
        overlayButton.Visible = !fullscreen;
        gameToolbar.Visible = !fullscreen;
        // área do jogo; o painel ocupa uma coluna à direita ou à esquerda
        var area = fullscreen ? new Rectangle(0, top, width, height - top) : new Rectangle(D(12), top + D(58), Math.Max(1, width - D(24)), Math.Max(1, height - top - D(70)));
        if (showLivePanel)
        {
            // em tela cheia o botão de sessão fica no canto superior direito: o painel começa abaixo dele
            int panelTop = fullscreen ? top + D(58) : area.Top;
            int panelHeight = Math.Max(1, Math.Min(D(610), area.Bottom - panelTop - (fullscreen ? D(12) : 0)));
            switch (position)
            {
                case 1:
                    livePanel.Bounds = new Rectangle(area.Left + (fullscreen ? D(10) : 0), panelTop, LivePanelWidth, panelHeight);
                    area = Rectangle.FromLTRB(livePanel.Right + D(10), area.Top, area.Right, area.Bottom);
                    break;
                default:
                    livePanel.Bounds = new Rectangle(area.Right - LivePanelWidth - (fullscreen ? D(10) : 0), panelTop, LivePanelWidth, panelHeight);
                    area = Rectangle.FromLTRB(area.Left, area.Top, livePanel.Left - D(10), area.Bottom);
                    break;
            }
            livePanel.BringToFront();
        }
        if (fullscreen)
        {
            gameView.Bounds = new Rectangle(area.Left, area.Top, Math.Max(1, area.Width), Math.Max(1, area.Height));
            if (sessionMenu.Parent != this) Controls.Add(sessionMenu);
            sessionMenu.Location = new Point(width - sessionMenu.Width - 12, top + D(12));
            sessionMenu.Visible = !chromeHidden;
            sessionMenu.BringToFront();
        }
        else
        {
            gameView.Bounds = new Rectangle(area.Left, area.Top, Math.Max(1, area.Width), Math.Max(1, area.Height));
            if (sessionMenu.Parent != gameToolbar) gameToolbar.Controls.Add(sessionMenu);
            int toolbarWidth = Math.Max(1, Math.Min(728, width - 24));
            gameToolbar.Bounds = new Rectangle(Math.Max(0, width - toolbarWidth - 12), top + D(5), toolbarWidth, 49);
            gameToolbar.BringToFront();
            sessionMenu.Visible = true;
            int buttonWidth = (toolbarWidth - 12) / 4;
            overlayButton.Bounds = new Rectangle(2, 3, buttonWidth, 43);
            sessionMenu.Bounds = new Rectangle(4 + buttonWidth, 3, buttonWidth, 43);
            fullButton.Bounds = new Rectangle(6 + 2 * buttonWidth, 3, buttonWidth, 43);
            stopButton.Bounds = new Rectangle(8 + 3 * buttonWidth, 3, toolbarWidth - 10 - 3 * buttonWidth, 43);
            gameNotice.Width = Math.Max(1, Math.Min(294, gameToolbar.Left - gameNotice.Left - 8));
            gameNotice.Top = top + D(11);
        }
        gameViewport = Rectangle.Empty;
        if (activeWindow != IntPtr.Zero)
        {
            var output = gameView.ClientSize;
            if (UseClassicBezels)
            {
                // Keep the artwork in the unused columns and leave the game image at its original ratio.
                int ratioWidth = sessionAspect == 3 ? 21 : sessionAspect == 1 ? 16 : 4;
                int ratioHeight = sessionAspect == 0 ? 3 : 9;
                int maxWidth = Math.Max(1, output.Width - 2 * (output.Width / 12));
                int gameHeight = Math.Max(1, Math.Min(output.Height, maxWidth * ratioHeight / ratioWidth));
                output = new Size(Math.Min(maxWidth, Math.Max(1, gameHeight * ratioWidth / ratioHeight)), gameHeight);
            }

            gameViewport = new Rectangle((gameView.ClientSize.Width - output.Width) / 2,
                (gameView.ClientSize.Height - output.Height) / 2, output.Width, output.Height);
            MoveWindow(activeWindow, gameViewport.X, gameViewport.Y, gameViewport.Width, gameViewport.Height, true);
            PositionFpsBadge(gameViewport);
        }
        gameView.Invalidate();
    }

    // No GT2 vale a moldura escolhida para o GT2 (Configurações → Moldura, com L2/R2), não a do GT1.
    bool UseClassicBezels { get { return sessionAspect != 2 && (sessionGt2 ? gt2Bezel != "" :
        ((bezelChoice.SelectedIndex >= 1 && bezelChoice.SelectedIndex < FirstImportedBezel) || bezelArtwork != null)); } }

    void PaintClassicBezels(object sender, PaintEventArgs e)
    {
        if (!UseClassicBezels || gameViewport.IsEmpty) return;
        var left = new Rectangle(0, 0, gameViewport.Left, gameView.Height);
        var right = new Rectangle(gameViewport.Right, 0, gameView.Width - gameViewport.Right, gameView.Height);
        if (sessionGt2)
        {
            string style = gt2Bezel.EndsWith("-gt2") ? gt2Bezel.Substring(0, gt2Bezel.Length - 4) : gt2Bezel;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            PaintBezel(e.Graphics, left, true, style, 2);
            PaintBezel(e.Graphics, right, false, style, 2);
            return;
        }
        if (bezelArtwork == null)
        {
            var paint = BuiltInBezelPainter(bezelChoice.SelectedIndex);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            paint(e.Graphics, left, true);
            paint(e.Graphics, right, false);
            return;
        }
        using (var sides = new Region(left))
        {
            sides.Union(right);
            var saved = e.Graphics.Save();
            e.Graphics.SetClip(sides, CombineMode.Intersect);
            e.Graphics.DrawImage(bezelArtwork, gameView.ClientRectangle);
            e.Graphics.Restore(saved);
        }
    }

    // Prévia da moldura escolhida numa tela 16:9 de 1920 x 1080, com uma cena de exemplo no lugar do jogo.
    void UpdateBezelPreview()
    {
        var image = new Bitmap(1920, 1080);
        using (var g = Graphics.FromImage(image))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Black);
            var left = new Rectangle(0, 0, 240, 1080);
            var right = new Rectangle(1680, 0, 240, 1080);
            int selected = bezelChoice.SelectedIndex;
            if (selected >= FirstImportedBezel && bezelArtwork != null)
                g.DrawImage(bezelArtwork, 0, 0, 1920, 1080);
            else if (selected >= 1 && selected < FirstImportedBezel)
            {
                var paint = BuiltInBezelPainter(selected);
                paint(g, left, true);
                paint(g, right, false);
            }
            PaintSampleGame(g, new Rectangle(240, 0, 1440, 1080));
        }
        var old = bezelPreview.Image;
        bezelPreview.Image = image;
        if (old != null) old.Dispose();
    }

    // Cena simples no lugar do jogo: céu, montanhas, pista e linha central.
    static void PaintSampleGame(Graphics g, Rectangle r)
    {
        int horizon = r.Top + r.Height * 11 / 20;
        using (var sky = new LinearGradientBrush(new Rectangle(r.Left, r.Top, r.Width, horizon - r.Top + 1),
            Color.FromArgb(40, 120, 230), Color.FromArgb(170, 215, 245), 90f))
            g.FillRectangle(sky, r.Left, r.Top, r.Width, horizon - r.Top);
        using (var hills = new SolidBrush(Color.FromArgb(70, 120, 80)))
            g.FillPolygon(hills, new[] {
                new Point(r.Left, horizon), new Point(r.Left + r.Width / 5, horizon - 130), new Point(r.Left + r.Width * 2 / 5, horizon - 60),
                new Point(r.Left + r.Width * 3 / 5, horizon - 170), new Point(r.Left + r.Width * 4 / 5, horizon - 70), new Point(r.Right, horizon - 120),
                new Point(r.Right, horizon) });
        using (var grass = new SolidBrush(Color.FromArgb(52, 92, 52)))
            g.FillRectangle(grass, r.Left, horizon, r.Width, r.Bottom - horizon);
        int cx = r.Left + r.Width / 2;
        using (var road = new SolidBrush(Color.FromArgb(78, 80, 86)))
            g.FillPolygon(road, new[] { new Point(cx - 30, horizon), new Point(cx + 30, horizon), new Point(r.Right - 80, r.Bottom), new Point(r.Left + 80, r.Bottom) });
        using (var line = new SolidBrush(Color.FromArgb(235, 235, 225)))
            for (int i = 0; i < 6; i++)
            {
                double t0 = Math.Pow(i / 6.0, 1.8), t1 = Math.Pow((i + 0.45) / 6.0, 1.8);
                int y0 = horizon + (int)((r.Bottom - horizon) * t0), y1 = horizon + (int)((r.Bottom - horizon) * t1);
                int w0 = 2 + (int)(12 * t0), w1 = 2 + (int)(12 * t1);
                g.FillPolygon(line, new[] { new Point(cx - w0, y0), new Point(cx + w0, y0), new Point(cx + w1, y1), new Point(cx - w1, y1) });
            }
        using (var font = new Font("Segoe UI", 40, FontStyle.Bold))
            TextRenderer.DrawText(g, "Imagem do jogo · 4:3", font, new Rectangle(r.Left, r.Top + 60, r.Width, 80),
                Color.FromArgb(230, 255, 255, 255), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    // O mouse é lido pela posição na tela, porque sobre o jogo ele está na janela de outro processo.
    void CheckIdleChrome()
    {
        var cursor = Cursor.Position;
        bool moved = cursor != idleCursor;
        idleCursor = cursor;
        if (moved || !fullscreen || activeWindow == IntPtr.Zero || sessionActions.Visible) idleSince = DateTime.Now;
        bool hide = fullscreen && activeWindow != IntPtr.Zero && (DateTime.Now - idleSince).TotalSeconds >= 10;
        if (hide == chromeHidden) return;
        chromeHidden = hide;
        LayoutGame();
    }

    void ToggleFullscreen()
    {
        if (activeWindow == IntPtr.Zero) return;
        chromeHidden = false;
        idleSince = DateTime.Now;
        if (fullscreen)
        {
            fullscreen = false;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = previousBounds;
            WindowState = previousState;
        }
        else
        {
            var screen = Screen.FromControl(this);
            previousState = WindowState;
            previousBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            fullscreen = true;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = screen.Bounds;
        }
        gameNotice.Visible = fullButton.Visible = stopButton.Visible = !fullscreen;
        LayoutGame();
    }

    // ---- configurações por cima do jogo ---------------------------------------------------------
    // O jogo fica pausado atrás das configurações. Ao voltar, se algo que o motor lê na abertura
    // mudou, o jogo guarda o ponto em que está (estado 99), fecha e abre de novo com as
    // configurações novas, continuando de onde parou.
    internal bool gameSettingsOpen;
    string gameSettingsBefore;
    bool sessionGt2, sessionPal;
    string sessionFolder;
    bool relaunchAfterGame, relaunchFromState, relaunchFullscreen, resumeNext;

    string SessionSignature()
    {
        return GameOptions(sessionGt2, sessionPal) + "|" + EffectiveRenderDriver() + "|" + (videoAdapter.SelectedIndex > 0 ? videoAdapter.Text : "") + "|" + (sessionPal || (sessionGt2 && gt2DrawDistance) ? UnifiedRuntime : SelectedRuntime());
    }

    void OpenGameSettings()
    {
        if (activeWindow == IntPtr.Zero || gameSettingsOpen) return;
        gameSettingsOpen = true;
        gameSettingsBefore = SessionSignature();
        currentPage = 1;  // o controle passa a navegar nas configurações
        SendGameCommand(20, 1);
        SendGameCommand(18, 1);
        dashboard.Show();
        dashboard.BringToFront();
        ShowTvSettings(1);
    }

    static IEnumerable<string> ResumeStates(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return new string[0];
            string gt2Folder = Path.Combine(DataFolder, "gt2") + Path.DirectorySeparatorChar;
            var states = Directory.EnumerateFiles(folder, "slot99.gtss", SearchOption.AllDirectories);
            return (folder == DataFolder
                ? states.Where(path => !path.StartsWith(gt2Folder, StringComparison.OrdinalIgnoreCase))
                : states).ToArray();
        }
        catch (IOException) { return new string[0]; }
        catch (UnauthorizedAccessException) { return new string[0]; }
    }

    DateTime NewestResumeState()
    {
        DateTime newest = DateTime.MinValue;
        foreach (string path in ResumeStates(sessionFolder ?? Gt1DataFolder))
        {
            DateTime when = File.GetLastWriteTimeUtc(path);
            if (when > newest) newest = when;
        }
        return newest;
    }

    internal async void CloseGameSettings()
    {
        if (!gameSettingsOpen) return;
        gameSettingsOpen = false;
        currentPage = 0;
        tv.Visible = false;
        dashboard.Hide();
        SavePreferences();
        SaveTvPreferences();
        if (activeWindow == IntPtr.Zero) return;
        if (SessionSignature() == gameSettingsBefore)
        {
            SendGameCommand(18, 0);
            SendGameCommand(20, 0);
            FocusGame();
            return;
        }
        gameNotice.Text = Translate("Aplicando as configurações…");
        gameNotice.Show();
        gameNotice.BringToFront();
        DateTime before = NewestResumeState();
        SendGameCommand(18, 0);
        SendGameCommand(19, 0);
        bool saved = false;
        for (int i = 0; i < 60 && !saved; i++)
        {
            await Task.Delay(100);
            saved = NewestResumeState() > before;
        }
        if (saved) await Task.Delay(200);
        relaunchAfterGame = true;
        relaunchFromState = saved;
        relaunchFullscreen = fullscreen;
        CloseGame();
    }

    // ---- barra de título escura, como o resto do launcher --------------------------------------
    // Windows 10 (20H1+) e 11 desenham a barra de título (minimizar, maximizar, fechar) no modo
    // escuro; o Windows 11 também aceita a cor exata da barra, do texto e da borda. Versões
    // antigas ignoram os pedidos e mantêm a barra delas.
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        StyleTitleBar(Handle);
    }

    static void StyleTitleBar(IntPtr window)
    {
        try
        {
            int dark = 1;
            if (DwmSetWindowAttribute(window, 20, ref dark, 4) != 0) DwmSetWindowAttribute(window, 19, ref dark, 4);
            int caption = ColorTranslator.ToWin32(Surface), text = ColorTranslator.ToWin32(Color.White);
            int border = ColorTranslator.ToWin32(Color.FromArgb(48, 54, 66));
            DwmSetWindowAttribute(window, 35, ref caption, 4);
            DwmSetWindowAttribute(window, 36, ref text, 4);
            DwmSetWindowAttribute(window, 34, ref border, 4);
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    void CloseGame()
    {
        if (activeWindow != IntPtr.Zero) PostMessage(activeWindow, CloseMessage, IntPtr.Zero, IntPtr.Zero);
    }

    void BeginGameView()
    {
        restoreDashboardFullscreen = dashboardFullscreen;
        if (dashboardFullscreen) ToggleDashboardFullscreen();
        foreach (Control c in Controls) c.Hide();
        overlayOpen = showOverlayAtStartup.Checked;
        sessionAspect = aspect.SelectedIndex;
        RefreshLiveAspect();
        volume.Value = defaultVolume.Value;
        liveStatus.Text = Translate("Aguardando o jogo");
        gameNotice.Text = status.Text;
        gameNotice.Show();
        gameView.Show();
        fullButton.Show();
        sessionMenu.Show();
        sessionMenu.Enabled = false;
        stopButton.Show();
        fullButton.Enabled = stopButton.Enabled = false;
        MaximizeBox = true;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(620, 430);
        UpdateCaption();
        LayoutGame();
    }

    void EndGameView()
    {
        if (fullscreen) ToggleFullscreen();
        activeWindow = IntPtr.Zero;
        overlayTimer.Stop();
        if (fpsBadge != null)
        {
            fpsBadge.Dispose();
            fpsBadge = null;
        }
        FormBorderStyle = FormBorderStyle.Sizable;
        gameNotice.Hide();
        gameView.Hide();
        fullButton.Hide();
        stopButton.Hide();
        sessionMenu.Hide();
        overlayButton.Hide();
        livePanel.Hide();
        gameToolbar.Hide();
        MinimumSize = DashboardMinimum;
        dashboard.Show();
        PerformLayout();
        if (restoreDashboardFullscreen) ToggleDashboardFullscreen();
        ShowPage(0);
    }

    void DescribeDevices()
    {
        string first = deviceNames.Length > 0 ? deviceNames[0] : Translate("Teclado");
        string second = !enablePlayerTwo.Checked ? Translate("Desativado")
            : deviceNames.Length > 1 ? deviceNames[1] : Translate("Aguardando controle");
        devices.Text = Translate("Jogador 1") + " · " + first + "\n" + Translate("Jogador 2") + " · " + second;
        tip.SetToolTip(devices, devices.Text);
    }

    async Task ListDevices()
    {
        devices.Text = Translate("Procurando controles…");
        try
        {
            string[] names = await Task.Run(() => {
                var start = new ProcessStartInfo(UnifiedRuntime, "--list-controllers");
                start.UseShellExecute = false;
                start.CreateNoWindow = true;
                start.RedirectStandardOutput = true;
                start.RedirectStandardError = true;
                Directory.CreateDirectory(DataFolder);
                start.WorkingDirectory = DataFolder;
                start.StandardOutputEncoding = Encoding.UTF8;
                using (var process = Process.Start(start))
                {
                    var error = process.StandardError.ReadToEndAsync();
                    var output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    if (process.ExitCode != 0) throw new IOException("Falha na consulta ao SDL. " + error.GetAwaiter().GetResult().Trim());
                    return output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                }
            });
            deviceNames = names;
            DescribeDevices();
        }
        catch (Exception) { devices.Text = Translate("Não foi possível consultar os controles agora."); }
    }

    static byte[] ReadUserSector(BinaryReader reader, long sector)
    {
        const int raw = 2352;
        if (sector < 0 || sector >= reader.BaseStream.Length / raw) throw new IOException("Setor fora da imagem.");
        reader.BaseStream.Position = sector * raw + 24;
        return reader.ReadBytes(2048);
    }

    sealed class LauncherButton : Button
    {
        public bool Navigation { get; set; }
        public bool RacePanel { get; set; }
        public bool Latched { get; set; }
        public bool CheckIndicator { get; set; }
        public bool CheckedIndicator { get; set; }
        public string Keycap { get; set; }
        public string SplitLabel { get; set; }

        bool hovered;
        bool pressed;

        public LauncherButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (Parent == null) g.Clear(Surface);
            else
            {
                var background = g.Save();
                g.TranslateTransform(-Left, -Top);
                InvokePaintBackground(Parent, new PaintEventArgs(g, Bounds));
                g.Restore(background);
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var bounds = new Rectangle(1, 1, ClientSize.Width - 3, ClientSize.Height - 3);
            if (bounds.Width < 12 || bounds.Height < 12) return;

            if (Navigation)
            {
                bool active = BackColor == SelectedTab;
                if (active || hovered || Focused)
                {
                    using (var highlight = new SolidBrush(active ? SelectedTab : Color.FromArgb(22, 29, 47)))
                        g.FillRectangle(highlight, bounds);
                    using (var stripe = new SolidBrush(active ? PoleRed : PoleBlue))
                        g.FillRectangle(stripe, bounds.Left, bounds.Top + 4, 2, bounds.Height - 8);
                }
                bounds.X += 13;
                bounds.Width -= 16;
                TextRenderer.DrawText(g, Text, Font, bounds, active || hovered ? Color.White : Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                return;
            }

            if (RacePanel)
            {
                PaintRaceButton(g, bounds);
                return;
            }

            bool primary = BackColor == Blue;
            bool selected = BackColor == Color.FromArgb(43, 72, 125);
            Color tone = !Enabled ? Surface : primary ? Blue : selected ? SelectedTab : Card;
            if (Enabled && pressed) tone = ControlPaint.Dark(tone, 0.15f);
            else if (Enabled && hovered) tone = ControlPaint.Light(tone, 0.12f);
            Color border = !Enabled ? SettingsDivider : Focused ? Color.FromArgb(161, 193, 255)
                : primary || selected ? Color.FromArgb(111, 145, 239) : Color.FromArgb(65, 75, 94);
            using (var fill = new SolidBrush(tone)) g.FillRectangle(fill, bounds);
            using (var pen = new Pen(border, Focused ? 1.5f : 1f)) g.DrawRectangle(pen, bounds);
            TextRenderer.DrawText(g, Text, Font, bounds, Enabled ? Color.White : Color.FromArgb(135, 148, 168),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }

        void PaintRaceButton(Graphics g, Rectangle bounds)
        {
            bool active = Enabled && (hovered || Focused || pressed);
            Color top = active || Latched ? Color.FromArgb(44, 55, 74) : Color.FromArgb(39, 45, 57);
            Color bottom = Color.FromArgb(24, 29, 40);
            Color edge = active ? Color.FromArgb(110, 131, 161) : Color.FromArgb(80, 91, 109);
            Color text = Enabled ? Color.FromArgb(245, 245, 245) : Color.FromArgb(153, 153, 153);
            const TextFormatFlags row = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
            if (!CheckIndicator || active)
            {
                using (var wash = new LinearGradientBrush(bounds, top, bottom, 90f))
                using (var stroke = new Pen(edge))
                {
                    g.FillRectangle(wash, bounds);
                    g.DrawRectangle(stroke, bounds);
                }
                if (Latched)
                    using (var indicator = new SolidBrush(RaceBlue))
                        g.FillRectangle(indicator, bounds.Left + 1, bounds.Bottom - 3, bounds.Width - 1, 3);
            }
            if (CheckIndicator)
            {
                var box = new Rectangle(bounds.Left + 2, bounds.Top + (bounds.Height - 18) / 2, 18, 18);
                using (var outline = RaceOutline(box, 3))
                using (var fill = new SolidBrush(CheckedIndicator ? RaceBlue : Color.FromArgb(31, 31, 31)))
                using (var stroke = new Pen(CheckedIndicator ? RaceBlue : edge))
                {
                    g.FillPath(fill, outline);
                    g.DrawPath(stroke, outline);
                }
                if (CheckedIndicator)
                    TextRenderer.DrawText(g, "✓", Font, box, Color.White, row | TextFormatFlags.HorizontalCenter);
                TextRenderer.DrawText(g, Text, Font, Rectangle.FromLTRB(box.Right + 10, bounds.Top, bounds.Right - 5, bounds.Bottom), text, row);
                return;
            }
            if (SplitLabel != null)
            {
                var right = Rectangle.FromLTRB(bounds.Left + bounds.Width / 2, bounds.Top, bounds.Right - 39, bounds.Bottom);
                var left = Rectangle.FromLTRB(bounds.Left + 10, bounds.Top, right.Left, bounds.Bottom);
                TextRenderer.DrawText(g, Translate(SplitLabel), Font, left, text, row);
                TextRenderer.DrawText(g, Text, Font, right, text, row | TextFormatFlags.Right);
                using (var chevron = new Pen(text, 1.7f))
                {
                    int x = bounds.Right - 16, y = bounds.Top + bounds.Height / 2;
                    g.DrawLines(chevron, new[] { new Point(x - 4, y - 2), new Point(x, y + 2), new Point(x + 4, y - 2) });
                }
                return;
            }
            if (Keycap != null)
            {
                string label = Text.EndsWith(Keycap, StringComparison.OrdinalIgnoreCase) ?
                    Text.Substring(0, Text.Length - Keycap.Length).TrimEnd(' ', '(') : Text;
                int capWidth = TextRenderer.MeasureText(Keycap, Font, Size.Empty, TextFormatFlags.NoPadding).Width + 8;
                int textWidth = TextRenderer.MeasureText(g, label, Font, new Size(4096, bounds.Height),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
                int labelWidth = Math.Min(bounds.Width - capWidth - 12, textWidth + 4);
                int start = bounds.Left + (bounds.Width - labelWidth - capWidth - 6) / 2;
                var cap = new Rectangle(start + labelWidth + 6, bounds.Top + (bounds.Height - 20) / 2, capWidth, 20);
                var labelArea = new Rectangle(start, bounds.Top, labelWidth, bounds.Height);
                const TextFormatFlags keyLabel = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
                if (textWidth + 4 > labelWidth)
                {
                    using (var compact = new Font(Font.FontFamily, Math.Max(7, Font.SizeInPoints * (labelWidth - 2) / textWidth), Font.Style))
                        TextRenderer.DrawText(g, label, compact, labelArea, text, keyLabel);
                }
                else TextRenderer.DrawText(g, label, Font, labelArea, text, keyLabel);
                using (var outline = RaceOutline(cap, 3))
                using (var stroke = new Pen(Color.FromArgb(175, 175, 175))) g.DrawPath(stroke, outline);
                TextRenderer.DrawText(g, Keycap, Font, cap, text, row | TextFormatFlags.HorizontalCenter);
                return;
            }
            TextRenderer.DrawText(g, Text, Font, bounds, text, row | TextFormatFlags.HorizontalCenter);
        }
    }

    sealed class LauncherMenuColors : ProfessionalColorTable
    {
        static readonly Color Border = Color.FromArgb(61, 77, 101);
        public override Color ToolStripDropDownBackground { get { return Card; } }
        public override Color ImageMarginGradientBegin { get { return Card; } }
        public override Color ImageMarginGradientMiddle { get { return Card; } }
        public override Color ImageMarginGradientEnd { get { return Card; } }
        public override Color MenuItemSelected { get { return Color.FromArgb(43, 72, 125); } }
        public override Color MenuItemBorder { get { return Border; } }
        public override Color MenuBorder { get { return Border; } }
    }


    static Tuple<uint, uint> FindDiscFile(BinaryReader reader, byte[] volume, string filename)
    {
        uint root = BitConverter.ToUInt32(volume, 158);
        uint size = BitConverter.ToUInt32(volume, 166);
        if (size == 0 || size > 1024 * 1024) throw new IOException("Diretório de disco inválido.");
        for (long offset = 0; offset < size; offset += 2048)
        {
            var directory = ReadUserSector(reader, root + offset / 2048);
            for (int entry = 0; entry + 34 <= directory.Length && directory[entry] != 0; entry += directory[entry])
            {
                int length = directory[entry], nameLength = directory[entry + 32];
                if (length < 34 || entry + length > directory.Length || nameLength > length - 33) break;
                var name = Encoding.ASCII.GetString(directory, entry + 33, nameLength).Split(';')[0];
                if (name.Equals(filename, StringComparison.OrdinalIgnoreCase))
                    return Tuple.Create(BitConverter.ToUInt32(directory, entry + 2), BitConverter.ToUInt32(directory, entry + 10));
            }
        }
        throw new IOException("Arquivo ausente na imagem: " + filename);
    }

    static string HashFile(string path)
    {
        using (var input = File.OpenRead(path))
        using (var hash = System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "");
    }

    void BuildCards()
    {
        var card = Tile(pages[5], "Memory Card", 0, 0, 936, 250);
        card.Controls.Add(LabelAt("Os dois cartões são criados ao iniciar. Salve pelo menu do jogo para gravar o progresso.", 21, 52, 890, 33, 10, Muted, false));
        card.Controls.Add(LabelAt("Cartão 1 · memcard1.mcd", 21, 111, 470, 42, 11, Color.White, true));
        card.Controls.Add(LabelAt("Cartão 2 · memcard2.mcd", 21, 174, 470, 42, 11, Color.White, true));
        StyleButton(backup, "Exportar cartão 1", 644, 112, 240, 43, Card);
        backup.Click += delegate { BackupMemory(1); };
        card.Controls.Add(backup);
        StyleButton(backupSecond, "Exportar cartão 2", 644, 175, 240, 43, Card);
        backupSecond.Click += delegate { BackupMemory(2); };
        card.Controls.Add(backupSecond);

        var states = Tile(pages[5], "Estados rápidos", 0, 264, 936, 441);
        states.Controls.Add(LabelAt("Estados rápidos ficam presos à versão do jogo: depois de uma atualização, use o save do Memory Card.", 21, 50, 880, 34, 10, Muted, false));
        savedStates.Bounds = new Rectangle(21, 89, 894, 148);
        savedStates.AccessibleName = "Estados rápidos e data";
        savedStates.BackColor = Card;
        savedStates.ForeColor = Color.White;
        savedStates.IntegralHeight = false;
        states.Controls.Add(savedStates);
        statePreview.Bounds = new Rectangle(21, 286, 216, 134);
        statePreview.AccessibleName = "Miniatura do estado rápido";
        states.Controls.Add(statePreview);
        savedStates.SelectedIndexChanged += delegate { ShowStatePreview(); };
        var refresh = new LauncherButton();
        StyleButton(refresh, "Atualizar lista", 21, 249, 171, 34, Card);
        refresh.Click += delegate { RefreshSavedStates(); };
        states.Controls.Add(refresh);
    }

    static string GameSessionFolder(int gt2Disc, bool pal)
    {
        string folder = gt2Disc < 0 ? Gt1DataFolder
            : Path.Combine(DataFolder, "gt2", gt2Disc == 0 ? "arcade" : "simulation");
        return pal ? Path.Combine(folder, "pal") : folder;
    }

    static bool IsStateDirectory(string folder)
    {
        return Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0;
    }

    void RefreshSavedStates()
    {
        savedStates.BeginUpdate();
        try
        {
            savedStatePaths.Clear();
            savedStates.Items.Clear();
            ShowStatePreview();
            for (int disc = -1; disc < 2; disc++)
            {
                string game = disc < 0 ? "GT1" : "GT2 " + Translate(disc == 0 ? "Arcade" : "Simulação");
                foreach (bool pal in new[] { false, true })
                {
                    string root = GameSessionFolder(disc, pal);
                    if (!IsStateDirectory(GameSessionFolder(disc, false)) || !IsStateDirectory(root)) continue;
                    string edition = game + (pal ? " · PAL" : " · USA");
                    foreach (string folder in Directory.GetDirectories(root, "states*").OrderBy(x => x))
                    {
                        if (!IsStateDirectory(folder)) continue;
                        string profile = edition + " · " + Path.GetFileName(folder);
                        AddSavedStates(folder, profile);
                        AddSavedStates(Path.Combine(folder, "standard"), profile);
                        AddSavedStates(Path.Combine(folder, "practice"), profile + " · " + Translate("Treino"));
                    }
                }
            }
            if (savedStates.Items.Count == 0) savedStates.Items.Add("Nenhum estado rápido encontrado.");
        }
        catch (IOException) { savedStates.Items.Add("Não foi possível ler a lista de estados."); }
        catch (UnauthorizedAccessException) { savedStates.Items.Add("Acesso à pasta de estados indisponível."); }
        finally { savedStates.EndUpdate(); }
    }

    void AddSavedStates(string folder, string profile)
    {
        if (!IsStateDirectory(folder)) return;
        foreach (string path in Directory.GetFiles(folder, "slot*.gtss").OrderBy(x => x))
        {
            if (Path.GetFileName(path) == "slot99.gtss") continue;  // ponto de retomada das configurações no jogo
            savedStatePaths.Add(path);
            savedStates.Items.Add(profile + " · " + Path.GetFileNameWithoutExtension(path) + " · " +
                File.GetLastWriteTime(path).ToString("g"));
        }
    }

    void ShowStatePreview()
    {
        var old = statePreview.Image;
        statePreview.Image = null;
        if (old != null) old.Dispose();
        int index = savedStates.SelectedIndex;
        if (index < 0 || index >= savedStatePaths.Count) return;
        try
        {
            string path = savedStatePaths[index] + ".bmp";
            if (File.Exists(path))
                using (var image = Image.FromFile(path)) statePreview.Image = new Bitmap(image);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
    }

    // Two steps keep the type readable without resizing it on every pixel of a drag.
    static float MenuTextScale(int width, int height)
    {
        if (width >= 1600 && height >= 880) return 1.06f;
        if (width < 1100 || height < 620) return .92f;
        return 1f;
    }

    readonly Dictionary<Tuple<string, float, FontStyle>, Font> menuFonts =
        new Dictionary<Tuple<string, float, FontStyle>, Font>();

    Font MenuFont(string family, float points, FontStyle style)
    {
        var key = Tuple.Create(family, points, style);
        Font result;
        if (!menuFonts.TryGetValue(key, out result))
        {
            result = new Font(family, points, style);
            menuFonts.Add(key, result);
        }
        return result;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            FlushPendingPreferences();
            preferenceWriteTimer.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            if (bezelArtwork != null) bezelArtwork.Dispose();
            liveBezelMenu.Dispose();
            navigationTimer.Dispose();
            if (statePreview.Image != null) statePreview.Image.Dispose();
            if (bezelPreview.Image != null) bezelPreview.Image.Dispose();
            foreach (var font in menuFonts.Values) font.Dispose();
            menuFonts.Clear();
        }
    }

    void SizeCircuitLayout()
    {
        int width = dashboard.ClientSize.Width;
        int height = dashboard.ClientSize.Height;
        if (width < 1 || height < 1) return;
        float textScale = MenuTextScale(width, height);
        play.Font = MenuFont("Segoe UI", (float)Math.Round(12 * textScale), FontStyle.Bold);
        if (currentPage == 0)
        {
            pages[0].Bounds = new Rectangle(0, 0, width, height);
            status.Bounds = new Rectangle(width / 4, height / 2, width / 2, 32);
            status.BringToFront();
        }
        else
        {
            for (int i = 0; i < tabs.Length; i++)
                tabs[i].Font = MenuFont("Segoe UI", 11 * textScale, i == 0 ? FontStyle.Bold : FontStyle.Regular);
            settingsHeading.Font = MenuFont("Segoe UI", (float)Math.Round(23 * textScale), FontStyle.Regular);
            int wide = Math.Max(1, width - SettingsX - 20);
            int footer = height - 64;
            headingLine.Width = footerLine.Width = wide;
            settingsHeading.Width = wide;
            footerLine.Top = footer;
            play.Bounds = new Rectangle(SettingsX + wide - 183, footer + 10, 183, 43);
            status.Bounds = new Rectangle(SettingsX, footer + 10, Math.Max(1, wide - 195), 43);
            dashboardFullscreenButton.Top = footer + 10;
            for (int index = 1; index < pages.Length; index++)
                pages[index].Bounds = new Rectangle(SettingsX, 74, wide, Math.Max(1, footer - 83));

            foreach (var item in settingsTiles)
                LayoutSettingsBody(item.Key, item.Value, textScale);
        }
    }

    void LayoutSettingsBody(Panel body, GlassCard[] tiles, float textScale)
    {
        if (tiles.Length == 0) return;
        int width = Math.Max(1, body.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
        int gap = 14;
        bool columns = (body == pages[3] || body == pages[4]) && width >= 840 && tiles.Length == 2;
        bool graphicsColumns = body == pages[1] && width >= 1120 && tiles.Length == 4;
        Point scroll = body.AutoScrollPosition;
        int y = 0, imageBottom = 0;
        body.SuspendLayout();
        for (int i = 0; i < tiles.Length; i++)
        {
            var tile = tiles[i];
            bool split = columns || (graphicsColumns && i > 0);
            int leftWidth = (width - gap) / 2;
            int column = columns ? i : graphicsColumns && i == 2 ? 1 : 0;
            int tileWidth = !split ? width : column == 0 ? leftWidth : width - gap - leftWidth;
            int designHeight = tile.DesignHeight;
            if (tile == profileTile && tileWidth < 480) designHeight += 84;
            int tileHeight = (int)Math.Ceiling(designHeight * textScale);
            int top = graphicsColumns && i == 3 ? imageBottom : y;
            tile.Bounds = new Rectangle(scroll.X + column * (leftWidth + gap),
                scroll.Y + top, tileWidth, tileHeight);
            tile.LayoutContents(textScale, MenuFont);
            if (tile == profileTile)
            {
                var buttons = tile.Controls.OfType<Button>().ToArray();
                int perRow = tileWidth >= 480 ? buttons.Length : 1;
                int buttonWidth = (tileWidth - 42 - (perRow - 1) * 9) / perRow;
                profileSummary.Top = (int)Math.Round((perRow > 1 ? 89 : 173) * textScale);
                for (int j = 0; j < buttons.Length; j++)
                    buttons[j].Bounds = new Rectangle(21 + (j % perRow) * (buttonWidth + 9),
                        (int)Math.Round((49 + (j / perRow) * 42) * textScale), buttonWidth, (int)Math.Round(34 * textScale));
                foreach (var button in buttons) FitText(button, MenuFont);
            }
            if (graphicsColumns && i == 1) imageBottom = top + tileHeight + gap;
            if (!columns && (!graphicsColumns || i == 0)) y += tileHeight + gap;
        }
        body.ResumeLayout();
    }

    // Largura para mostrar a opção mais longa de uma lista, com a seta e as margens.
    static int ComboTextWidth(ComboBox combo)
    {
        int widest = 0;
        foreach (object item in combo.Items)
            widest = Math.Max(widest, TextRenderer.MeasureText(combo.GetItemText(item), combo.Font).Width);
        return widest + SystemInformation.VerticalScrollBarWidth + 16;
    }

    // Se o texto não cabe no espaço, reduz a fonte em passos de meio ponto (até 80%); se ainda assim
    // não couber, o rótulo termina em reticências e mostra o texto inteiro ao passar o mouse.
    static void FitText(Control control, Func<string, float, FontStyle, Font> fontFor)
    {
        if (string.IsNullOrEmpty(control.Text) || control.Width < 8 || control.Height < 8) return;
        var key = Tuple.Create(control.Text, control.Size, control.Font);
        var fitted = control.Tag as Tuple<string, Size, Font>;
        if (fitted != null && fitted.Item1 == key.Item1 && fitted.Item2 == key.Item2 && ReferenceEquals(fitted.Item3, key.Item3)) return;
        Font font = control.Font;
        float smallest = Math.Max(7.5f, font.SizeInPoints * .8f);
        while (!TextFits(control, font) && font.SizeInPoints - .5f >= smallest)
            font = fontFor(font.Name, font.SizeInPoints - .5f, font.Style);
        if (!ReferenceEquals(font, control.Font)) control.Font = font;
        var label = control as Label;
        if (label != null) label.AutoEllipsis = !TextFits(control, font);
        control.Tag = Tuple.Create(control.Text, control.Size, control.Font);
    }

    static bool TextFits(Control control, Font font)
    {
        if (control is CheckBox)
            return TextRenderer.MeasureText(control.Text, font).Width + 22 <= control.Width;
        if (control is Button)
            return TextRenderer.MeasureText(control.Text, font).Width + 14 <= control.Width;
        var size = TextRenderer.MeasureText(control.Text, font, new Size(control.Width, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
        return size.Height <= control.Height + 2 && size.Width <= control.Width + 1;
    }

    sealed class CircuitDashboard : Panel
    {
        public CircuitDashboard() { DoubleBuffered = true; ResizeRedraw = true; }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (ClientSize.Width < 1 || ClientSize.Height < 1) return;
            var graphics = e.Graphics;
            graphics.Clear(Surface);
            using (var fill = new SolidBrush(Color.FromArgb(16, 19, 26)))
                graphics.FillRectangle(fill, 0, 0, 219, ClientSize.Height);
            using (var divider = new Pen(SettingsDivider))
                graphics.DrawLine(divider, 219, 0, 219, ClientSize.Height);
        }
    }

    sealed class GlassCard : Panel
    {
        int designWidth;
        Dictionary<Control, Rectangle> designBounds;
        Dictionary<Control, Font> designFonts;
        internal int DesignHeight { get; private set; }

        internal void CaptureLayout()
        {
            designWidth = Width;
            DesignHeight = Height;
            designBounds = Controls.Cast<Control>().ToDictionary(control => control, control => control.Bounds);
            designFonts = designBounds.Keys.Where(control => control is Label || control is Button ||
                control is CheckBox || control is ComboBox || control is ListBox).ToDictionary(control => control, control => control.Font);
        }

        internal void LayoutContents(float textScale, Func<string, float, FontStyle, Font> fontFor)
        {
            if (designBounds == null) return;
            SuspendLayout();
            foreach (var entry in designBounds)
            {
                Control control = entry.Key;
                Rectangle bounds = entry.Value;
                int right = designWidth - bounds.Right;
                Font font;
                if (designFonts.TryGetValue(control, out font))
                {
                    var scaledFont = fontFor(font.Name, (float)Math.Round(font.SizeInPoints * textScale * 2) / 2, font.Style);
                    if (!ReferenceEquals(control.Font, scaledFont)) control.Font = scaledFont;
                }
                var combo = control as ComboBox;
                if (combo != null)
                {
                    // a caixa cresce até caber a opção mais longa, sem invadir o título da linha
                    int needed = ComboTextWidth(combo);
                    int wanted = Math.Max(bounds.Width, needed);
                    bounds.X = Math.Max(designWidth >= 800 ? 200 : 180, Width - right - wanted);
                    bounds.Width = Math.Max(1, Math.Min(wanted, Width - bounds.X - 18));
                    combo.DropDownWidth = Math.Max(bounds.Width, needed);
                }
                else if ((control is Button || control is TrackBar) && bounds.Left >= 250 && right <= 60)
                {
                    bounds.X = Math.Max(control is TrackBar ? 250 : bounds.Left >= 250 && designWidth >= 800 ? 180 : 170,
                        Width - right - bounds.Width);
                    bounds.Width = Math.Max(1, Math.Min(bounds.Width, Width - bounds.X - 18));
                }
                else if (control is CheckBox)
                {
                    bounds.Width = Math.Max(1, Width - bounds.Left - 14);
                }
                else if (control is Panel || control is ListBox || ((control is Label || control is TrackBar)
                    && bounds.Left <= 41 && right <= 76))
                {
                    bounds.Width = Math.Max(1, Width - bounds.Left - right);
                }
                else
                {
                    bounds.Width = Math.Max(1, Math.Min(bounds.Width, Width - bounds.Left - 14));
                }
                bounds.Y = (int)Math.Round(bounds.Y * textScale);
                if (bounds.Height > 1) bounds.Height = (int)Math.Round(bounds.Height * textScale);
                control.Bounds = bounds;
            }
            // todas as listas do cartão ficam com a mesma largura e alinhadas à mesma borda direita
            var combos = designBounds.Keys.OfType<ComboBox>().ToArray();
            if (combos.Length > 1)
            {
                int edge = combos.Min(item => item.Right);
                int common = Math.Min(combos.Max(item => item.Width), edge - (designWidth >= 800 ? 200 : 180));
                foreach (var item in combos)
                {
                    item.SetBounds(edge - common, item.Top, Math.Max(1, common), item.Height);
                    item.DropDownWidth = Math.Max(item.Width, ComboTextWidth(item));
                }
            }
            // um título ao lado de uma caixa ou botão termina antes dela
            foreach (var label in designBounds.Keys.OfType<Label>())
                foreach (Control other in designBounds.Keys)
                    if ((other is ComboBox || other is Button || other is TrackBar) && other.Visible &&
                        other.Left > label.Left && other.Top < label.Bottom && other.Bottom > label.Top)
                        label.Width = Math.Max(1, Math.Min(label.Width, other.Left - label.Left - 10));
            foreach (Control control in designBounds.Keys)
            {
                Font font;
                if (designFonts.TryGetValue(control, out font)) FitText(control, fontFor);
            }
            ResumeLayout();
        }

        public GlassCard() { DoubleBuffered = true; ResizeRedraw = true; }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            if (Width < 2 || Height < 2) return;
            using (var stroke = new Pen(SettingsDivider))
                e.Graphics.DrawLine(stroke, 0, Height - 1, Width - 1, Height - 1);
        }
    }

    sealed class Hero : Panel
    {
        internal static readonly Bitmap Logo = LoadArtwork("GT1.Logo");
        internal static readonly Bitmap Logo2 = LoadArtwork("GT2.Logo");

        public Hero()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        static Bitmap LoadArtwork(string key)
        {
            var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(key);
            if (stream == null) return null;  // imagem não embutida na compilação: segue sem ela
            using (stream)
            using (var source = Image.FromStream(stream))
                return new Bitmap(source);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (Width < 2 || Height < 2) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            var background = new Rectangle(0, 0, Width, Height);
            using (var fill = new LinearGradientBrush(background,
                Color.FromArgb(35, 49, 77), Surface, 30f))
                g.FillRectangle(fill, background);

            if (Logo == null) return;
            var logoBox = new RectangleF(Width * .065f, Height * .25f, Width * .27f, Height * .35f);
            float logoScale = Math.Min(logoBox.Width / Logo.Width, logoBox.Height / Logo.Height);
            float logoWidth = Logo.Width * logoScale;
            float logoHeight = Logo.Height * logoScale;
            g.DrawImage(Logo, new RectangleF(
                logoBox.X + (logoBox.Width - logoWidth) / 2f, logoBox.Y + (logoBox.Height - logoHeight) / 2f,
                logoWidth, logoHeight));
        }
    }
}





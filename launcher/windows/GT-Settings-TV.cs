using System.Diagnostics;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

// Configurações no Modo TV (conceito C1): uma opção por linha, valor trocado com ◀ ▶ e a legenda dos
// botões no rodapé. Gráficos, Tela e áudio, Controles e Sobre valem para os dois jogos; Moldura e
// Memory Card são de cada jogo (LT/RT ou L2/R2 escolhem o jogo). As linhas só leem e mudam os
// controles das páginas antigas, que continuam salvando as preferências e aplicando as regras.
sealed partial class Launcher
{
    const int PadGamePrevious = 1024, PadGameNext = 2048;
    static string TvPreferences { get { return Path.Combine(LauncherDataFolder, "launcher-tv.txt"); } }
    static readonly string[] UiSizeNames = { "Automático", "Menor", "Maior", "Muito maior" };
    static readonly float[] UiSizeFactors = { 1f, .88f, 1.12f, 1.25f };
    static readonly string[] TvSectionNames = { "Gráficos", "Tela e áudio", "Controles", "Moldura", "Memory Card", "Conquistas", "Sobre" };
    // página antiga correspondente a cada seção (mantém currentPage fora do início)
    static readonly int[] TvSectionPages = { 1, 3, 4, 3, 5, 2, 6 };
    static readonly string[] TvProfileNames = { "Leve · 2×", "Equilibrado · 4×", "Máximo · 8×", "Compatibilidade · 1×" };
    TvSettings tv;
    int uiSize;
    bool graphicsAdvanced;
    bool gt2DrawDistance;
    bool dpiPreference = true;
    // Efeitos de imagem do runtime (Direct3D 11), aplicados antes do FSR/CAS
    int aaMode = 1;       // anti-serrilhado ligado: 0 FXAA, 1 SMAA
    int bloomLevel = 1;   // brilho das luzes: 0 desligado, 1 leve, 2 médio
    int colorLut;         // 0 desligado, 1 TV de tubo, 2 moderno, 3 tarde dourada
    int drawMode;         // quem desenha o jogo: 0 automático, 1 placa de vídeo, 2 processador
    static readonly string[] DrawNames = { "Automático", "Placa de vídeo", "Processador" };
    static readonly string[] DrawKeys = { "auto", "gpu", "cpu" };
    // o motor grava este arquivo quando o jogo fecha com erro desenhando na placa; no automático,
    // as próximas sessões ficam no processador até a escolha ser feita de novo
    static string GpuFailedFile { get { return Path.Combine(Gt1DataFolder, "gpu-failed.txt"); } }
    // o ajuste automático da placa de vídeo (escala e efeitos que o jogo baixou por lentidão)
    static void ForgetGpuSpeedCheck()
    {
        try
        {
            string file = Path.Combine(Gt1DataFolder, "perf-gpu.txt");
            if (File.Exists(file)) File.Delete(file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // Quem desenhou a última sessão, lido do gt.log do motor (mostrado em "Seu PC")
    static string lastDrawing;
    static DateTime lastDrawingStamp;
    static string LastDrawing()
    {
        try
        {
            string[] candidates = {
                Path.Combine(Gt1DataFolder, "gt.log"),
                Path.Combine(Gt1DataFolder, "pal", "gt.log"),
                Path.Combine(DataFolder, "gt2", "arcade", "gt.log"),
                Path.Combine(DataFolder, "gt2", "arcade", "pal", "gt.log"),
                Path.Combine(DataFolder, "gt2", "simulation", "gt.log"),
                Path.Combine(DataFolder, "gt2", "simulation", "pal", "gt.log")
            };
            string log = null;
            DateTime stamp = DateTime.MinValue;
            foreach (string path in candidates)
            {
                if (!File.Exists(path)) continue;
                DateTime modified = File.GetLastWriteTimeUtc(path);
                if (log == null || modified > stamp) { log = path; stamp = modified; }
            }
            if (log == null) return null;
            if (lastDrawing != null && stamp == lastDrawingStamp) return lastDrawing;
            string found = null;
            using (var reader = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
            {
                string line;
                int lines = 0;
                while ((line = reader.ReadLine()) != null && lines++ < 400)
                {
                    int at = line.IndexOf("drawing: graphics card (");
                    if (at >= 0)
                    {
                        string name = line.Substring(at + 24).TrimEnd(')');
                        found = Translate("Última sessão: placa de vídeo") + " · " + name;
                        break;
                    }
                    if (line.Contains("drawing on the graphics card unavailable") || line.Contains("drawing: processor ("))
                    {
                        found = Translate("Última sessão: processador (a placa não pôde desenhar)");
                        break;
                    }
                    if (line.Contains("drawing: processor"))
                    {
                        found = Translate("Última sessão: processador");
                        break;
                    }
                }
            }
            lastDrawing = found ?? "";
            lastDrawingStamp = stamp;
            return lastDrawing;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
    readonly int[] tvMemoryAction = new int[2];
    bool tvFolderReset;                          // Memory Card: a linha da pasta está em "Voltar para data/memory_card"
    static readonly string[] AaNames = { "Desligado", "FXAA", "SMAA" };
    static readonly string[] BloomNames = { "Desligado", "Leve", "Médio" };
    static readonly string[] LutKeys = { "", "tv", "modern", "golden" };
    static readonly string[] ColorNames = { "Original", "Vivo", "Cinema", "TV de tubo", "Moderno", "Tarde dourada" };
    static readonly string[] ColorHelp = {
        "As cores do PlayStation, sem ajuste.",
        "Realça as cores sem estourar.",
        "Puxa para tons quentes, como filme.",
        "Cores de TV de tubo: pretos mais suaves e tom quente.",
        "Contraste e cores de jogo atual, sem saturar demais.",
        "Tons dourados nas luzes e sombras levemente azuladas." };

    // Opções extras na linha de comando do jogo (chamado no fim de GameOptions).
    string TvEffectOptions()
    {
        if (!UseModernRuntime) return "";
        string options = "";
        if (gpuAntiAliasing.Checked && aaMode == 1) options += " --aa-smaa";
        if (bloomLevel > 0) options += " --bloom " + bloomLevel;
        if (colorLut >= 1 && colorLut <= 3) options += " --color-lut " + LutKeys[colorLut];
        options += " --renderer " + DrawKeys[Math.Max(0, Math.Min(2, drawMode))];
        return options;
    }

    // ---- nitidez em telas com escala (125%, 150%…) ------------------------------------------
    // Com a opção ligada, o launcher pede ao Windows os pixels reais do monitor (DPI do sistema) em vez
    // de ser desenhado pequeno e ampliado. Vale ao abrir o launcher; o jogo recebe a mesma configuração.
    internal static bool DpiAware;
    internal static float DpiScale = 1;
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    static void ConfigureDpi()
    {
        bool wanted = true;
        try
        {
            if (File.Exists(TvPreferences))
                foreach (string line in File.ReadLines(TvPreferences))
                    if (line.Trim() == "dpi_aware=0") wanted = false;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        if (wanted && Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            try { DpiAware = SetProcessDPIAware(); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
        if (DpiAware)
            try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) DpiScale = Math.Max(1f, g.DpiX / 96f); }
            catch (Exception) { DpiScale = 1; }
    }

    // tamanho em pixels reais para medidas pensadas em 100%
    internal static int D(int value) { return (int)Math.Round(value * DpiScale); }

    // ---- fontes ------------------------------------------------------------------------------
    // Títulos, abas, valores e botões usam Titillium Web (SIL Open Font License, embutida no launcher;
    // licença em system/licenses). O texto corrido usa a Segoe UI Variable do Windows 11, ou a Segoe UI.
    static readonly PrivateFontCollection embeddedFonts = new PrivateFontCollection();
    static FontFamily titleSemibold, titleBold;
    static string bodyFamily = "Segoe UI", smallFamily = "Segoe UI", semiFamily = "Segoe UI";
    static bool fontsReady;
    [DllImport("gdi32.dll")]
    static extern IntPtr AddFontMemResourceEx(IntPtr font, uint length, IntPtr reserved, ref uint installed);

    static void PrepareFonts()
    {
        if (fontsReady) return;
        fontsReady = true;
        try
        {
            var installed = new InstalledFontCollection().Families.Select(f => f.Name).ToList();
            if (installed.Contains("Segoe UI Variable Text")) bodyFamily = "Segoe UI Variable Text";
            if (installed.Contains("Segoe UI Variable Small")) smallFamily = "Segoe UI Variable Small";
            else smallFamily = bodyFamily;
            if (installed.Contains("Segoe UI Semibold")) semiFamily = "Segoe UI Semibold";
            else semiFamily = bodyFamily;
        }
        catch (Exception) { }
        foreach (string key in new[] { "GT.Font.SemiBold", "GT.Font.Bold" })
        {
            try
            {
                using (var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream(key))
                {
                    if (stream == null) continue;
                    var data = new byte[stream.Length];
                    stream.Read(data, 0, data.Length);
                    IntPtr memory = Marshal.AllocCoTaskMem(data.Length);  // fica alocada enquanto o launcher roda
                    Marshal.Copy(data, 0, memory, data.Length);
                    embeddedFonts.AddMemoryFont(memory, data.Length);
                    uint count = 0;
                    try { AddFontMemResourceEx(memory, (uint)data.Length, IntPtr.Zero, ref count); }  // para o texto ClearType (GDI)
                    catch (DllNotFoundException) { }
                    catch (EntryPointNotFoundException) { }
                }
            }
            catch (IOException) { }
            catch (ArgumentException) { }
        }
        try
        {
            foreach (var family in embeddedFonts.Families)
            {
                if (family.Name == "Titillium Web SemiBold" && family.IsStyleAvailable(FontStyle.Regular)) titleSemibold = family;
                if (family.Name == "Titillium Web" && family.IsStyleAvailable(FontStyle.Bold)) titleBold = family;
            }
        }
        catch (Exception) { }
        titleSemibold = UsableFamily(titleSemibold, "Titillium Web SemiBold", FontStyle.Regular);
        titleBold = UsableFamily(titleBold, "Titillium Web", FontStyle.Bold);
    }

    // Confere se a fonte realmente desenha; se a embutida falhar, tenta a instalada com o mesmo nome.
    // Sem nenhuma das duas, o launcher usa a Segoe UI.
    static FontFamily UsableFamily(FontFamily family, string name, FontStyle style)
    {
        foreach (var candidate in new[] { family, InstalledFamily(name) })
        {
            if (candidate == null) continue;
            try
            {
                using (var probe = new Bitmap(1, 1))
                using (var g = Graphics.FromImage(probe))
                using (var font = new Font(candidate, 12, style, GraphicsUnit.Pixel))
                {
                    if (font.GetHeight(g) > 0 && TextRenderer.MeasureText(g, "Gráficos", font).Width > 0) return candidate;
                }
            }
            catch (Exception) { }
        }
        return null;
    }

    static FontFamily InstalledFamily(string name)
    {
        try { return new InstalledFontCollection().Families.FirstOrDefault(f => f.Name == name); }
        catch (Exception) { return null; }
    }
    string gt2Bezel = DefaultBezelFor(2);
    int statusShownAt = -100000;
    // Memory Cards: os dois cartões valem para os dois jogos. O jogo sempre usa data/memory_card/memcardN.mcd;
    // com uma pasta escolhida, o launcher sincroniza antes de abrir e depois de fechar o jogo.
    string memcardFolder = "";
    readonly string[] memcardSynced = { "", "" };

    void BuildTvSettings()
    {
        LoadTvPreferences();
        LoadAchievementAccount();
        tv = new TvSettings(this) { Dock = DockStyle.Fill, Visible = false, TabStop = true, AccessibleName = Translate("Configurações") };
        dashboard.Controls.Add(tv);
        tv.BringToFront();
        status.TextChanged += delegate {
            statusShownAt = Environment.TickCount;
            if (tv.Visible) tv.Invalidate();
        };
        devices.TextChanged += delegate { if (tv.Visible) tv.Invalidate(); };
    }

    void ShowTvSettings(int page)
    {
        HideFocusRing();
        tv.OpenSection(Math.Max(0, Array.IndexOf(TvSectionPages, page)));
        tv.BringToFront();
        tv.Visible = true;
        tv.Focus();
    }

    bool TvHandlePad(int pressed)
    {
        if (tv == null || !tv.Visible) return false;
        tv.Pad(pressed);
        return true;
    }

    void LoadTvPreferences()
    {
        try
        {
            if (!File.Exists(TvPreferences)) return;
            foreach (string line in File.ReadLines(TvPreferences))
            {
                var entry = line.Split(new[] { '=' }, 2);
                if (entry.Length != 2) continue;
                int value;
                if (entry[0] == "gt2_disc" && Int32.TryParse(entry[1], out value) && value >= 0 && value <= 1) selectedGt2Disc = value;
                else if (entry[0] == "language") { int language = Array.IndexOf(LanguageCodes, entry[1]); if (language >= 0) uiLanguage = language; }
                else if (entry[0] == "gt2_draw_distance") gt2DrawDistance = entry[1] == "1";
                else if (entry[0] == "dpi_aware") dpiPreference = entry[1].Trim() != "0";
                else if (entry[0] == "aa_mode" && Int32.TryParse(entry[1], out value) && value >= 0 && value <= 1) aaMode = value;
                else if (entry[0] == "bloom" && Int32.TryParse(entry[1], out value) && value >= 0 && value <= 2) bloomLevel = value;
                else if (entry[0] == "color_lut" && Int32.TryParse(entry[1], out value) && value >= 0 && value <= 3) colorLut = value;
                else if (entry[0] == "draw_mode" && Int32.TryParse(entry[1], out value) && value >= 0 && value <= 2)
                {
                    drawMode = value;
                    ProfileForProcessor = value == 2;
                }
                else if (entry[0] == "ui_size" && Int32.TryParse(entry[1], out value) && value >= 0 && value < UiSizeNames.Length)
                    uiSize = value;
                else if (entry[0] == "memcard_folder") memcardFolder = entry[1].Trim();
                else if (entry[0].StartsWith("memcard_global_sync_", StringComparison.Ordinal) &&
                    Int32.TryParse(entry[0].Substring("memcard_global_sync_".Length), out value) && value >= 0 && value < memcardSynced.Length)
                    memcardSynced[value] = entry[1].Trim();
                else if (entry[0] == "favorite_game" && Int32.TryParse(entry[1], out value) && (value == 1 || value == 2)) favoriteGame = value;
                else if (entry[0] == "bezel_gt2" && (entry[1] == "" ||
                         (entry[1].EndsWith("-gt2") && Array.IndexOf(BezelStyles, entry[1].Substring(0, entry[1].Length - 4)) >= 0)))
                    gt2Bezel = entry[1];
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    void SaveTvPreferences()
    {
        tvPreferencesPending = true;
        SchedulePreferenceWrite();
    }

    void WriteTvPreferences()
    {
        try
        {
            Directory.CreateDirectory(LauncherDataFolder);
            File.WriteAllLines(TvPreferences, new[] {
                "gt2_disc=" + selectedGt2Disc,
                "language=" + LanguageCodes[uiLanguage],
                "gt2_draw_distance=" + (gt2DrawDistance ? "1" : "0"),
                "ui_size=" + uiSize, "dpi_aware=" + (dpiPreference ? "1" : "0"),
                "aa_mode=" + aaMode, "bloom=" + bloomLevel, "draw_mode=" + drawMode, "color_lut=" + colorLut, "bezel_gt2=" + gt2Bezel, "memcard_folder=" + memcardFolder,
                 "favorite_game=" + favoriteGame }.Concat(memcardSynced.Select((hash, index) => "memcard_global_sync_" + index + "=" + hash)));
        }
        catch (IOException) { status.Text = Translate("Não foi possível salvar as configurações nesta pasta."); }
        catch (UnauthorizedAccessException) { status.Text = Translate("Sem permissão para salvar as configurações nesta pasta."); }
    }

    // ---- linhas ----------------------------------------------------------------------------
    sealed class TvRow
    {
        public string Title = "";
        public Func<string> Help = () => "";
        public Func<string> Value = () => "";
        public Func<bool> Enabled = () => true;
        public Action<int> Change;     // ◀ ▶; null quando a linha não tem valor para trocar
        public Action Activate;        // A / Enter / clique
        public bool Toggle, Info, Group;
        public Func<int> Level;        // 0–100: barra sob o valor (volume)
        public Func<IEnumerable<string>> Options;  // todos os valores possíveis: a coluna cabe o mais longo
        public string[] Regions;
        public string BadgeKey;
        public string StatePath;       // estado rápido: miniatura no painel ao lado
    }

    static TvRow TvChoice(string title, ComboBox combo, Func<string> help)
    {
        return new TvRow {
            Title = title,
            Help = help ?? (() => ""),
            Value = () => combo.SelectedIndex >= 0 && combo.SelectedIndex < combo.Items.Count
                ? combo.GetItemText(combo.Items[combo.SelectedIndex]) : "—",
            Enabled = () => combo.Enabled && combo.Items.Count > 0,
            Options = () => combo.Items.Cast<object>().Select(item => combo.GetItemText(item)),
            Change = step => {
                int next = combo.SelectedIndex + step;
                if (next >= 0 && next < combo.Items.Count) combo.SelectedIndex = next;
            },
            Activate = () => { if (combo.Items.Count > 0) combo.SelectedIndex = (combo.SelectedIndex + 1) % combo.Items.Count; }
        };
    }

    // Linha de escolha que junta mais de um controle: names = valores, get/set = índice combinado.
    static TvRow TvCombined(string title, string[] names, Func<int> get, Action<int> set, Func<string> help, Func<bool> enabled)
    {
        return new TvRow {
            Title = title,
            Help = help ?? (() => ""),
            Value = () => names[Math.Max(0, Math.Min(names.Length - 1, get()))],
            Enabled = enabled,
            Options = () => names,
            Change = step => {
                int next = get() + step;
                if (next >= 0 && next < names.Length) set(next);
            },
            Activate = () => set((get() + 1) % names.Length)
        };
    }

    static TvRow TvToggle(string title, CheckBox check, string help)
    {
        return new TvRow {
            Title = title, Toggle = true,
            Help = () => help ?? "",
            Value = () => check.Checked ? "Ligado" : "Desligado",
            Enabled = () => check.Enabled,
            Change = step => check.Checked = step > 0,
            Activate = () => check.Checked = !check.Checked
        };
    }

    static TvRow TvAction(string title, string value, Action action, string help, Func<bool> enabled)
    {
        return new TvRow {
            Title = title, Help = () => help ?? "", Value = () => value, Activate = action,
            Enabled = enabled ?? (() => true)
        };
    }

    static TvRow TvInfo(string title, Func<string> value, string help)
    {
        return new TvRow { Title = title, Info = true, Value = value ?? (() => ""), Help = () => help ?? "" };
    }

    string GraphicsSummary()
    {
        bool gt2 = busy ? sessionGt2 : pictureHome != null && pictureHome.IsGt2Selected;
        int slot = gt2 ? selectedGt2Disc + 1 : 0;
        string title = gt2 ? (slot == 1 ? "GT2 Arcade" : "GT2 Simulação") : "Gran Turismo";
        bool pal = File.Exists(europeanDiscs[slot]), usa = File.Exists(americanDiscs[slot]);
        string region = busy ? (sessionPal ? "PAL 50 Hz" : "NTSC 60 Hz")
            : pal && usa ? "PAL / NTSC" : pal ? "PAL 50 Hz" : usa ? "NTSC 60 Hz" : "Disco ausente";
        int internalScale = InternalScales[Math.Max(0, scale.SelectedIndex)];
        string resolution = internalScale == 0 ? "Escala automática" : internalScale + "× interno";
        return title + " · " + region + " · " + resolution + " · " + aspect.Text;
    }

    static TvRow TvGroup(string title)
    {
        return new TvRow { Title = title, Info = true, Group = true };
    }

    bool HasOnlyEuropeanDiscs()
    {
        bool anyUsa = americanDiscs.Any(p => File.Exists(p));
        bool anyPal = europeanDiscs.Any(p => File.Exists(p));
        return !anyUsa && anyPal;
    }

    List<TvRow> TvRows(int section, int game)
    {
        var rows = new List<TvRow>();
        switch (section)
        {
            case 0: {
                rows.Add(TvGroup("Qualidade"));
                rows.Add(new TvRow {
                    Title = "Perfil",
                    Help = () => Translate("Ajusta tudo de uma vez. Indicado para este PC:") + " " + Translate(TvProfileNames[RecommendedProfile()]) + ".",
                    Value = () => { int p = MatchingProfile(); return p >= 0 ? TvProfileNames[p] : "Personalizado"; },
                    Options = () => TvProfileNames.Concat(new[] { "Personalizado" }),
                    Change = step => {
                        int p = MatchingProfile();
                        if (p < 0) p = step > 0 ? -1 : TvProfileNames.Length;
                        int next = p + step;
                        if (next >= 0 && next < TvProfileNames.Length) ApplyProfile(next);
                    },
                    Activate = () => ApplyProfile((MatchingProfile() + 1) % TvProfileNames.Length)
                });
                rows.Add(TvChoice("Resolução interna", scale, () => drawMode == 2
                    ? "Quanto maior, mais nítido e mais pesado para o processador."
                    : "Quanto maior, mais nítido. Com a placa de vídeo, 8× roda leve."));
                rows.Add(TvGroup("Tela"));
                rows.Add(TvChoice("Proporção", aspect, () => "Escolha 4:3, 16:9, 21:9 ou preencher."));
                rows.Add(TvInfo("Cor do jogo", () => trueColor.Checked ? "24 bits" : "15 bits", null));
                rows.Add(new TvRow {
                    Title = "Ajustes avançados",
                    Value = () => graphicsAdvanced ? "Recolher" : "Expandir",
                    Activate = () => { graphicsAdvanced = !graphicsAdvanced; tv.Rebuild(false); }
                });
                if (!graphicsAdvanced) break;

                rows.Add(TvChoice("Placa de vídeo", videoAdapter, () => adapterStatus.Text));
                rows.Add(TvChoice("Apresentação gráfica", rendererChoice, () => "Direct3D 11 é o recomendado. Vulkan (DXVK) é a alternativa."));
                // quem desenha o jogo: a placa de vídeo (rápido em qualquer resolução) ou o processador
                rows.Add(TvCombined("Desenho do jogo", DrawNames, () => drawMode,
                    i => {
                        drawMode = i;
                        ProfileForProcessor = i == 2;
                        // escolher de novo libera a placa depois de uma falha registrada
                        try { if (File.Exists(GpuFailedFile)) File.Delete(GpuFailedFile); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                        ForgetGpuSpeedCheck();
                        SaveTvPreferences();
                    },
                    () => drawMode == 0 && File.Exists(GpuFailedFile)
                        ? "O jogo fechou com erro usando a placa de vídeo. Nessa placa e resolução o processador desenha; escolha de novo para testar a placa."
                        : drawMode == 0 ? "Usa a placa de vídeo quando houver uma de verdade (até as integradas); senão, o processador."
                        : drawMode == 1 ? "A placa de vídeo desenha o jogo e o processador fica livre para o resto."
                        : "O processador desenha, como antes. Use se algum efeito sair errado na placa.",
                    () => UseModernRuntime));
                rows.Add(TvToggle("Sincronização vertical", videoSync,
                    "Evita cortes na imagem. Com G-SYNC, FreeSync ou Smooth Motion no driver, pode ficar desligada."));
                // Filtro de saída com a intensidade do CAS dentro da própria lista
                rows.Add(TvCombined("Filtro de saída",
                    new[] { outputFilter.GetItemText(outputFilter.Items[0]), outputFilter.GetItemText(outputFilter.Items[1]),
                            "AMD CAS · 8× · nitidez leve", "AMD CAS · 8× · nitidez média", "AMD CAS · 8× · nitidez forte",
                            outputFilter.GetItemText(outputFilter.Items[3]), outputFilter.GetItemText(outputFilter.Items[4]) },
                    () => outputFilter.SelectedIndex < 2 ? Math.Max(0, outputFilter.SelectedIndex)
                        : outputFilter.SelectedIndex == 2 ? 2 + Math.Max(0, casStrength.SelectedIndex) : outputFilter.SelectedIndex + 2,
                    i => {
                        if (i >= 2 && i <= 4) casStrength.SelectedIndex = i - 2;
                        outputFilter.SelectedIndex = i < 2 ? i : i <= 4 ? 2 : i - 2;
                    },
                    () => DescribeFilter(outputFilter.SelectedIndex, InternalScales[Math.Max(0, scale.SelectedIndex)]),
                    () => outputFilter.Enabled));
                rows.Add(TvChoice("Filtro de texturas", textureFilter, () => "Bilinear suaviza; JINC2 suaviza mantendo os detalhes."));
                // Cores: o ajuste do jogo (Vivo, Cinema) e os filtros de cor (LUT) numa lista só
                rows.Add(TvCombined("Cores", ColorNames,
                    () => colorLut > 0 ? 2 + colorLut : Math.Max(0, colorGrade.SelectedIndex),
                    i => {
                        colorLut = i >= 3 ? i - 2 : 0;
                        colorGrade.SelectedIndex = i <= 2 ? i : 0;
                        SaveTvPreferences();
                    },
                    () => ColorHelp[colorLut > 0 ? 2 + colorLut : Math.Max(0, colorGrade.SelectedIndex)],
                    () => colorGrade.Enabled));
                // Letras e HUD: originais, suaves (xBR) ou HD (xBR + letras redesenhadas + menus em resolução cheia)
                rows.Add(TvCombined("Letras e HUD", new[] { "Originais", "Suaves", "HD" },
                    () => hdTextures.Checked ? 2 : smoothHud.Checked ? 1 : 0,
                    i => { smoothHud.Checked = i >= 1; hdTextures.Checked = i == 2; },
                    () => hdTextures.Checked ? "Letras redesenhadas em alta resolução (a partir de 4×), contornos suaves no HUD e menus em resolução cheia."
                        : smoothHud.Checked ? "Contornos arredondados nas letras, números, velocímetro e menus."
                        : "Pixels originais do PlayStation.",
                    () => smoothHud.Enabled));
                rows.Add(new TvRow {
                    Title = "Distância de desenho (GT2)",
                    Help = () => "Usa em corrida a distância dos replays no GT2 USA e PAL. Usa o interpretador e desativa as conquistas nesta sessão.",
                    Value = () => gt2DrawDistance ? "Ligado" : "Desligado",
                    Change = step => { gt2DrawDistance = step > 0; SaveTvPreferences(); },
                    Activate = () => { gt2DrawDistance = !gt2DrawDistance; SaveTvPreferences(); },
                    Toggle = true
                });
                rows.Add(new TvRow {
                    Title = "Corridas a 60 fps", Toggle = true,
                    Help = () => HasOnlyEuropeanDiscs()
                        ? "Disponível apenas nos discos americanos (USA/NTSC). Nos discos europeus (PAL) as corridas rodam no ritmo original de 50 Hz."
                        : "Somente discos americanos. Dobra os quadros das corridas e volta a 30 FPS se o computador não acompanhar.",
                    Value = () => HasOnlyEuropeanDiscs() ? "Somente EUA" : (races60.Checked ? "Ligado" : "Desligado"),
                    Enabled = () => races60.Enabled && !HasOnlyEuropeanDiscs(),
                    Change = step => races60.Checked = step > 0,
                    Activate = () => races60.Checked = !races60.Checked
                });
                rows.Add(TvToggle("Cor de 24 bits", trueColor, "Degradês lisos no céu e nas sombras, sem a trama de pontos do PlayStation."));
                // Geometria: PGXP e a perspectiva correta (que depende dele) numa escolha só
                rows.Add(TvCombined("Geometria", new[] { "Original", "Estável (PGXP)", "Estável + perspectiva" },
                    () => !pgxp.Checked ? 0 : perspectiveTextures.Checked ? 2 : 1,
                    i => { pgxp.Checked = i >= 1; perspectiveTextures.Checked = i == 2; },
                    () => !pgxp.Checked ? "Polígonos como no PlayStation, com o tremor original."
                        : perspectiveTextures.Checked ? "Polígonos firmes, e placas, faixas e asfalto sem distorção nas curvas."
                        : "Os polígonos param de tremer.",
                    () => pgxp.Enabled));
                rows.Add(new TvRow {
                    Title = "Anti-serrilhado",
                    Help = () => !gpuAntiAliasing.Checked ? "Bordas dos carros e da pista sem suavização."
                        : aaMode == 1 ? "SMAA: suaviza só as bordas e mantém letras e texturas nítidas."
                        : "FXAA: suaviza tudo de uma vez; mais leve, mas borra um pouco a imagem.",
                    Value = () => AaNames[!gpuAntiAliasing.Checked ? 0 : aaMode == 1 ? 2 : 1],
                    Options = () => AaNames,
                    Enabled = () => gpuAntiAliasing.Enabled,
                    Change = step => {
                        int at = !gpuAntiAliasing.Checked ? 0 : aaMode == 1 ? 2 : 1;
                        int next = Math.Max(0, Math.Min(2, at + step));
                        if (next == at) return;
                        if (next > 0) { aaMode = next == 2 ? 1 : 0; SaveTvPreferences(); }
                        gpuAntiAliasing.Checked = next > 0;
                    },
                    Activate = () => {
                        int at = !gpuAntiAliasing.Checked ? 0 : aaMode == 1 ? 2 : 1;
                        int next = (at + 1) % 3;
                        if (next > 0) { aaMode = next == 2 ? 1 : 0; SaveTvPreferences(); }
                        gpuAntiAliasing.Checked = next > 0;
                    }
                });
                rows.Add(new TvRow {
                    Title = "Brilho das luzes",
                    Help = () => "Halo suave em faróis, lanternas, sol e reflexos. Bonito à noite e no pôr do sol.",
                    Value = () => BloomNames[bloomLevel],
                    Options = () => BloomNames,
                    Enabled = () => UseModernRuntime,
                    Change = step => { int next = Math.Max(0, Math.Min(2, bloomLevel + step)); if (next != bloomLevel) { bloomLevel = next; SaveTvPreferences(); } },
                    Activate = () => { bloomLevel = (bloomLevel + 1) % 3; SaveTvPreferences(); }
                });
                rows.Add(TvToggle("Menos cintilação ao longe", textureLod, "Asfalto, cercas e placas distantes param de tremer em movimento."));
                rows.Add(TvToggle("Altura em escala inteira", integerScaling, "Só com pixels originais ou CRT. FSR e CAS usam a tela inteira."));
                break;
            }
            case 1:
                rows.Add(TvGroup("Janela e monitor"));
                rows.Add(TvToggle("Jogar em tela cheia", fullscreenAtStartup, "Esc volta à janela; Select + Start abre o menu da sessão."));
                rows.Add(TvChoice("Monitor do launcher", monitorChoice, () => "Onde o launcher abre ao iniciar."));
                rows.Add(TvGroup("Durante o jogo"));
                rows.Add(TvCombined("Painel ao jogar", new[] { "Desligado", "À direita", "À esquerda" },
                    () => !showOverlayAtStartup.Checked ? 0 : 1 + Math.Max(0, panelPosition.SelectedIndex),
                    i => { if (i > 0) panelPosition.SelectedIndex = i - 1; showOverlayAtStartup.Checked = i > 0; },
                    () => "Painel lateral com as opções rápidas durante o jogo, e o lado em que ele aparece.",
                    () => showOverlayAtStartup.Enabled));
                rows.Add(new TvRow {
                    Title = "Velocímetro em km/h", Toggle = true,
                    Help = () => HasOnlyEuropeanDiscs()
                        ? "Os discos europeus (PAL) já usam km/h nativamente. Esta opção serve apenas para os discos americanos (USA/NTSC)."
                        : "Troca mph por km/h no painel do carro (no GT2 também peso em kg e distâncias em metros).",
                    Value = () => HasOnlyEuropeanDiscs() ? "PAL já usa km/h" : (metricSpeedometer.Checked ? "Ligado" : "Desligado"),
                    Enabled = () => metricSpeedometer.Enabled && !HasOnlyEuropeanDiscs(),
                    Change = step => metricSpeedometer.Checked = step > 0,
                    Activate = () => metricSpeedometer.Checked = !metricSpeedometer.Checked
                });
                rows.Add(TvCombined("Contador de FPS",
                    new[] { "Desligado" }.Concat(fpsPosition.Items.Cast<object>().Select(item => fpsPosition.GetItemText(item))).ToArray(),
                    () => !showFps.Checked ? 0 : 1 + Math.Max(0, fpsPosition.SelectedIndex),
                    i => { if (i > 0) fpsPosition.SelectedIndex = i - 1; showFps.Checked = i > 0; },
                    () => "Conta os quadros apresentados pelo jogo, no canto escolhido.",
                    () => showFps.Enabled));
                rows.Add(TvGroup("Som e vídeos"));
                rows.Add(new TvRow {
                    Title = "Volume inicial", Help = () => "Volume do jogo ao abrir. Durante o jogo ele muda no painel.",
                    Value = () => defaultVolume.Value + "%", Level = () => defaultVolume.Value, Options = () => new[] { "100%" },
                    Change = step => defaultVolume.Value = Math.Max(0, Math.Min(100, defaultVolume.Value + step * 5)),
                    Activate = () => defaultVolume.Value = defaultVolume.Value >= 100 ? 0 : Math.Min(100, defaultVolume.Value + 10)
                });
                rows.Add(TvCombined("Vídeos (FMV)",
                    new[] { "Suaves · sempre 4:3", "Suaves · na proporção do jogo", "Pixels originais · sempre 4:3", "Pixels originais · na proporção do jogo" },
                    () => Math.Max(0, movieFilter.SelectedIndex) * 2 + (movieFourThree.Checked ? 0 : 1),
                    i => { movieFilter.SelectedIndex = i / 2; movieFourThree.Checked = i % 2 == 0; },
                    () => "Suaves passa os vídeos pelo mesmo filtro do jogo. Em 4:3 eles não esticam junto com a imagem em 16:9.",
                    () => movieFilter.Enabled));
                rows.Add(TvGroup("Imagem e interface"));
                rows.Add(TvToggle("Recortar bordas", cropEdges, "Corta 2,5% de cada lado, como as TVs de tubo faziam."));
                rows.Add(new TvRow {
                    Title = "Nitidez em telas com escala", Toggle = true,
                    Help = () => "Usa os pixels reais do monitor com o Windows em 125% ou 150%. Vale ao abrir o launcher de novo.",
                    Value = () => dpiPreference ? "Ligado" : "Desligado",
                    Change = step => { dpiPreference = step > 0; SaveTvPreferences(); },
                    Activate = () => { dpiPreference = !dpiPreference; SaveTvPreferences(); }
                });
                rows.Add(new TvRow {
                    Title = "Tamanho da interface",
                    Help = () => "O launcher já se ajusta ao tamanho da tela; aqui você aumenta ou diminui as letras.",
                    Value = () => UiSizeNames[uiSize], Options = () => UiSizeNames,
                    Change = step => {
                        int next = uiSize + step;
                        if (next < 0 || next >= UiSizeNames.Length) return;
                        uiSize = next;
                        SaveTvPreferences();
                    },
                    Activate = () => { uiSize = (uiSize + 1) % UiSizeNames.Length; SaveTvPreferences(); }
                });
                break;
            case 2:
                rows.Add(TvGroup("Jogadores"));
                rows.Add(TvInfo("Jogador 1", () => TvPlayer(0), null));
                rows.Add(TvInfo("Jogador 2", () => TvPlayer(1), null));
                rows.Add(TvToggle("Ativar controle 2", enablePlayerTwo, "Desligue se um segundo controle atrapalhar o primeiro."));
                rows.Add(TvAction("Procurar controles", "Atualizar", async () => { await ListDevices(); tv.Invalidate(); },
                    "Use depois de ligar ou trocar um controle.", null));
                rows.Add(TvGroup("Atalhos"));
                rows.Add(TvInfo("Menu da sessão no jogo", () => "Select + Start", "Também abre com Esc no teclado."));
                rows.Add(TvInfo("Tela cheia", () => "F11", null));
                rows.Add(TvInfo("Salvar / carregar estado", () => "F5 / F6", null));
                rows.Add(TvInfo("Teclado no jogo", () => "Setas · Enter · C · V", "Direção, Start, confirmar e voltar."));
                break;
            case 3:
                rows.Add(TvGroup("Moldura do jogo"));
                rows.Add(new TvRow {
                    Title = "Moldura lateral",
                    Help = () => "Aparece em tela cheia em 4:3 e 16:9. Em 16:9, a imagem diminui para abrir espaço nas laterais.",
                    Value = () => TvBezelName(TvBezelKey(game)),
                    Options = () => TvBezelChoices(game).Select(TvBezelName),
                    Change = step => TvStepBezel(game, step, false),
                    Activate = () => TvStepBezel(game, 1, true)
                });
                if (game == 1)
                    rows.Add(TvAction("Moldura em PNG", "Importar", () => { ImportBezels(); tv.Rebuild(false); },
                        "Acrescenta imagens suas à lista de molduras.", null));
                break;
            case 4:
                rows.Add(TvGroup("Cartões compartilhados"));
                for (int slot = 1; slot <= 2; slot++)
                {
                    int card = slot;
                    string path = MemoryCardPath(card);
                    string[] actions = { "Exportar", "Importar", "Formatar" };
                    Func<int> selected = () => File.Exists(path) ? tvMemoryAction[card - 1] : 1;
                    rows.Add(new TvRow {
                        Title = Translate("Cartão") + " " + card,
                        Help = () => DescribeMemoryCard(path) + " · " + Translate("Compartilhado entre GT1 e GT2. Use ← → para escolher a ação."),
                        Value = () => actions[selected()],
                        Options = () => actions,
                        Enabled = () => !busy,
                        Change = step => {
                            if (File.Exists(path))
                                tvMemoryAction[card - 1] = (selected() + step + actions.Length) % actions.Length;
                        },
                        Activate = () => {
                            switch (selected())
                            {
                                case 0: ExportMemoryCard(card); break;
                                case 1: ImportMemoryCard(card); break;
                                case 2: FormatMemoryCard(card); break;
                            }
                            tv.Rebuild(false);
                        }
                    });
                }
                // pasta dos cartões: ◀ ▶ escolhe entre outra pasta e voltar para data; A / Enter executa
                rows.Add(new TvRow {
                    Title = "Pasta dos cartões",
                    Help = () => tvFolderReset && memcardFolder != ""
                        ? String.Format(Translate("Volta a usar só data/memory_card. A pasta {0} não é apagada; o launcher só para de sincronizar com ela."), memcardFolder)
                        : memcardFolder == "" ? "Os cartões ficam em data/memory_card. Escolha uma pasta (nuvem, emulador) para sincronizar."
                        : memcardFolder + " · " + Translate("sincroniza ao iniciar e fechar o jogo. Enter escolhe outra pasta."),
                    Value = () => tvFolderReset && memcardFolder != "" ? "Voltar para data/memory_card"
                        : memcardFolder == "" ? "data/memory_card (padrão)" : Path.GetFileName(memcardFolder.TrimEnd('\\', '/')),
                    Enabled = () => !busy,
                    Change = step => { if (memcardFolder != "") tvFolderReset = step > 0; },
                    Activate = () => {
                        if (tvFolderReset && memcardFolder != "")
                        {
                            memcardFolder = "";
                            for (int index = 0; index < memcardSynced.Length; index++) memcardSynced[index] = "";
                            SaveTvPreferences();
                            status.Text = Translate("Os cartões voltaram a ficar só em data.");
                        }
                        else ChooseMemoryCardFolder();
                        tvFolderReset = false;
                        tv.Rebuild(false);
                    }
                });
                rows.Add(TvAction("Abrir pasta dos Memory Cards", "Abrir", () => {
                    Directory.CreateDirectory(MemoryCardFolder);
                    OpenLocalItem(MemoryCardFolder);
                }, "Pasta dos cartões compartilhados pelos três discos.", null));
                rows.Add(TvGroup("Estados rápidos"));
                rows.Add(TvInfo("Estados salvos", () => savedStatePaths.Count == 0 ? "Nenhum" : savedStatePaths.Count + " " + Translate("salvos"),
                    "Valem só para esta versão do jogo e não vão para outros aparelhos. O progresso fica no Memory Card."));
                for (int i = 0; i < savedStatePaths.Count; i++)
                {
                    string state = savedStatePaths[i];
                    rows.Add(new TvRow {
                        Title = Translate("Estado") + " " + Path.GetFileNameWithoutExtension(state).Replace("slot", "").TrimStart('0').PadLeft(1, '0'),
                        Value = () => File.Exists(state) ? File.GetLastWriteTime(state).ToString("dd/MM HH:mm") : "",
                        StatePath = state,
                        Activate = () => { }
                    });
                }
                break;
            case 5:
                rows.Add(TvGroup("Conta e conquistas"));
                AddAchievementRows(rows, game);
                break;
            default:
                rows.Add(TvCombined("Idioma do launcher", LanguageNames, () => uiLanguage, SetUiLanguage,
                    () => "Altera o idioma da interface. O idioma do jogo depende do disco.", () => true));
                rows.Add(new TvRow { Title = "Jogo", Regions = new[] { "Estados Unidos (NTSC)", "Europa (PAL)" }, Info = true });
                rows.Add(new TvRow { Title = "Gran Turismo 1", Regions = new[] { "SCUS-94194  ·  Rev 1", "SCES-00984" }, Info = true });
                rows.Add(new TvRow { Title = "Gran Turismo 2 — Arcade", Regions = new[] { "SCUS-94455  ·  v1.1", "SCES-02380" }, Info = true });
                rows.Add(new TvRow { Title = "Gran Turismo 2 — Simulação", Regions = new[] { "SCUS-94488  ·  v1.2", "SCES-12380" }, Info = true });
                rows.Add(TvInfo("Execução no Windows", () => "",
                    "GT1: híbrido nos EUA e interpretador no PAL. GT2 Arcade e Simulação: interpretador do GT Recomp em NTSC e PAL."));
                rows.Add(TvGroup("Arquivos e diagnóstico"));
                rows.Add(TvAction("Pasta do jogo", "Abrir", () => OpenLocalItem(GameFolder), "Imagens de disco dos dois jogos.", null));
                rows.Add(TvAction("Log global", "Abrir", OpenGlobalGameLog,
                    "Registros das sessões dos discos americanos e europeus.", null));
                break;
        }
        return rows;
    }

    void OpenGlobalGameLog()
    {
        string[] names = { "Gran Turismo 1", "Gran Turismo 2 — Arcade", "Gran Turismo 2 — Simulação" };
        string[] folders = { Gt1DataFolder, Path.Combine(DataFolder, "gt2", "arcade"),
            Path.Combine(DataFolder, "gt2", "simulation") };
        var report = new StringBuilder();
        for (int i = 0; i < names.Length; i++)
        foreach (string region in new[] { "USA", "PAL" })
        {
            report.AppendLine("=== " + names[i] + " / " + region + " ===");
            string folder = region == "PAL" ? Path.Combine(folders[i], "pal") : folders[i];
            string log = Path.Combine(folder, "gt.log");
            try
            {
                using (var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream))
                    report.AppendLine(reader.ReadToEnd());
            }
            catch (FileNotFoundException) { report.AppendLine("Nenhuma sessão registrada."); }
            catch (DirectoryNotFoundException) { report.AppendLine("Nenhuma sessão registrada."); }
            catch (IOException ex) { report.AppendLine(ex.Message); }
            catch (UnauthorizedAccessException ex) { report.AppendLine(ex.Message); }
            report.AppendLine();
        }
        try
        {
            Directory.CreateDirectory(LauncherDataFolder);
            string path = Path.Combine(LauncherDataFolder, "game-log.txt");
            File.WriteAllText(path, report.ToString(), Encoding.UTF8);
            OpenLocalItem(path);
        }
        catch (IOException ex) { status.Text = ex.Message; }
        catch (UnauthorizedAccessException ex) { status.Text = ex.Message; }
    }

    string TvPlayer(int index)
    {
        string[] lines = devices.Text.Split('\n');
        if (lines.Length >= 2 && lines[0].StartsWith("Jogador 1 · "))
            return lines[index].Substring(lines[index].IndexOf("· ", StringComparison.Ordinal) + 2).Trim();
        return devices.Text.StartsWith("Procurando") ? "Procurando…" : "Não informado";
    }

    static string MemoryCardPath(int card) { return Path.Combine(MemoryCardFolder, "memcard" + card + ".mcd"); }

    // Conteúdo de um cartão: cada save com o código do jogo, título e os blocos que ocupa.
    sealed class CardSave
    {
        public string Code = "", Title = "";
        public readonly List<int> Blocks = new List<int>();
        public int Game
        {
            get
            {
                if (Code == "SCUS-94194" || Code == "SCES-00984") return 1;
                if (Code == "SCUS-94455" || Code == "SCUS-94488" || Code == "SCES-02380" || Code == "SCES-12380") return 2;
                return 0;
            }
        }
    }

    readonly Dictionary<string, KeyValuePair<DateTime, List<CardSave>>> cardCache =
        new Dictionary<string, KeyValuePair<DateTime, List<CardSave>>>();

    List<CardSave> ReadCardSaves(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            DateTime stamp = File.GetLastWriteTimeUtc(path);
            KeyValuePair<DateTime, List<CardSave>> cached;
            if (cardCache.TryGetValue(path, out cached) && cached.Key == stamp) return cached.Value;
            byte[] data = ReadCardImage(path);
            List<CardSave> saves = data == null ? null : ParseCard(data);
            cardCache[path] = new KeyValuePair<DateTime, List<CardSave>>(stamp, saves);
            return saves;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    static List<CardSave> ParseCard(byte[] data)
    {
        var saves = new List<CardSave>();
        Encoding shiftJis = null;
        try { shiftJis = Encoding.GetEncoding(932); }
        catch (ArgumentException) { }
        catch (NotSupportedException) { }
        for (int block = 1; block < 16; block++)
        {
            int entry = block * 128;
            if (data[entry] != 0x51) continue;  // primeiro bloco de um save
            var save = new CardSave();
            int end = entry + 10;
            while (end < entry + 30 && data[end] != 0) end++;
            string name = Encoding.ASCII.GetString(data, entry + 10, end - entry - 10);
            save.Code = name.Length >= 12 ? name.Substring(2, 10) : name;
            // título do save (Shift-JIS, em geral letras de largura dupla) no cabeçalho do primeiro bloco
            int header = block * 8192;
            if (data[header] == (byte)'S' && data[header + 1] == (byte)'C')
            {
                int length = 0;
                while (length < 64 && data[header + 4 + length] != 0) length++;
                string title = shiftJis != null ? shiftJis.GetString(data, header + 4, length)
                    : new string(Encoding.ASCII.GetString(data, header + 4, length).Where(c => c >= ' ' && c < 127).ToArray());
                save.Title = new string(title.Normalize(NormalizationForm.FormKC).Where(c => !Char.IsControl(c)).ToArray()).Trim();
            }
            // blocos encadeados: cada entrada aponta para o próximo (0xFFFF termina)
            for (int at = block, guard = 0; at >= 1 && at < 16 && guard < 15; guard++)
            {
                save.Blocks.Add(at);
                int next = data[at * 128 + 8] | (data[at * 128 + 9] << 8);
                if (next == 0xFFFF || (data[at * 128] & 0xF0) != 0x50) break;
                at = next + 1;
            }
            saves.Add(save);
        }
        return saves;
    }

    static string SaveName(CardSave save)
    {
        if (save.Game == 1) return "Gran Turismo";
        if (save.Game == 2) return "Gran Turismo 2";
        return save.Title != "" ? save.Title : save.Code;
    }

    // Lê um cartão em qualquer formato comum de PS1 e devolve a imagem crua de 128 KB (ou null).
    static byte[] ReadCardImage(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        int offset = -1;
        if (data.Length == 131072) offset = 0;
        else if (data.Length == 131072 + 3904 && Encoding.ASCII.GetString(data, 0, 11) == "123-456-STD") offset = 3904;  // DexDrive .gme
        else if (data.Length == 131072 + 64 && Encoding.ASCII.GetString(data, 0, 4) == "VgsM") offset = 64;               // VGS .vgs/.mem
        if (offset < 0 || data[offset] != (byte)'M' || data[offset + 1] != (byte)'C') return null;
        for (int block = 1; block <= 15; block++)
        {
            int flag = data[offset + block * 128];
            if (!(flag >= 0x51 && flag <= 0x53) && !(flag >= 0xA0 && flag <= 0xA3)) return null;
        }
        var card = new byte[131072];
        Buffer.BlockCopy(data, offset, card, 0, card.Length);
        return card;
    }

    static void WriteAtomic(string path, byte[] data, bool keepBackup = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(data, 0, data.Length);
                output.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, keepBackup ? path + ".antes-substituir.bak" : null);
            else File.Move(temp, path);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static string Fingerprint(byte[] data)
    {
        if (data == null) return "";
        using (var sha = SHA1.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
    }

    void ExportMemoryCard(int card)
    {
        string path = MemoryCardPath(card);
        if (!File.Exists(path)) return;
        using (var dialog = new SaveFileDialog())
        {
            dialog.Filter = "DuckStation e MemCard PRO (*.mcd)|*.mcd|ePSXe e PCSX (*.mcr)|*.mcr|RetroArch (*.srm)|*.srm";
            dialog.FileName = "Gran Turismo - cartao " + card;
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                byte[] data = ReadCardImage(path);
                if (data == null) throw new IOException(String.Format(Translate("O cartão {0} está danificado."), card));
                File.WriteAllBytes(dialog.FileName, data);
                status.Text = String.Format(Translate("Cartão {0} exportado: {1}."), card, Path.GetFileName(dialog.FileName));
            }
            catch (IOException ex) { status.Text = ex.Message; }
            catch (UnauthorizedAccessException ex) { status.Text = ex.Message; }
        }
    }

    void FormatMemoryCard(int card)
    {
        if (busy) return;
        if (memcardFolder != "")
        {
            MessageBox.Show(this, Translate("Em Pasta dos cartões, volte para a pasta padrão antes de formatar. A cópia externa será preservada."),
                Translate("Memory Card"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        string path = MemoryCardPath(card);
        if (!File.Exists(path)) return;
        string cardName = Path.GetFileName(path);
        if (File.Exists(Path.Combine(Gt1DataFolder, cardName)) ||
            File.Exists(Path.Combine(Gt1DataFolder, "pal", cardName)) ||
            File.Exists(Path.Combine(DataFolder, "gt2", "arcade", cardName)) ||
            File.Exists(Path.Combine(DataFolder, "gt2", "arcade", "pal", cardName)) ||
            File.Exists(Path.Combine(DataFolder, "gt2", "simulation", cardName)) ||
            File.Exists(Path.Combine(DataFolder, "gt2", "simulation", "pal", cardName)))
        {
            MessageBox.Show(this, Translate("Abra e feche o jogo da sessão anterior para recuperar a cópia temporária antes de formatar."),
                Translate("Memory Card"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (MessageBox.Show(this, String.Format(Translate("Formatar o cartão {0}? Todos os saves do GT1 e do GT2 neste cartão serão removidos. Uma cópia do cartão anterior ficará na pasta dos cartões."), card),
                Translate("Formatar Memory Card"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        try
        {
            File.Copy(path, path + ".antes-formatar-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff") + ".bak");
            WriteAtomic(path, CreateBlankMemoryCard());
            status.Text = String.Format(Translate("Cartão {0} formatado."), card);
        }
        catch (IOException ex) { MessageBox.Show(this, ex.Message, "Memory Card"); }
        catch (UnauthorizedAccessException ex) { MessageBox.Show(this, ex.Message, "Memory Card"); }
    }

    static byte[] CreateBlankMemoryCard()
    {
        var card = new byte[128 * 1024];
        card[0] = (byte)'M';
        card[1] = (byte)'C';
        card[127] = (byte)(card[0] ^ card[1]);
        for (int frame = 1; frame < 36; frame++)
        {
            int offset = frame * 128;
            card[offset] = frame < 16 ? (byte)0xA0 : (byte)0xFF;
            if (frame >= 16)
                card[offset + 1] = card[offset + 2] = card[offset + 3] = 0xFF;
            card[offset + 8] = card[offset + 9] = 0xFF;
            byte checksum = 0;
            for (int i = 0; i < 127; i++) checksum ^= card[offset + i];
            card[offset + 127] = checksum;
        }
        Buffer.BlockCopy(card, 0, card, 63 * 128, 128);
        return card;
    }

    void ImportMemoryCard(int card)
    {
        if (busy) return;
        using (var dialog = new OpenFileDialog())
        {
            dialog.Filter = "Memory Card de PlayStation|*.mcd;*.mcr;*.srm;*.mc;*.mem;*.vgs;*.gme;*.bin|Todos os arquivos|*.*";
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                byte[] data = ReadCardImage(dialog.FileName);
                if (data == null)
                {
                    MessageBox.Show(this, Translate("Este arquivo não é um Memory Card de PS1 (128 KB)."), Translate("Memory Card"),
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                var saves = ParseCard(data);
                string list = saves.Count == 0 ? Translate("cartão vazio") : String.Join(", ", saves.Select(SaveName).Distinct().ToArray());
                string path = MemoryCardPath(card);
                string backup = Path.Combine(MemoryCardFolder, "memcard" + card + ".antes-importar-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".mcd");
                if (MessageBox.Show(this, String.Format(Translate("Substituir o cartão {0} pelo arquivo escolhido ({1})?"), card, list) + "\n\n" +
                        (File.Exists(path) ? String.Format(Translate("O cartão atual fica guardado em data como {0}."), Path.GetFileName(backup)) : ""),
                        Translate("Memory Card"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                if (File.Exists(path)) File.Copy(path, backup, false);
                WriteAtomic(path, data);
                if (!SyncMemoryCards(false)) return;
                status.Text = String.Format(Translate("Cartão {0} importado."), card);
            }
            catch (IOException ex) { status.Text = ex.Message; }
            catch (UnauthorizedAccessException ex) { status.Text = ex.Message; }
        }
    }

    void ChooseMemoryCardFolder()
    {
        using (var dialog = new FolderBrowserDialog())
        {
            dialog.Description = "Pasta onde os Memory Cards ficam sincronizados (por exemplo, OneDrive ou a pasta de cartões de um emulador)";
            if (memcardFolder != "" && Directory.Exists(memcardFolder)) dialog.SelectedPath = memcardFolder;
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            string chosen = dialog.SelectedPath;
            if (String.Equals(Path.GetFullPath(chosen).TrimEnd('\\', '/'), Path.GetFullPath(MemoryCardFolder).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                memcardFolder = "";
            }
            else memcardFolder = chosen;
            for (int index = 0; index < memcardSynced.Length; index++) memcardSynced[index] = "";
            SaveTvPreferences();
            if (SyncMemoryCards(true)) status.Text = memcardFolder == "" ? "Os cartões ficam só em data/memory_card." : "Cartões sincronizados com " + memcardFolder + ".";
        }
    }

    // Antes de jogar traz o que mudou na pasta escolhida; depois de jogar leva o progresso para lá.
    // Se o mesmo cartão mudou nos dois lugares, pergunta qual manter (o outro vira backup).
    // Devolve false quando a pessoa cancela a abertura do jogo.
    // O motor do GT2 roda na pasta de cada disco (data\gt2\arcade ou simulation) e lê os cartões
    // de lá: antes de abrir, recebe os cartões globais; ao fechar, o que o jogo gravou volta para eles.
    // Assim o save do Arcade, da Simulação e do GT1 ficam nos mesmos cartões 1 e 2.
    // Ao lado de cada cópia fica a "assinatura" do que o launcher entregou ao GT2 (.entregue). Se o
    // launcher fechou sem trazer o save de volta (queda de energia, travamento), a cópia do GT2 não
    // bate mais com essa assinatura: o progresso dela é trazido primeiro, e nada é sobrescrito sem
    // backup. Se os dois lados mudaram, a pessoa escolhe qual usar e o outro fica guardado.
    bool ShareSessionCards(string folder, bool beforeGame, out bool pendingConflict)
    {
        pendingConflict = false;
        try
        {
            Directory.CreateDirectory(folder);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            for (int card = 1; card <= 2; card++)
            {
                string global = MemoryCardPath(card), copy = Path.Combine(folder, "memcard" + card + ".mcd");
                string handedFile = copy + ".entregue";
                bool hasHandoff = File.Exists(handedFile);
                string handed = hasHandoff ? File.ReadAllText(handedFile).Trim() : "";
                byte[] shared = File.Exists(global) ? ReadCardImage(global) : null;
                byte[] own = File.Exists(copy) ? ReadCardImage(copy) : null;
                if ((File.Exists(global) && shared == null) || (File.Exists(copy) && own == null))
                    throw new IOException("Cartão " + card + " inválido. Os arquivos foram preservados.");
                string mine = Fingerprint(own), theirs = Fingerprint(shared);
                if (beforeGame)
                {
                    if (own != null && mine != theirs)
                    {
                        // (sem assinatura é a primeira vez: o cartão global vale e a cópia antiga do GT2 vira backup)
                        bool sessionChanged = hasHandoff && mine != handed;
                        bool globalChanged = hasHandoff && theirs != handed;
                        if (shared == null || (sessionChanged && !globalChanged))
                        {
                            // progresso do GT2 que não tinha voltado: passa a ser o cartão global
                            if (shared != null) File.Copy(global, global + ".antes-gt2-" + stamp + ".bak", true);
                            WriteAtomic(global, own);
                            shared = own;
                            theirs = mine;
                        }
                        else if (sessionChanged && globalChanged)
                        {
                            var answer = MessageBox.Show(this,
                                "O cartão " + card + " foi alterado na sessão (" + folder + ") e também no cartão global.\n\n" +
                                "Sim: usar o da sessão (alterado em " + File.GetLastWriteTime(copy).ToString("dd/MM HH:mm") + ")\n" +
                                "Não: usar o global (alterado em " + File.GetLastWriteTime(global).ToString("dd/MM HH:mm") + ")\n\n" +
                                "O que não for escolhido fica guardado como backup.",
                                "Memory Card", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                            if (answer == DialogResult.Cancel) return false;
                            if (answer == DialogResult.Yes)
                            {
                                File.Copy(global, global + ".antes-gt2-" + stamp + ".bak", true);
                                WriteAtomic(global, own);
                                shared = own;
                                theirs = mine;
                            }
                            else File.Copy(copy, copy + ".antes-compartilhar-" + stamp + ".bak", true);
                        }
                        else if (!File.Exists(copy + ".antes-compartilhar.bak"))
                            File.Copy(copy, copy + ".antes-compartilhar.bak");  // primeira vez: o save antigo só do GT2
                    }
                    if (shared != null && mine != theirs) WriteAtomic(copy, shared);
                    File.WriteAllText(handedFile, theirs);
                }
                else
                {
                    if (own == null) continue;
                    if (mine != theirs)
                    {
                        if (shared != null && (!hasHandoff || theirs != handed))
                        {
                            if (!hasHandoff || mine != handed)
                            {
                                if (!hasHandoff) File.WriteAllText(handedFile, "");
                                pendingConflict = true;
                                continue;
                            }
                        }
                        else WriteAtomic(global, own);
                    }
                    File.Delete(copy);
                    File.Delete(handedFile);
                }
            }
            return !pendingConflict;
        }
        catch (IOException e) { return CardShareFailed(e.Message); }
        catch (UnauthorizedAccessException e) { return CardShareFailed(e.Message); }
    }

    bool CardShareFailed(string reason)
    {
        status.Text = "Não foi possível compartilhar os Memory Cards com a sessão do jogo: " + reason;
        MessageBox.Show(this, status.Text, "Memory Card");
        return false;
    }

    bool SyncMemoryCards(bool beforeGame)
    {
        if (memcardFolder == "") return true;
        if (!Directory.Exists(memcardFolder))
        {
            status.Text = "A pasta dos cartões não foi encontrada: " + memcardFolder + ". Escolha uma pasta disponível ou use a pasta padrão.";
            MessageBox.Show(this, status.Text, "Memory Card");
            return false;
        }
        try
        {
            string externalFolder = memcardFolder;
            Directory.CreateDirectory(externalFolder);
            for (int card = 1; card <= 2; card++)
            {
                string local = MemoryCardPath(card), remote = Path.Combine(externalFolder, "memcard" + card + ".mcd");
                byte[] mine = File.Exists(local) ? ReadCardImage(local) : null;
                byte[] theirs = File.Exists(remote) ? ReadCardImage(remote) : null;
                if ((File.Exists(remote) && theirs == null) || (File.Exists(local) && mine == null))
                    throw new IOException("Cartão " + card + " inválido. Os arquivos foram preservados.");
                if (mine == null && File.Exists(local + ".bak"))
                {
                    mine = ReadCardImage(local + ".bak");
                    if (mine == null) throw new IOException("Backup do cartão inválido.");
                    WriteAtomic(local, mine);
                }
                string a = Fingerprint(mine), b = Fingerprint(theirs), last = memcardSynced[card - 1];
                if (a == b) { memcardSynced[card - 1] = a; continue; }
                bool push, conflict = false;
                if (theirs == null) push = true;
                else if (mine == null) push = false;
                else if (last != "" && b == last) push = true;        // só o launcher mudou
                else if (last != "" && a == last) push = false;       // só a pasta mudou (emulador, nuvem)
                else
                {
                    var answer = MessageBox.Show(this,
                        "O cartão " + card + " está diferente no launcher e na pasta " + memcardFolder + ".\n\n" +
                        "Sim: usar o da pasta (alterado em " + File.GetLastWriteTime(remote).ToString("dd/MM HH:mm") + ")\n" +
                        "Não: manter o do launcher (alterado em " + File.GetLastWriteTime(local).ToString("dd/MM HH:mm") + ")\n\n" +
                        "O que não for escolhido fica guardado como backup.",
                        "Memory Card", beforeGame ? MessageBoxButtons.YesNoCancel : MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (answer == DialogResult.Cancel) return false;
                    push = answer == DialogResult.No;
                    conflict = true;
                }
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                if (push)
                {
                    // backup só quando o outro lado tinha algo que ainda não estava aqui
                    if (theirs != null && conflict) File.Copy(remote, Path.Combine(externalFolder, "memcard" + card + ".antes-sincronizar-" + stamp + ".bak"), true);
                    WriteAtomic(remote, mine);
                    memcardSynced[card - 1] = a;
                }
                else
                {
                    if (mine != null && conflict) File.Copy(local, Path.Combine(MemoryCardFolder, "memcard" + card + ".antes-sincronizar-" + stamp + ".bak"), true);
                    WriteAtomic(local, theirs);
                    memcardSynced[card - 1] = b;
                }
            }
            SaveTvPreferences();
            return true;
        }
        catch (IOException ex) { status.Text = "Não foi possível sincronizar os cartões: " + ex.Message; }
        catch (UnauthorizedAccessException ex) { status.Text = "Sem permissão para sincronizar os cartões: " + ex.Message; }
        MessageBox.Show(this, status.Text, "Memory Card");
        return false;
    }

    // Memory Card cru de 128 KB: o diretório ocupa o primeiro bloco; cada uma das 15 entradas
    // seguintes começa com 0x51/0x52/0x53 quando o bloco está em uso.
    static int UsedMemoryBlocks(string path)
    {
        try
        {
            if (!File.Exists(path)) return -1;
            var data = new byte[128 * 16];
            using (var file = File.OpenRead(path))
                if (file.Read(data, 0, data.Length) < data.Length || data[0] != (byte)'M' || data[1] != (byte)'C') return -1;
            int used = 0;
            for (int i = 1; i < 16; i++)
                if ((data[i * 128] & 0xF0) == 0x50) used++;
            return used;
        }
        catch (IOException) { return -1; }
        catch (UnauthorizedAccessException) { return -1; }
    }

    string DescribeMemoryCard(string path)
    {
        if (!File.Exists(path)) return "Criado ao jogar pela primeira vez.";
        var saves = ReadCardSaves(path);
        if (saves == null) return "Arquivo danificado: o jogo usa o backup automático.";
        int used = saves.Sum(save => save.Blocks.Count);
        string content = saves.Count == 0 ? "vazio" : String.Join(" · ", saves.Select(save =>
            SaveName(save) + " (" + save.Blocks.Count + (save.Blocks.Count == 1 ? " bloco)" : " blocos)")).ToArray());
        return content + " · " + used + " de 15 blocos · salvo em " + File.GetLastWriteTime(path).ToString("dd/MM HH:mm");
    }

    // ---- molduras por jogo -----------------------------------------------------------------
    string TvBezelKey(int game)
    {
        if (game == 2) return gt2Bezel;
        int index = bezelChoice.SelectedIndex;
        if (index <= 0) return "";
        if (index < FirstImportedBezel) return BuiltInBezelKeys[index - 1];
        int file = index - FirstImportedBezel;
        return file < bezelFiles.Count ? Path.GetFileName(bezelFiles[file]) : "";
    }

    List<string> TvBezelChoices(int game)
    {
        var keys = new List<string> { "" };
        keys.AddRange(BezelStyles.Select(style => game == 2 ? style + "-gt2" : style));
        if (game == 1) keys.AddRange(bezelFiles.Select(Path.GetFileName));
        return keys;
    }

    static string TvBezelName(string key)
    {
        if (String.IsNullOrEmpty(key)) return "Sem moldura";
        bool second = key.EndsWith("-gt2");
        int style = Array.IndexOf(BezelStyles, second ? key.Substring(0, key.Length - 4) : key);
        if (style >= 0) return BezelStyleNames[style] + (second ? " · GT2" : "");
        return Path.GetFileNameWithoutExtension(key);
    }

    void TvSetBezel(int game, string key)
    {
        if (game == 2)
        {
            gt2Bezel = key;
            SaveTvPreferences();
        }
        else
        {
            SelectBezel(key == "" ? null : key);
            SavePreferences();
        }
        if (tv != null) tv.Invalidate();
    }

    void TvStepBezel(int game, int step, bool wrap)
    {
        var keys = TvBezelChoices(game);
        int at = keys.IndexOf(TvBezelKey(game));
        if (at < 0) at = 0;
        int next = at + step;
        if (wrap) next = (next + keys.Count) % keys.Count;
        if (next < 0 || next >= keys.Count) return;
        TvSetBezel(game, keys[next]);
    }

    // Moldura + cena de exemplo, desenhadas em 1920×1080 e reduzidas para o retângulo.
    void PaintTvBezel(Graphics g, Rectangle r, int game, string key)
    {
        var state = g.Save();
        g.SetClip(r);
        g.TranslateTransform(r.X, r.Y);
        g.ScaleTransform(r.Width / 1920f, r.Height / 1080f);
        g.FillRectangle(Brushes.Black, 0, 0, 1920, 1080);
        if (!String.IsNullOrEmpty(key))
        {
            bool second = key.EndsWith("-gt2");
            int style = Array.IndexOf(BezelStyles, second ? key.Substring(0, key.Length - 4) : key);
            if (style >= 0)
            {
                PaintBezel(g, new Rectangle(0, 0, 240, 1080), true, BezelStyles[style], second ? 2 : 1);
                PaintBezel(g, new Rectangle(1680, 0, 240, 1080), false, BezelStyles[style], second ? 2 : 1);
            }
            else if (game == 1 && bezelArtwork != null)
                g.DrawImage(bezelArtwork, 0, 0, 1920, 1080);
        }
        PaintSampleGame(g, new Rectangle(240, 0, 1440, 1080));
        g.Restore(state);
    }

    // ---- "Seu PC" --------------------------------------------------------------------------
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateDC(string driver, string device, string output, IntPtr mode);
    [DllImport("gdi32.dll")]
    static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")]
    static extern int GetDeviceCaps(IntPtr dc, int index);

    string[] tvMachine;
    string tvMachineScreen, tvGpu;

    // processador, placa de vídeo, resolução real com a taxa de atualização e escala do Windows
    string[] TvMachine()
    {
        var screen = Screen.FromControl(this);
        if (tvMachine != null && tvMachineScreen == screen.DeviceName) return tvMachine;
        int width = screen.Bounds.Width, height = screen.Bounds.Height, hz = 0, percent = 0;
        try
        {
            IntPtr dc = CreateDC(null, screen.DeviceName, null, IntPtr.Zero);
            if (dc != IntPtr.Zero)
            {
                try
                {
                    int logical = GetDeviceCaps(dc, 8);          // HORZRES (o que o launcher enxerga)
                    int realWidth = GetDeviceCaps(dc, 118);       // DESKTOPHORZRES
                    int realHeight = GetDeviceCaps(dc, 117);      // DESKTOPVERTRES
                    hz = GetDeviceCaps(dc, 116);                  // VREFRESH
                    if (realWidth > 0 && realHeight > 0) { width = realWidth; height = realHeight; }
                    if (logical > 0) percent = (int)Math.Round(width * 4.0 / logical) * 25;
                }
                finally { DeleteDC(dc); }
            }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        if (tvGpu == null)
        {
            string[] adapters = recommendedAdapters ?? (recommendedAdapters = AdapterNames());
            tvGpu = adapters.FirstOrDefault(IsDedicatedGpu) ?? adapters.FirstOrDefault() ?? "Não informada";
        }
        tvMachineScreen = screen.DeviceName;
        tvMachine = new[] {
            Environment.ProcessorCount + " threads",
            tvGpu,
            width + " × " + height + (hz > 1 ? " · " + hz + " Hz" : ""),
            percent > 0 ? percent + "%" : "100%"
        };
        return tvMachine;
    }

    // ---- a tela ----------------------------------------------------------------------------
    sealed class TvSettings : Control
    {
        static readonly Color Gt1 = Color.FromArgb(47, 140, 255), Gt2 = Color.FromArgb(229, 48, 58);
        // hierarquia: branco nos nomes, Soft na ajuda, Dim nas abas não escolhidas (contraste ≥ 4,5:1 no fundo)
        static readonly Color Ink = Color.FromArgb(9, 12, 18), Dim = Color.FromArgb(146, 157, 178), Soft = Color.FromArgb(176, 190, 210);
        readonly Launcher owner;
        int section, game = 1, focus = -1, hover = -1, hoverTab = -1;
        float scroll, s = 1, pad, rowH, gap;
        List<TvRow> rows = new List<TvRow>();
        string device = "Teclado e mouse";
        RectangleF listArea, sideArea, previewArea, playArea, backArea;
        readonly List<RectangleF> tabAreas = new List<RectangleF>();
        readonly List<RectangleF> rowAreas = new List<RectangleF>();
        readonly List<KeyValuePair<RectangleF, string>> thumbAreas = new List<KeyValuePair<RectangleF, string>>();
        readonly RectangleF[] gameAreas = new RectangleF[2];
        readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        readonly Dictionary<string, Bitmap> bezelCache = new Dictionary<string, Bitmap>();
        readonly Dictionary<string, Bitmap> stateCache = new Dictionary<string, Bitmap>();
        Bitmap backdrop;
        string backdropKey;
        public TvSettings(Launcher owner)
        {
            this.owner = owner;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Ink;
        }

        bool PerGame { get { return section == 3 || section == 5; } }
        // o jogo escolhido com LT/RT só vale em Moldura e Memory Card; nas seções globais vale o GT1
        int ShownGame { get { return PerGame ? game : 1; } }
        Color Accent { get { return ShownGame == 2 ? Gt2 : Gt1; } }

        // ---- login do RetroAchievements, desenhado como o resto do Modo TV ----------------------
        // Só os dois campos de texto são controles do Windows (para digitar, colar e esconder a senha);
        // linhas, botões, foco e textos são desenhados aqui com as mesmas medidas, cores e fontes da lista.
        sealed class LoginSurface : Control
        {
            public LoginSurface()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                    ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
                TabStop = true;
            }
            protected override bool IsInputKey(Keys keyData)
            {
                Keys key = keyData & Keys.KeyCode;
                return key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right || key == Keys.Enter ||
                    key == Keys.Escape || base.IsInputKey(keyData);
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, string lParam);
        const int EM_SETCUEBANNER = 0x1501;
        static readonly Color InputBack = Color.FromArgb(26, 32, 44);
        static readonly Color ErrorText = Color.FromArgb(255, 138, 138);

        LoginSurface loginEditor;
        TextBox loginUser, loginPassword;
        // 0 usuário, 1 senha, 2 mostrar senha, 3 entrar, 4 cancelar, 5 criar conta; 6 = olho dentro do campo da senha
        int loginFocus, loginHover = -1, loginGame = 1;
        bool loginBusy, loginError, loginShowPassword;
        string loginStatus = "";
        readonly RectangleF[] loginRows = new RectangleF[7];

        public void CloseLogin()
        {
            if (loginEditor == null) return;
            loginPassword.Clear();
            var previous = loginEditor;
            loginEditor = null;
            loginBusy = false;
            previous.Dispose();  // leva junto os dois campos
            if (Visible) Focus();
            Invalidate();
        }

        public void OpenLogin(int whichGame)
        {
            if (loginEditor != null) { LoginSelect(0); return; }
            loginGame = whichGame;
            loginFocus = 0;
            loginHover = -1;
            loginBusy = loginError = loginShowPassword = false;
            loginStatus = "";
            var surface = new LoginSurface { AccessibleName = Translate("Conectar ao RetroAchievements") };
            loginUser = new TextBox { AccessibleName = Translate("Usuário"), MaxLength = 100 };
            loginPassword = new TextBox { AccessibleName = Translate("Senha"), MaxLength = 256, UseSystemPasswordChar = true };
            foreach (var field in new[] { loginUser, loginPassword })
            {
                var box = field;
                box.BorderStyle = BorderStyle.None;
                box.BackColor = InputBack;
                box.ForeColor = Color.White;
                box.Font = F(16, FontStyle.Regular);
                surface.Controls.Add(box);
                box.HandleCreated += delegate {
                    try { SendMessage(box.Handle, EM_SETCUEBANNER, IntPtr.Zero, Translate(box == loginUser ? "Seu usuário" : "Sua senha")); }
                    catch (DllNotFoundException) { }
                    catch (EntryPointNotFoundException) { }
                };
                box.GotFocus += delegate { loginFocus = box == loginUser ? 0 : 1; if (loginEditor != null) loginEditor.Invalidate(); };
                box.LostFocus += delegate { if (loginEditor != null) loginEditor.Invalidate(); };
                box.TextChanged += delegate {
                    if (loginError) { loginError = false; loginStatus = ""; if (loginEditor != null) loginEditor.Invalidate(); }
                };
                box.KeyDown += delegate(object sender, KeyEventArgs e) {
                    int index = box == loginUser ? 0 : 1;
                    if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; CloseLogin(); }
                    else if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; LoginActivate(); }
                    else if (e.KeyCode == Keys.Up) { e.SuppressKeyPress = true; LoginSelect(index - 1); }
                    else if (e.KeyCode == Keys.Down) { e.SuppressKeyPress = true; LoginSelect(index + 1); }
                };
            }
            surface.Paint += delegate(object sender, PaintEventArgs e) {
                var g = e.Graphics;
                var state = g.Save();
                g.TranslateTransform(-surface.Left, -surface.Top);
                PaintBackdrop(g);
                g.Restore(state);
                PaintLogin(g, surface.ClientSize.Width, surface.ClientSize.Height);
            };
            surface.GotFocus += delegate { surface.Invalidate(); };
            surface.LostFocus += delegate { surface.Invalidate(); };
            surface.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.KeyCode == Keys.Escape) CloseLogin();
                else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) LoginActivate();
                else if (e.KeyCode == Keys.Up) LoginSelect(loginFocus == 4 ? 2 : loginFocus - 1);
                else if (e.KeyCode == Keys.Down) LoginSelect(loginFocus == 3 ? 5 : loginFocus + 1);
                else if (e.KeyCode == Keys.Left && loginFocus == 4) LoginSelect(3);
                else if (e.KeyCode == Keys.Right && loginFocus == 3) LoginSelect(4);
                else return;
                e.SuppressKeyPress = true;
            };
            surface.MouseMove += delegate(object sender, MouseEventArgs e) {
                int hit = LoginHit(e.Location);
                surface.Cursor = hit >= 2 ? Cursors.Hand : Cursors.Default;
                if (hit != loginHover) { loginHover = hit; surface.Invalidate(); }
            };
            surface.MouseLeave += delegate { if (loginHover != -1) { loginHover = -1; surface.Invalidate(); } };
            surface.MouseDown += delegate(object sender, MouseEventArgs e) {
                if (e.Button != MouseButtons.Left) return;
                int hit = LoginHit(e.Location);
                if (hit < 0) return;
                if (hit == 6) { LoginToggleShow(); LoginSelect(1); return; }
                LoginSelect(hit);
                if (hit >= 2) LoginActivate();
            };
            loginEditor = surface;
            surface.Bounds = Rectangle.Round(listArea);
            Controls.Add(surface);
            surface.BringToFront();
            Invalidate();
            loginUser.Focus();
        }

        int LoginHit(Point p)
        {
            if (loginRows[6].Contains(p)) return 6;  // o olho fica dentro da linha da senha
            for (int i = 0; i < 6; i++)
                if (loginRows[i].Contains(p)) return i;
            return -1;
        }

        void LoginSelect(int index)
        {
            if (loginEditor == null) return;
            loginFocus = Math.Max(0, Math.Min(5, index));
            if (loginFocus == 0) loginUser.Focus();
            else if (loginFocus == 1) loginPassword.Focus();
            else loginEditor.Focus();
            loginEditor.Invalidate();
        }

        async void LoginActivate()
        {
            if (loginEditor == null) return;
            if (loginFocus == 0) { LoginSelect(1); return; }
            if (loginFocus == 2) { LoginToggleShow(); return; }
            if (loginFocus == 4) { CloseLogin(); return; }
            if (loginFocus == 5)
            {
                try { System.Diagnostics.Process.Start("https://retroachievements.org/createaccount.php"); }
                catch (Exception) { LoginReport(Translate("Não foi possível abrir o navegador. Acesse retroachievements.org."), true); }
                return;
            }
            if (loginBusy) return;
            var editor = loginEditor;
            await owner.ConnectAchievements(loginUser.Text.Trim(), loginPassword.Text, editor, LoginReport,
                busy => { if (!editor.IsDisposed) { loginBusy = busy; editor.Invalidate(); } }, loginGame);
        }

        void LoginToggleShow()
        {
            if (loginEditor == null) return;
            loginShowPassword = !loginShowPassword;
            loginPassword.UseSystemPasswordChar = !loginShowPassword;
            loginEditor.Invalidate();
        }

        // olho desenhado: aberto quando a senha aparece, riscado quando está escondida
        void DrawEye(Graphics g, RectangleF r, bool open, Color color)
        {
            float w = Math.Min(r.Width, r.Height * 1.5f) * .72f, h = w * .55f;
            var eye = new RectangleF(r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h);
            using (var pen = new Pen(color, Math.Max(1.5f, 1.8f * s)))
            using (var brush = new SolidBrush(color))
            {
                using (var path = new GraphicsPath())
                {
                    path.AddBezier(eye.Left, eye.Y + h / 2, eye.Left + w * .25f, eye.Top - h * .15f, eye.Right - w * .25f, eye.Top - h * .15f, eye.Right, eye.Y + h / 2);
                    path.AddBezier(eye.Right, eye.Y + h / 2, eye.Right - w * .25f, eye.Bottom + h * .15f, eye.Left + w * .25f, eye.Bottom + h * .15f, eye.Left, eye.Y + h / 2);
                    path.CloseFigure();
                    g.DrawPath(pen, path);
                }
                float pupil = h * .52f;
                g.FillEllipse(brush, eye.X + (w - pupil) / 2, eye.Y + (h - pupil) / 2, pupil, pupil);
                if (!open)
                {
                    pen.Width = Math.Max(2f, 2.2f * s);
                    g.DrawLine(pen, eye.Left + w * .08f, eye.Bottom + h * .2f, eye.Right - w * .08f, eye.Top - h * .2f);
                }
            }
        }

        void LoginReport(string message, bool error)
        {
            if (loginEditor == null) return;
            loginStatus = message ?? "";
            loginError = error;
            loginEditor.Invalidate();
        }

        // teclado virtual do Windows, para digitar com o controle
        void ShowTouchKeyboard()
        {
            string tabTip = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), @"microsoft shared\ink\TabTip.exe");
            try { System.Diagnostics.Process.Start(File.Exists(tabTip) ? tabTip : "osk.exe"); }
            catch (Exception)
            {
                try { System.Diagnostics.Process.Start("osk.exe"); }
                catch (Exception) { LoginReport(Translate("Teclado virtual indisponível. Use o teclado do computador."), true); }
            }
        }

        void PaintLogin(Graphics g, float w, float h)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            bool active = loginEditor != null && loginEditor.ContainsFocus;
            float m = 4 * s;  // folga para o contorno de foco não ser cortado
            float y = m;

            var title = F(21, FontStyle.Regular, "@title");
            float titleHeight = title.GetHeight(g);
            Draw(g, Translate("Conectar ao RetroAchievements"), title, Color.White, new RectangleF(m, y, w - 2 * m, titleHeight + 2), AlignLeft);
            y += titleHeight + 6 * s;
            string intro = Translate("Entre com sua conta para acompanhar as conquistas do GT1 e do GT2. A senha vai direto para o " +
                "RetroAchievements; o launcher guarda só o token de acesso, protegido pelo Windows.");
            var body = F(13.5f, FontStyle.Regular);
            float introHeight = TextHeight(g, intro, body, w - 2 * m);
            Draw(g, intro, body, Soft, new RectangleF(m, y, w - 2 * m, introHeight + 2), Wrap);
            y += introHeight + 16 * s;

            string[] names = { Translate("Usuário"), Translate("Senha") };
            string[] hints = { Translate("Nome da sua conta RetroAchievements"), Translate("Usada só para conectar; não fica salva") };
            var help = F(12.5f, FontStyle.Regular, "@small");
            for (int i = 0; i < 2; i++)
            {
                var r = new RectangleF(m, y, w - 2 * m, rowH);
                loginRows[i] = r;
                bool focused = loginFocus == i && active;
                Color back = focused ? Color.FromArgb(235, Mix(Ink, Accent, .32f))
                    : loginHover == i ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(9, 255, 255, 255);
                Fill(g, r, 7 * s, back);
                if (focused) Outline(g, RectangleF.Inflate(r, -1 * s, -1 * s), 7 * s, Accent, 2 * s);

                float inputWidth = Math.Min(r.Width * .55f, 520 * s);
                var box = new RectangleF(r.Right - inputWidth - 12 * s, r.Y + 9 * s, inputWidth, r.Height - 18 * s);
                float room = Math.Max(10, box.X - r.X - 22 * s - 14 * s);
                var nameFont = Fit(g, names[i], 16.5f, FontStyle.Regular, room, "@semi");
                float nameHeight = nameFont.GetHeight(g), helpHeight = help.GetHeight(g);
                float top = r.Y + (r.Height - nameHeight - helpHeight * 1.08f) / 2;
                Draw(g, names[i], nameFont, Color.White, new RectangleF(r.X + 22 * s, top, room, nameHeight + 2), AlignLeft);
                Draw(g, hints[i], help, Soft, new RectangleF(r.X + 22 * s, top + nameHeight, room, helpHeight * 1.08f + 2), AlignLeft);

                Fill(g, box, 6 * s, InputBack);
                Outline(g, box, 6 * s, focused ? Accent : Color.FromArgb(70, 255, 255, 255), focused ? 2 * s : 1 * s);
                var field = i == 0 ? loginUser : loginPassword;
                var font = F(16, FontStyle.Regular);
                if (field.Font != font) field.Font = font;
                float eyeRoom = 0;
                if (i == 1)
                {
                    eyeRoom = box.Height + 4 * s;
                    var eyeBox = new RectangleF(box.Right - eyeRoom, box.Y, eyeRoom, box.Height);
                    loginRows[6] = eyeBox;
                    if (loginHover == 6) Fill(g, RectangleF.Inflate(eyeBox, -4 * s, -4 * s), 5 * s, Color.FromArgb(40, 255, 255, 255));
                    DrawEye(g, eyeBox, loginShowPassword, loginHover == 6 || loginShowPassword ? Color.White : Soft);
                }
                var bounds = new Rectangle((int)Math.Round(box.X + 12 * s), (int)Math.Round(box.Y + (box.Height - field.Height) / 2),
                    Math.Max(10, (int)Math.Round(box.Width - 24 * s - eyeRoom)), field.Height);
                if (field.Bounds != bounds) field.Bounds = bounds;
                y += rowH + gap;
            }

            {
                var r = new RectangleF(m, y, w - 2 * m, rowH);
                loginRows[2] = r;
                bool focused = loginFocus == 2 && active;
                Fill(g, r, 7 * s, focused ? Color.FromArgb(235, Mix(Ink, Accent, .32f))
                    : loginHover == 2 ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(9, 255, 255, 255));
                if (focused) Outline(g, RectangleF.Inflate(r, -1 * s, -1 * s), 7 * s, Accent, 2 * s);
                float room = Math.Max(10, r.Width - 22 * s - 200 * s);
                string showPassLabel = Translate("Mostrar senha");
                var nameFont = Fit(g, showPassLabel, 16.5f, FontStyle.Regular, room, "@semi");
                float nameHeight = nameFont.GetHeight(g), helpHeight = help.GetHeight(g);
                float top = r.Y + (r.Height - nameHeight - helpHeight * 1.08f) / 2;
                Draw(g, showPassLabel, nameFont, Color.White, new RectangleF(r.X + 22 * s, top, room, nameHeight + 2), AlignLeft);
                Draw(g, Translate("Exibe o que você digita no campo de senha"), help, Soft, new RectangleF(r.X + 22 * s, top + nameHeight, room, helpHeight * 1.08f + 2), AlignLeft);
                string shown = Translate(loginShowPassword ? "Ligado" : "Desligado");
                var pill = new RectangleF(r.Right - 12 * s - 48 * s, r.Y + r.Height / 2 - 11 * s, 42 * s, 22 * s);
                Fill(g, pill, 11 * s, loginShowPassword ? Accent : Color.FromArgb(60, 255, 255, 255));
                float knob = 16 * s;
                Fill(g, new RectangleF(loginShowPassword ? pill.Right - knob - 3 * s : pill.X + 3 * s, pill.Y + 3 * s, knob, knob), knob / 2, Color.White);
                Draw(g, shown, F(15.5f, FontStyle.Bold, "@bold"), Color.White,
                    new RectangleF(pill.X - 150 * s, r.Y, 140 * s, r.Height), AlignRight);
                y += rowH + gap;
            }

            y += 8 * s;
            float buttonHeight = Math.Max(40 * s, rowH * .78f);
            var buttonFont = F(17, FontStyle.Bold, "@bold");
            string enterBusy = Translate("Conectando…");
            string enterIdle = Translate("Entrar");
            string cancelText = Translate("Cancelar");
            string enter = loginBusy ? enterBusy : enterIdle;
            var b1 = new RectangleF(m, y, Math.Max(Math.Max(TextWidth(g, enterBusy, buttonFont), TextWidth(g, enterIdle, buttonFont)) + 48 * s, 170 * s), buttonHeight);
            var b2 = new RectangleF(b1.Right + 14 * s, y, Math.Max(TextWidth(g, cancelText, buttonFont) + 48 * s, 150 * s), buttonHeight);
            loginRows[3] = b1;
            loginRows[4] = b2;
            bool f2 = loginFocus == 3 && active, f3 = loginFocus == 4 && active;
            Color primary = loginBusy ? Mix(Ink, Accent, .45f) : loginHover == 3 || f2 ? Mix(Accent, Color.White, .14f) : Accent;
            Fill(g, b1, 7 * s, primary);
            if (f2) Outline(g, RectangleF.Inflate(b1, 3 * s, 3 * s), 9 * s, Color.White, 2 * s);
            Draw(g, enter, buttonFont, Color.White, b1, AlignCenter);
            Fill(g, b2, 7 * s, f3 ? Color.FromArgb(235, Mix(Ink, Accent, .32f))
                : loginHover == 4 ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(12, 255, 255, 255));
            Outline(g, b2, 7 * s, f3 ? Accent : Color.FromArgb(70, 255, 255, 255), f3 ? 2 * s : 1 * s);
            Draw(g, cancelText, buttonFont, Color.White, b2, AlignCenter);
            y += buttonHeight + 14 * s;

            string status = loginStatus;
            Color statusColor = loginError ? ErrorText : Soft;
            if (status.Length == 0 && owner.padDevice != "Teclado e mouse")
            {
                status = Translate("No controle: A no campo abre o teclado virtual · A em Mostrar senha liga ou desliga · B volta");
                statusColor = Color.FromArgb(150, Soft);
            }
            if (status.Length > 0)
            {
                var statusFont = F(14, FontStyle.Regular);
                float statusHeight = TextHeight(g, status, statusFont, w - 2 * m);
                Draw(g, status, statusFont, statusColor, new RectangleF(m, y, w - 2 * m, statusHeight + 2), Wrap);
                y += statusHeight + 10 * s;
            }

            float linkHeight = Math.Max(38 * s, rowH * .78f);
            var link = new RectangleF(m, y + 18 * s, w - 2 * m, linkHeight);
            loginRows[5] = link;
            bool f4 = loginFocus == 5 && active;
            Fill(g, link, 7 * s, f4 ? Color.FromArgb(235, Mix(Ink, Accent, .32f))
                : loginHover == 5 ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(6, 255, 255, 255));
            if (f4) Outline(g, RectangleF.Inflate(link, -1 * s, -1 * s), 7 * s, Accent, 2 * s);
            var linkFont = F(15, FontStyle.Regular, "@semi");
            float half = (link.Width - 44 * s) / 2;
            string createLink = Translate("Criar em retroachievements.org  ›");
            Draw(g, Translate("Ainda não tem conta?"), linkFont, Color.White, new RectangleF(link.X + 22 * s, link.Y, half, link.Height), AlignLeft);
            Draw(g, createLink, Fit(g, createLink, 15.5f, FontStyle.Bold, half, "@bold"),
                f4 || loginHover == 5 ? Color.White : Soft, new RectangleF(link.Right - 22 * s - half, link.Y, half, link.Height), AlignRight);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) CloseLogin();
        }

        // Conquistas (5) e Sobre (6) não são mais abas das configurações: abrem sozinhas, pelo menu da tela inicial
        int soloSection = -1;
        bool TabHidden(int index) { return soloSection >= 0 ? index != soloSection : index == 5 || index == 6; }

        public void OpenAbout()
        {
            CloseLogin();
            soloSection = section = 6;
            Rebuild(true);
        }

        public void OpenAchievements(int whichGame)
        {
            CloseLogin();
            soloSection = 5;
            section = 5;
            game = whichGame == 2 ? 2 : 1;
            owner.FetchAchievements(game);
            Rebuild(true);
        }

        public void OpenSection(int index)
        {
            if (index == 5) { OpenAchievements(game); return; }
            if (index == 6) { OpenAbout(); return; }
            soloSection = -1;
            owner.graphicsAdvanced = false;
            CloseLogin();
            section = Math.Max(0, Math.Min(TvSectionNames.Length - 1, index));
            if (section == 5) owner.FetchAchievements(game);
            if (section == 4) { owner.SyncMemoryCards(true); owner.RefreshSavedStates(); }
            Rebuild(true);
        }

        public void Rebuild(bool reset)
        {
            globalMetricsKey = null;
            rows = owner.TvRows(section, game);
            rowAreas.Clear();
            foreach (var image in stateCache.Values) if (image != null) image.Dispose();
            stateCache.Clear();
            if (reset || focus >= rows.Count || focus < 0 || !IsSelectable(rows[focus]))
            {
                focus = -1;
                for (int i = 0; i < rows.Count && focus < 0; i++)
                    if (IsSelectable(rows[i])) focus = i;
                if (reset) scroll = 0;
            }
            hover = -1;
            Invalidate();
        }

        static bool IsSelectable(TvRow row) { return !row.Info && row.Enabled(); }

        void MoveFocus(int direction)
        {
            for (int i = focus + direction; i >= 0 && i < rows.Count; i += direction)
                if (IsSelectable(rows[i])) { focus = i; break; }
            KeepVisible();
        }

        void Change(int step)
        {
            if (focus < 0 || focus >= rows.Count) return;
            var row = rows[focus];
            if (row.Change == null || !row.Enabled()) return;
            row.Change(step);
        }

        void Activate()
        {
            if (focus < 0 || focus >= rows.Count) return;
            var row = rows[focus];
            if (row.Activate != null && row.Enabled()) row.Activate();
        }

        void SwitchSection(int step)
        {
            if (soloSection >= 0) return;
            CloseLogin();
            int count = TvSectionNames.Length;
            section = (section + step + count) % count;
            while (TabHidden(section)) section = (section + (step < 0 ? -1 : 1) + count) % count;
            owner.currentPage = TvSectionPages[section];
            if (section == 5) owner.FetchAchievements(game);
            if (section == 4) { owner.SyncMemoryCards(true); owner.RefreshSavedStates(); }
            Rebuild(true);
        }

        void SelectGame(int which)
        {
            if (!PerGame || which == game) return;
            CloseLogin();
            game = which;
            if (section == 5) owner.FetchAchievements(game);
            Rebuild(true);
        }

        void RestoreDefault()
        {
            if (section == 0)
            {
                owner.ApplyProfile(RecommendedProfile());
                owner.status.Text = Translate("Perfil indicado para este PC aplicado.");
            }
            else if (section == 3)
            {
                owner.TvSetBezel(game, DefaultBezelFor(game));
                owner.status.Text = Translate("Moldura Clássica restaurada.");
            }
        }

        async void Play()
        {
            if (owner.busy) return;
            if (ShownGame == 2) { owner.ShowGt2Discs(); return; }
            await owner.PrimaryAction();
        }

        void Back()
        {
            // aberta por cima do jogo: volta para o jogo (aplicando o que mudou)
            if (owner.gameSettingsOpen) owner.CloseGameSettings();
            else owner.ShowPage(0);
        }

        public void Pad(int pressed)
        {
            device = owner.padDevice;
            if (loginEditor != null)
            {
                if ((pressed & PadBack) != 0) CloseLogin();
                else if ((pressed & PadConfirm) != 0) { if (loginFocus < 2) { LoginSelect(loginFocus); ShowTouchKeyboard(); } else LoginActivate(); }
                else if ((pressed & PadDown) != 0) LoginSelect(loginFocus == 3 ? 5 : loginFocus + 1);
                else if ((pressed & PadUp) != 0) LoginSelect(loginFocus == 4 ? 2 : loginFocus - 1);
                else if ((pressed & PadLeft) != 0) { if (loginFocus == 4) LoginSelect(3); else if (loginFocus == 2 && loginShowPassword) LoginToggleShow(); }
                else if ((pressed & PadRight) != 0) { if (loginFocus == 3) LoginSelect(4); else if (loginFocus == 2 && !loginShowPassword) LoginToggleShow(); }
                return;
            }
            if ((pressed & PadBack) != 0) { Back(); return; }
            if ((pressed & PadStart) != 0) { Play(); return; }
            if ((pressed & PadUp) != 0) MoveFocus(-1);
            if ((pressed & PadDown) != 0) MoveFocus(1);
            if ((pressed & PadLeft) != 0) Change(-1);
            if ((pressed & PadRight) != 0) Change(1);
            if ((pressed & PadConfirm) != 0) Activate();
            if ((pressed & PadPrevious) != 0) SwitchSection(-1);
            if ((pressed & PadNext) != 0) SwitchSection(1);
            if ((pressed & PadGamePrevious) != 0) SelectGame(1);
            if ((pressed & PadGameNext) != 0) SelectGame(2);
            if ((pressed & PadSettings) != 0) RestoreDefault();
            Invalidate();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right:
                case Keys.Enter: case Keys.Escape: case Keys.Tab: case Keys.PageUp: case Keys.PageDown:
                    return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            device = "Teclado e mouse";
            bool handled = true;
            switch (e.KeyCode)
            {
                case Keys.Up: MoveFocus(-1); break;
                case Keys.Down: MoveFocus(1); break;
                case Keys.Left: Change(-1); break;
                case Keys.Right: Change(1); break;
                case Keys.Enter: case Keys.Space: Activate(); break;
                case Keys.Escape: case Keys.Back: Back(); return;
                case Keys.PageUp: SwitchSection(-1); break;
                case Keys.PageDown: SwitchSection(1); break;
                case Keys.Tab: SwitchSection(e.Shift ? -1 : 1); break;
                case Keys.D1: case Keys.NumPad1: SelectGame(1); break;
                case Keys.D2: case Keys.NumPad2: SelectGame(2); break;
                case Keys.R: RestoreDefault(); break;
                default: handled = false; break;
            }
            if (!handled) return;
            e.Handled = e.SuppressKeyPress = true;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int row = -1, tab = -1;
            if (listArea.Contains(e.Location))
                for (int i = 0; i < rowAreas.Count && i < rows.Count; i++)
                    if (rowAreas[i].Contains(e.Location) && !rows[i].Info) { row = i; break; }
            for (int i = 0; i < tabAreas.Count; i++)
                if (tabAreas[i].Contains(e.Location)) tab = i;
            bool hand = row >= 0 || tab >= 0 || playArea.Contains(e.Location) || backArea.Contains(e.Location) ||
                thumbAreas.Any(t => t.Key.Contains(e.Location)) || (PerGame && (gameAreas[0].Contains(e.Location) || gameAreas[1].Contains(e.Location)));
            Cursor = hand ? Cursors.Hand : Cursors.Default;
            if (row == hover && tab == hoverTab) return;
            hover = row;
            hoverTab = tab;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = hoverTab = -1;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button != MouseButtons.Left) return;
            device = "Teclado e mouse";
            Point p = e.Location;
            if (playArea.Contains(p)) { Play(); return; }
            if (backArea.Contains(p)) { Back(); return; }
            for (int i = 0; i < tabAreas.Count; i++)
                if (tabAreas[i].Contains(p))
                {
                    if (i != section) SwitchSection(i - section);
                    return;
                }
            if (PerGame)
                for (int i = 0; i < 2; i++)
                    if (gameAreas[i].Contains(p)) { SelectGame(i + 1); return; }
            foreach (var thumb in thumbAreas)
                if (thumb.Key.Contains(p)) { owner.TvSetBezel(game, thumb.Value); return; }
            if (!listArea.Contains(p)) return;
            for (int i = 0; i < rowAreas.Count && i < rows.Count; i++)
            {
                var r = rowAreas[i];
                if (!r.Contains(p) || !IsSelectable(rows[i])) continue;
                focus = i;
                var row = rows[i];
                RectangleF value = ValueArea(i, r);
                if (row.Change != null && !row.Toggle && p.X < value.Left + 46 * s) Change(-1);
                else if (row.Change != null && !row.Toggle && p.X > value.Right - 46 * s) Change(1);
                else if (row.Toggle || row.Activate != null) Activate();
                Invalidate();
                return;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            scroll -= e.Delta / 120f * (rowH + gap) * 2;
            ClampScroll();
            Invalidate();
        }

        float ContentHeight { get { return rows.Count * (rowH + gap) - gap; } }

        void ClampScroll()
        {
            scroll = Math.Max(0, Math.Min(scroll, Math.Max(0, ContentHeight - listArea.Height)));
        }

        void KeepVisible()
        {
            if (focus < 0) return;
            float top = focus * (rowH + gap), bottom = top + rowH;
            if (top < scroll) scroll = top;
            if (bottom > scroll + listArea.Height) scroll = bottom - listArea.Height;
            ClampScroll();
        }

        // ---- medidas: tudo escala com a janela (e com o "Tamanho da interface") ----
        float headerBottom, tabsBottom, contentTop, footerTop;
        bool wide;

        // linhas de ajuda por opção (1 ou 2) e largura do valor de cada linha: medidos com a fonte real,
        // para nada ser cortado; numa tela estreita a ajuda quebra em duas linhas em vez de sumir
        int helpLines = 1, globalHelpLines = 1;
        float globalChoiceWidth;
        string globalMetricsKey;
        float choiceWidth;
        readonly List<float> valueWidths = new List<float>();

        void Measure(Graphics g)
        {
            float w = Math.Max(1, ClientSize.Width), h = Math.Max(1, ClientSize.Height);
            // Escala pelo tamanho da janela, mas crescendo menos que a resolução: em 1080p fica como o antigo
            // "Menor", e em 1440p e 4K as letras e os quadros não ficam desproporcionais (monitor maior,
            // mesma distância). Abaixo de 1280×740 encolhe quase na mesma proporção da janela.
            // tamanho lógico (como o Windows em 100%): com escala de 150% a interface cresce junto
            float dpi = DpiScale;
            float ratio = Math.Min(w / dpi / 1280f, h / dpi / 740f);
            float auto = ratio >= 1 ? (float)Math.Pow(ratio, .5) : (float)Math.Pow(ratio, .8);
            s = auto * UiSizeFactors[Math.Max(0, Math.Min(UiSizeFactors.Length - 1, owner.uiSize))] * dpi;
            s = Math.Max(.6f * dpi, Math.Min(Math.Min(2.6f * dpi, w / 900f), s));
            // em monitores ultrawide (21:9, 32:9) o conteúdo fica numa coluna central com proporção de
            // tela larga comum, em vez de esticar as linhas de ponta a ponta
            float column = Math.Min(w, h * 1.9f);
            pad = (float)Math.Round(40 * s + (w - column) / 2);
            gap = (float)Math.Round(4 * s);
            float logo = 56 * s;
            headerBottom = 18 * s + logo + 14 * s;
            tabsBottom = (float)Math.Round(headerBottom + Math.Max(46 * s, F(19, FontStyle.Regular, "@title").GetHeight(g) + 18 * s));
            contentTop = tabsBottom + 62 * s;
            footerTop = (float)Math.Round(h - Math.Max(72 * s, F(17, FontStyle.Bold, "@bold").GetHeight(g) + 34 * s));
            wide = column >= 1060 && column / s >= 1000;
            float contentWidth = w - 2 * pad;
            float listWidth = wide ? contentWidth * .58f : contentWidth;
            listArea = new RectangleF(pad, contentTop, listWidth, Math.Max(60 * s, footerTop - 14 * s - contentTop));
            sideArea = wide ? new RectangleF(listArea.Right + 26 * s, contentTop, w - pad - listArea.Right - 26 * s, listArea.Height) : RectangleF.Empty;
            previewArea = RectangleF.Empty;
            if (!wide && section == 3)
            {
                float ph = Math.Min(listArea.Height * .45f, listArea.Width * 9 / 16f);
                previewArea = new RectangleF(pad + (listArea.Width - ph * 16 / 9f) / 2, contentTop, ph * 16 / 9f, ph);
                listArea = new RectangleF(listArea.X, contentTop + ph + 14 * s, listArea.Width, listArea.Height - ph - 14 * s);
            }

            // Medidas iguais em todas as abas: a coluna dos valores e a altura das linhas são calculadas
            // com as opções de todas as seções, então trocar de aba não muda o tamanho dos quadros.
            var valueFont = F(17, FontStyle.Bold, "@bold");
            var smallValue = F(15, FontStyle.Regular);
            float limit = listArea.Width * .5f;
            var help = F(12.5f, FontStyle.Regular, "@small");
            string metricsKey = ClientSize.Width + "x" + ClientSize.Height + "|" + s + "|" + listArea.Width;
            if (metricsKey != globalMetricsKey)
            {
                var everything = new List<TvRow>();
                for (int i = 0; i < TvSectionNames.Length; i++) everything.AddRange(i == section ? rows : owner.TvRows(i, game));
                float widest = 0;
                foreach (var row in everything)
                    if (row.Change != null && !row.Toggle)
                    {
                        var options = row.Options != null ? row.Options() : new[] { row.Value() };
                        foreach (string option in options)
                            widest = Math.Max(widest, TextWidth(g, option, valueFont) + 76 * s);
                    }
                globalChoiceWidth = Math.Min(limit, Math.Max(200 * s, widest));
                globalHelpLines = 1;
                foreach (var row in everything)
                {
                    string text = row.Help();
                    if (String.IsNullOrEmpty(text)) continue;
                    float value = row.Change != null && !row.Toggle ? globalChoiceWidth
                        : row.Toggle ? TextWidth(g, "Desligado", F(15, FontStyle.Bold)) + 70 * s : 160 * s;
                    float room = Math.Max(40 * s, listArea.Width - value - 56 * s);
                    if (TextWidth(g, text, help) + help.Size * .6f > room) { globalHelpLines = 2; break; }
                }
                globalMetricsKey = metricsKey;
            }
            choiceWidth = globalChoiceWidth;
            valueWidths.Clear();
            foreach (var row in rows)
            {
                float width;
                if (row.Change != null && !row.Toggle) width = choiceWidth;
                else if (row.Toggle) width = TextWidth(g, "Desligado", F(15, FontStyle.Bold)) + 70 * s;
                else
                {
                    bool action = row.Activate != null && row.StatePath == null;
                    width = TextWidth(g, row.Value() + (action ? "  ›" : ""), action ? valueFont : smallValue) + 24 * s;
                }
                valueWidths.Add(Math.Min(limit, width));
            }

            // a ajuda ocupa 2 linhas (em todas as abas) quando alguma não cabe em uma
            helpLines = globalHelpLines;
            float titleHeight = F(16.5f, FontStyle.Regular, "@semi").GetHeight(g), helpHeight = help.GetHeight(g);
            rowH = (float)Math.Round(Math.Max(44 * s, 7 * s + titleHeight + helpLines * helpHeight * 1.08f + 6 * s));
            listArea = new RectangleF((float)Math.Round(listArea.X), (float)Math.Round(listArea.Y), (float)Math.Round(listArea.Width), (float)Math.Round(listArea.Height));
            ClampScroll();
        }

        // espaço para título e ajuda à esquerda do valor
        float TitleRoom(int index)
        {
            float value = index >= 0 && index < valueWidths.Count ? valueWidths[index] : choiceWidth;
            return Math.Max(40 * s, listArea.Width - value - 14 * s - 22 * s - 20 * s);
        }

        const TextFormatFlags TextBase = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
            TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;

        static float TextWidth(Graphics g, string text, Font font)
        {
            return TextRenderer.MeasureText(g, Translate(text) ?? "", font, new Size(int.MaxValue, int.MaxValue),
                TextBase | TextFormatFlags.SingleLine).Width + 1;
        }

        static float TextHeight(Graphics g, string text, Font font, float width)
        {
            return TextRenderer.MeasureText(g, Translate(text) ?? "", font, new Size(Math.Max(1, (int)width), int.MaxValue),
                TextBase | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height;
        }

        // o texto GDI não tem transparência: cores com alfa são misturadas ao fundo escuro da tela
        static Color Solid(Color color)
        {
            if (color.A == 255) return color;
            float a = color.A / 255f;
            var behind = Color.FromArgb(17, 21, 29);
            return Color.FromArgb((int)(behind.R + (color.R - behind.R) * a), (int)(behind.G + (color.G - behind.G) * a),
                (int)(behind.B + (color.B - behind.B) * a));
        }

        static void DrawAt(Graphics g, string text, Font font, Color color, float x, float y)
        {
            TextRenderer.DrawText(g, Translate(text) ?? "", font, new Point((int)Math.Round(x), (int)Math.Round(y)), Solid(color), TextBase | TextFormatFlags.SingleLine);
        }

        // fonte em pixels, com um mínimo legível
        // Fonte em pixels, com um mínimo legível. family: null (texto), "@small" (ajuda), "@semi" (nomes),
        // "@title" (Titillium Web SemiBold) ou "@bold" (Titillium Web Bold).
        Font F(float px, FontStyle style, string family = null)
        {
            PrepareFonts();
            float size = Math.Max(Math.Min(px, 11f) * DpiScale, (float)Math.Round(px * s * 2) / 2);
            string key = (family ?? "") + "|" + size + "|" + (int)style;
            Font font;
            if (fonts.TryGetValue(key, out font)) return font;
            if (family == "@title" && titleSemibold != null) font = new Font(titleSemibold, size, FontStyle.Regular, GraphicsUnit.Pixel);
            else if (family == "@bold" && titleBold != null) font = new Font(titleBold, size, FontStyle.Bold, GraphicsUnit.Pixel);
            else
            {
                string name = family == "@small" ? smallFamily : family == "@semi" ? semiFamily
                    : family == "@title" || family == "@bold" ? "Segoe UI" : family ?? bodyFamily;
                FontStyle wanted = family == "@title" || family == "@bold" ? FontStyle.Bold : style;
                font = new Font(name, size, wanted, GraphicsUnit.Pixel);
            }
            fonts.Add(key, font);
            return font;
        }

        // reduz a fonte (até ~74%) para o texto caber na largura; se ainda não couber, o desenho põe reticências
        Font Fit(Graphics g, string text, float px, FontStyle style, float width, string family = null)
        {
            var font = F(px, style, family);
            for (float shrink = .94f; shrink > .72f && TextWidth(g, text, font) + font.Size * .4f > width; shrink -= .06f)
                font = F(px * shrink, style, family);
            return font;
        }

        static GraphicsPath Round(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d < 1) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        static RectangleF Snap(RectangleF r)
        {
            float left = (float)Math.Round(r.Left), top = (float)Math.Round(r.Top);
            return RectangleF.FromLTRB(left, top, Math.Max(left + 1, (float)Math.Round(r.Right)), Math.Max(top + 1, (float)Math.Round(r.Bottom)));
        }

        static void Fill(Graphics g, RectangleF r, float radius, Color color)
        {
            r = Snap(r);
            using (var path = Round(r, radius))
            using (var brush = new SolidBrush(color))
                g.FillPath(brush, path);
        }

        static void Outline(Graphics g, RectangleF r, float radius, Color color, float width)
        {
            r = Snap(r);
            width = Math.Max(1, (float)Math.Round(width));
            if (((int)width & 1) == 1) r.Offset(.5f, .5f);  // traço ímpar centrado no pixel: borda sem borrão
            r.Width -= 1; r.Height -= 1;
            using (var path = Round(r, radius))
            using (var pen = new Pen(color, width))
                g.DrawPath(pen, path);
        }

        static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        static readonly StringFormat AlignLeft = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        static readonly StringFormat AlignCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        static readonly StringFormat AlignRight = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        static readonly StringFormat Wrap = new StringFormat { Trimming = StringTrimming.EllipsisWord };

        static void Draw(Graphics g, string text, Font font, Color color, RectangleF r, StringFormat format)
        {
            TextFormatFlags flags = TextBase;
            if (format == Wrap) flags |= TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.EndEllipsis;
            else
            {
                flags |= TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
                if (format == AlignCenter) flags |= TextFormatFlags.HorizontalCenter;
                else if (format == AlignRight) flags |= TextFormatFlags.Right;
            }
            var box = Rectangle.FromLTRB((int)Math.Round(r.Left), (int)Math.Round(r.Top), (int)Math.Round(r.Right), (int)Math.Round(r.Bottom));
            TextRenderer.DrawText(g, Translate(text) ?? "", font, box, Solid(color), flags);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Measure(g);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            PaintBackdrop(g);
            PaintHeader(g);
            PaintTabs(g);
            PaintSubheader(g);
            if (loginEditor != null) loginEditor.Bounds = Rectangle.Round(listArea);
            else PaintList(g);
            if (wide) PaintSide(g);
            else if (!previewArea.IsEmpty) PaintPreview(g, previewArea);
            PaintFooter(g);
        }

        void PaintBackdrop(Graphics g)
        {
            string key = ClientSize.Width + "x" + ClientSize.Height + "|" + ShownGame;
            if (backdrop == null || backdropKey != key)
            {
                if (backdrop != null) backdrop.Dispose();
                backdrop = new Bitmap(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height));
                backdropKey = key;
                using (var bg = Graphics.FromImage(backdrop))
                {
                    bg.Clear(Ink);
                    var glow = new RectangleF(-ClientSize.Width * .45f, -ClientSize.Height * .9f, ClientSize.Width * 1.3f, ClientSize.Height * 1.6f);
                    using (var path = new GraphicsPath())
                    {
                        path.AddEllipse(glow);
                        using (var brush = new PathGradientBrush(path))
                        {
                            brush.CenterColor = Color.FromArgb(110, Mix(Ink, Accent, .55f));
                            brush.SurroundColors = new[] { Color.FromArgb(0, Ink) };
                            bg.FillPath(brush, path);
                        }
                    }
                }
            }
            g.DrawImageUnscaled(backdrop, 0, 0);
        }

        // logos reduzidos uma vez, no tamanho exato e com filtro de alta qualidade, em vez de a cada desenho
        readonly Dictionary<string, Bitmap> logoCache = new Dictionary<string, Bitmap>();

        void DrawLogo(Graphics g, Bitmap art, RectangleF box, float alpha)
        {
            if (art == null) return;
            float scale = Math.Min(box.Width / art.Width, box.Height / art.Height);
            int w = Math.Max(1, (int)Math.Round(art.Width * scale)), h = Math.Max(1, (int)Math.Round(art.Height * scale));
            int x = (int)Math.Round(box.X + (box.Width - w) / 2), y = (int)Math.Round(box.Y + (box.Height - h) / 2);
            string key = art.GetHashCode() + "|" + w + "x" + h + "|" + alpha;
            Bitmap image;
            if (!logoCache.TryGetValue(key, out image))
            {
                if (logoCache.Count > 24)
                {
                    foreach (var old in logoCache.Values) old.Dispose();
                    logoCache.Clear();
                }
                image = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                using (var lg = Graphics.FromImage(image))
                using (var attributes = new ImageAttributes())
                {
                    lg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    lg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    lg.CompositingQuality = CompositingQuality.HighQuality;
                    attributes.SetWrapMode(WrapMode.TileFlipXY);  // sem halo nas bordas
                    if (alpha < 1)
                        attributes.SetColorMatrix(new ColorMatrix { Matrix00 = .55f, Matrix11 = .55f, Matrix22 = .6f, Matrix33 = alpha });
                    lg.DrawImage(art, new Rectangle(0, 0, w, h), 0, 0, art.Width, art.Height, GraphicsUnit.Pixel, attributes);
                }
                logoCache.Add(key, image);
            }
            g.DrawImageUnscaled(image, x, y);
        }

        void PaintHeader(Graphics g)
        {
            float top = 18 * s, height = 56 * s, width = 136 * s;
            DrawLogo(g, Hero.Logo, new RectangleF(pad, top, width, height), PerGame && game != 1 ? .3f : 1);
            DrawLogo(g, Hero.Logo2, new RectangleF(pad + width + 18 * s, top, width, height), PerGame && game != 2 ? .3f : 1);
            // letreiro desenhado a partir de um ponto: o itálico nunca é recortado
            var mark = F(26, FontStyle.Bold | FontStyle.Italic, "Segoe UI");
            float right = ClientSize.Width - pad;
            float recomp = TextWidth(g, "RECOMP", mark), gt = TextWidth(g, "GT", mark);
            float y = top + (height - mark.GetHeight(g)) / 2;
            DrawAt(g, "RECOMP", mark, Gt2, right - recomp - 4 * s, y);
            DrawAt(g, "GT", mark, Color.White, right - recomp - 14 * s - gt, y);
        }

        void PaintTabs(Graphics g)
        {
            tabAreas.Clear();
            float y = headerBottom, lineHeight = tabsBottom - headerBottom;
            // as abas encolhem (e perdem os botões LB/RB) para caber na largura da janela
            float available = ClientSize.Width - 2 * pad;
            float glyphs = Glyph(g, ButtonName(PadPrevious), -1000, 0, .8f) + Glyph(g, ButtonName(PadNext), -1000, 0, .8f) + 34 * s;
            float px = 19;
            Font font = F(px, FontStyle.Regular, "@title");
            Func<Font, float> total = f => {
                float sum = 2 * 20 * s;
                for (int i = 0; i < TvSectionNames.Length; i++) if (!TabHidden(i)) sum += TextWidth(g, TvSectionNames[i], f) + 22 * s;
                return sum;
            };
            while (px > 13 && total(font) + glyphs > available) { px -= 1; font = F(px, FontStyle.Regular, "@title"); }
            bool showGlyphs = soloSection < 0 && total(font) + glyphs <= available;
            float x = pad, middle = y + lineHeight / 2;
            if (showGlyphs) x += Glyph(g, ButtonName(PadPrevious), x, middle, .8f) + 16 * s;
            float textHeight = font.GetHeight(g);
            for (int i = 0; i < TvSectionNames.Length; i++)
            {
                if (TabHidden(i)) { tabAreas.Add(RectangleF.Empty); continue; }
                if (i == 3 && soloSection < 0) x += 20 * s;
                float width = TextWidth(g, TvSectionNames[i], font);
                tabAreas.Add(new RectangleF(x - 6 * s, y, width + 12 * s, lineHeight));
                Color color = i == section ? Color.White : i == hoverTab ? Color.FromArgb(210, 218, 232) : Dim;
                DrawAt(g, TvSectionNames[i], font, color, x, middle - textHeight / 2);
                if (i == section)
                    using (var brush = new SolidBrush(Accent))
                        g.FillRectangle(brush, x, middle + textHeight / 2 + 4 * s, width, 3 * s);
                x += width + 22 * s;
            }
            if (showGlyphs) Glyph(g, ButtonName(PadNext), x - 6 * s, middle, .8f);
            using (var line = new Pen(Color.FromArgb(22, 255, 255, 255), Math.Max(1, s)))
                g.DrawLine(line, 0, tabsBottom, ClientSize.Width, tabsBottom);
        }

        void PaintSubheader(Graphics g)
        {
            float y = tabsBottom + 12 * s, h = 40 * s, x = pad;
            gameAreas[0] = gameAreas[1] = RectangleF.Empty;
            if (PerGame)
            {
                x += Glyph(g, ButtonName(PadGamePrevious), x, y + h / 2, .8f) + 10 * s;
                for (int i = 0; i < 2; i++)
                {
                    var box = new RectangleF(x, y - 3 * s, 124 * s, h + 6 * s);
                    gameAreas[i] = box;
                    bool on = game == i + 1;
                    Fill(g, box, 9 * s, on ? Color.FromArgb(40, Accent) : Color.FromArgb(8, 255, 255, 255));
                    Outline(g, box, 9 * s, on ? Accent : Color.FromArgb(30, 255, 255, 255), on ? 2 * s : Math.Max(1, s));
                    var inner = RectangleF.Inflate(box, -10 * s, -5 * s);
                    DrawLogo(g, i == 0 ? Hero.Logo : Hero.Logo2, inner, on ? 1 : .35f);
                    x += box.Width + 10 * s;
                }
                x += Glyph(g, ButtonName(PadGameNext), x, y + h / 2, .8f) + 16 * s;
                x = Badge(g, Translate(game == 2 ? "SÓ GRAN TURISMO 2" : "SÓ GRAN TURISMO"), x, y + h / 2, true);
            }
            else x = Badge(g, Translate("OS DOIS JOGOS"), x, y + h / 2, false);

            string note = "";
            Color noteColor = Soft;
            if (!String.IsNullOrEmpty(owner.status.Text) && unchecked(Environment.TickCount - owner.statusShownAt) < 8000)
            {
                note = owner.status.Text;
                noteColor = Color.FromArgb(225, 232, 243);
            }
            else if (section == 0)
                note = owner.GraphicsSummary();
            if (note != "")
            {
                float left = x + 24 * s;
                Draw(g, note, Fit(g, note, 13, FontStyle.Regular, ClientSize.Width - pad - left), noteColor,
                    new RectangleF(left, y, Math.Max(10, ClientSize.Width - pad - left), h), AlignRight);
            }
        }

        float Badge(Graphics g, string text, float x, float centerY, bool colored)
        {
            var font = F(12, FontStyle.Regular, "@title");
            float height = Math.Max(26 * s, font.GetHeight(g) + 8 * s);
            var r = new RectangleF(x, centerY - height / 2, TextWidth(g, text, font) + 24 * s, height);
            Fill(g, r, 13 * s, colored ? Color.FromArgb(40, Accent) : Color.FromArgb(14, 255, 255, 255));
            Outline(g, r, 13 * s, colored ? Color.FromArgb(150, Accent) : Color.FromArgb(30, 255, 255, 255), Math.Max(1, s));
            Draw(g, text, font, colored ? Color.FromArgb(235, 240, 248) : Soft, r, AlignCenter);
            return r.Right;
        }

        RectangleF ValueArea(int index, RectangleF row)
        {
            float width = index >= 0 && index < valueWidths.Count ? valueWidths[index] : choiceWidth;
            return new RectangleF(row.Right - width - 14 * s, row.Y, width, row.Height);
        }

        void PaintList(Graphics g)
        {
            rowAreas.Clear();
            var state = g.Save();
            g.SetClip(RectangleF.Inflate(listArea, 4 * s, 4 * s));
            var help = F(12.5f, FontStyle.Regular, "@small");
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var r = new RectangleF(listArea.X, (float)Math.Round(listArea.Y + i * (rowH + gap) - scroll), listArea.Width, rowH);
                rowAreas.Add(r);
                if (r.Bottom < listArea.Y - 4 * s || r.Top > listArea.Bottom + 4 * s) continue;
                bool enabled = row.Enabled();
                bool focused = i == focus && Focused;
                bool focusedSoft = i == focus && !Focused;
                Color back = row.Info ? Color.FromArgb(5, 255, 255, 255)
                    : focused ? Color.FromArgb(235, Mix(Ink, Accent, .32f))
                    : focusedSoft ? Color.FromArgb(160, Mix(Ink, Accent, .2f))
                    : i == hover ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(9, 255, 255, 255);
                Fill(g, r, 7 * s, back);
                if (focused) Outline(g, RectangleF.Inflate(r, -1 * s, -1 * s), 7 * s, Accent, 2 * s);

                Color text = enabled ? Color.White : Color.FromArgb(132, 255, 255, 255);
                if (row.Group)
                {
                    var heading = F(15f, FontStyle.Bold, "@bold");
                    Draw(g, row.Title, heading, Accent,
                        new RectangleF(r.X + 16 * s, r.Y, r.Width - 32 * s, r.Height), AlignLeft);
                    continue;
                }
                if (row.Regions != null)
                {
                    float inset = 16 * s;
                    float width = (r.Width - 2 * inset) / 10;
                    string[] cells = { row.Title, row.Regions[0], row.Regions[1] };
                    float x = r.X + inset;
                    for (int column = 0; column < cells.Length; column++)
                    {
                        float cellWidth = (column == 0 ? 4 : 3) * width;
                        var cell = new RectangleF(x, r.Y, Math.Max(1, cellWidth - 8 * s), r.Height);
                        Color ink = i == 0 && column > 0
                            ? (column == 1 ? Color.FromArgb(119, 179, 255) : Color.FromArgb(255, 138, 152))
                            : text;
                        var font = Fit(g, cells[column], i == 0 ? 13.5f : 16f, FontStyle.Bold, cell.Width, "@bold");
                        Draw(g, cells[column], font, ink, cell, AlignLeft);
                        x += cellWidth;
                    }
                    continue;
                }
                RectangleF valueArea = ValueArea(i, r);
                string helpText = row.Help();
                float badgeSpace = row.BadgeKey == null ? 0 : Math.Min(42 * s, r.Height - 6 * s) + 8 * s;
                if (row.BadgeKey != null)
                {
                    var image = owner.AchievementBadge(row.BadgeKey);
                    float size = badgeSpace - 8 * s;
                    if (image != null) g.DrawImage(image, new RectangleF(r.X + 12*s, r.Y+(r.Height-size)/2, size, size));
                }
                float textWidth = Math.Max(1,TitleRoom(i) - badgeSpace);
                var titleFont = Fit(g, row.Title, 16.5f, FontStyle.Regular, textWidth, "@semi");
                float titleHeight = titleFont.GetHeight(g), helpHeight = help.GetHeight(g);
                if (!String.IsNullOrEmpty(helpText))
                {
                    float block = titleHeight + helpLines * helpHeight * 1.08f;
                    float top = r.Y + (r.Height - block) / 2;
                    Draw(g, row.Title, titleFont, text, new RectangleF(r.X + 22 * s + badgeSpace, top, textWidth, titleHeight + 2), AlignLeft);
                    Draw(g, helpText, help, enabled ? Soft : Color.FromArgb(120, Soft),
                        new RectangleF(r.X + 22 * s + badgeSpace, top + titleHeight, textWidth, helpLines * helpHeight * 1.08f + 2), helpLines > 1 ? Wrap : AlignLeft);
                }
                else Draw(g, row.Title, titleFont, text, new RectangleF(r.X + 22 * s + badgeSpace, r.Y, textWidth, r.Height), AlignLeft);

                string shown = row.Value();
                if (row.Change != null && !row.Toggle)
                {
                    Color arrow = enabled ? Color.FromArgb(focused ? 230 : 120, 255, 255, 255) : Color.FromArgb(40, 255, 255, 255);
                    Arrow(g, valueArea.Left + 14 * s, r.Y + r.Height / 2, -1, arrow);
                    Arrow(g, valueArea.Right - 14 * s, r.Y + r.Height / 2, 1, arrow);
                    var middle = new RectangleF(valueArea.Left + 30 * s, r.Y, valueArea.Width - 60 * s, r.Height);
                    var valueFont = Fit(g, shown, 17, FontStyle.Bold, middle.Width, "@bold");
                    if (row.Level != null)
                    {
                        Draw(g, shown, valueFont, text, new RectangleF(middle.X, r.Y - 6 * s, middle.Width, r.Height), AlignCenter);
                        var track = new RectangleF(middle.X + 10 * s, r.Y + r.Height - 17 * s, middle.Width - 20 * s, 4 * s);
                        Fill(g, track, 2 * s, Color.FromArgb(40, 255, 255, 255));
                        Fill(g, new RectangleF(track.X, track.Y, track.Width * row.Level() / 100f, track.Height), 2 * s, Accent);
                    }
                    else Draw(g, shown, valueFont, text, middle, AlignCenter);
                }
                else if (row.Toggle)
                {
                    bool on = shown == "Ligado";
                    var pill = new RectangleF(valueArea.Right - 48 * s, r.Y + r.Height / 2 - 11 * s, 42 * s, 22 * s);
                    Fill(g, pill, 11 * s, !enabled ? Color.FromArgb(30, 255, 255, 255) : on ? Accent : Color.FromArgb(60, 255, 255, 255));
                    float knob = 16 * s;
                    Fill(g, new RectangleF(on ? pill.Right - knob - 3 * s : pill.X + 3 * s, pill.Y + 3 * s, knob, knob), knob / 2,
                        enabled ? Color.White : Color.FromArgb(120, 255, 255, 255));
                    Draw(g, shown, Fit(g, shown, 15.5f, FontStyle.Bold, valueArea.Width - 62 * s, "@bold"), text,
                        new RectangleF(valueArea.Left, r.Y, valueArea.Width - 58 * s, r.Height), AlignRight);
                }
                else
                {
                    bool action = row.Activate != null && row.StatePath == null && enabled;
                    string label = shown + (action ? "  ›" : "");
                    var font = Fit(g, label, action ? 17 : 15, action ? FontStyle.Bold : FontStyle.Regular, valueArea.Width - 12 * s, action ? "@bold" : null);
                    Color color = row.Info || row.StatePath != null ? Soft : text;
                    Draw(g, label, font, color, new RectangleF(valueArea.Left, r.Y, valueArea.Width - 8 * s, r.Height), AlignRight);
                }
            }
            g.Restore(state);
            if (ContentHeight > listArea.Height + 1)
            {
                float trackHeight = listArea.Height;
                float thumb = Math.Max(30 * s, trackHeight * listArea.Height / ContentHeight);
                float at = (trackHeight - thumb) * scroll / Math.Max(1, ContentHeight - listArea.Height);
                Fill(g, new RectangleF(listArea.Right + 8 * s, listArea.Y, 4 * s, trackHeight), 2 * s, Color.FromArgb(18, 255, 255, 255));
                Fill(g, new RectangleF(listArea.Right + 8 * s, listArea.Y + at, 4 * s, thumb), 2 * s, Color.FromArgb(110, 255, 255, 255));
            }
        }

        void Arrow(Graphics g, float x, float y, int direction, Color color)
        {
            float w = 8 * s, h = 9 * s;
            using (var brush = new SolidBrush(color))
                g.FillPolygon(brush, direction < 0
                    ? new[] { new PointF(x - w / 2, y), new PointF(x + w / 2, y - h), new PointF(x + w / 2, y + h) }
                    : new[] { new PointF(x + w / 2, y), new PointF(x - w / 2, y - h), new PointF(x - w / 2, y + h) });
        }

        RectangleF CardBox(Graphics g, RectangleF r, string title)
        {
            Fill(g, r, 12 * s, Color.FromArgb(12, 255, 255, 255));
            Outline(g, r, 12 * s, Color.FromArgb(22, 255, 255, 255), Math.Max(1, s));
            float head = title != null ? CardTitleHeight(g) : 16 * s;
            if (title != null)
                Draw(g, title, Fit(g, title, 16, FontStyle.Regular, r.Width - 40 * s, "@title"), Color.White,
                    new RectangleF(r.X + 20 * s, r.Y + 12 * s, r.Width - 40 * s, F(16, FontStyle.Regular, "@title").GetHeight(g) + 2), AlignLeft);
            return new RectangleF(r.X + 20 * s, r.Y + head, r.Width - 40 * s, Math.Max(1, r.Height - head - 14 * s));
        }

        float CardTitleHeight(Graphics g) { return (float)Math.Round(12 * s + F(16, FontStyle.Regular, "@title").GetHeight(g) + 12 * s); }

        void PaintSide(Graphics g)
        {
            thumbAreas.Clear();
            var side = sideArea;
            if (section == 3) { PaintBezelSide(g, side); return; }
            if (section == 4) { PaintMemorySide(g, side); return; }
            float y = side.Y;
            if (section == 0)
            {
                string[] machine = owner.TvMachine();
                string[] labels = { "Processador", "Placa de vídeo", "Tela", "Escala do Windows" };
                var labelFont = F(11.5f, FontStyle.Regular);
                float labelHeight = labelFont.GetHeight(g), valueHeight = F(15.5f, FontStyle.Bold, "@bold").GetHeight(g);
                float cellHeight = labelHeight + valueHeight + 12 * s;
                float profileHeight = F(15.5f, FontStyle.Bold, "@bold").GetHeight(g) + F(12.5f, FontStyle.Regular).GetHeight(g) + 6 * s;
                string drawn = LastDrawing();
                if (string.IsNullOrEmpty(drawn)) drawn = null;
                float drawnHeight = drawn != null ? F(12.5f, FontStyle.Regular).GetHeight(g) + 2 : 0;
                float cardHeight = CardTitleHeight(g) + 2 * cellHeight + 8 * s + 14 * s + profileHeight + drawnHeight + 18 * s;
                var inner = CardBox(g, new RectangleF(side.X, y, side.Width, cardHeight), "Seu PC");
                float cell = (inner.Width - 12 * s) / 2;
                for (int i = 0; i < 4; i++)
                {
                    var r = new RectangleF(inner.X + (i % 2) * (cell + 12 * s), inner.Y + (i / 2) * (cellHeight + 8 * s), cell, cellHeight);
                    Fill(g, r, 7 * s, Color.FromArgb(14, 255, 255, 255));
                    float room = r.Width - 20 * s;
                    Draw(g, labels[i], Fit(g, labels[i], 11.5f, FontStyle.Regular, room), Soft,
                        new RectangleF(r.X + 10 * s, r.Y + 5 * s, room, labelHeight + 1), AlignLeft);
                    Draw(g, machine[i], Fit(g, machine[i], 15.5f, FontStyle.Bold, room, "@bold"), Color.White,
                        new RectangleF(r.X + 10 * s, r.Y + 5 * s + labelHeight, room, valueHeight + 2), AlignLeft);
                }
                int recommended = RecommendedProfile();
                string indicated = "Perfil indicado: " + TvProfileNames[recommended];
                var indicatedFont = Fit(g, indicated, 15.5f, FontStyle.Bold, inner.Width, "@bold");
                var line = new RectangleF(inner.X, inner.Y + 2 * cellHeight + 8 * s + 14 * s, inner.Width, indicatedFont.GetHeight(g) + 2);
                Draw(g, indicated, indicatedFont, Color.FromArgb(127, 224, 160), line, AlignLeft);
                var reasonFont = Fit(g, recommendedReason, 12.5f, FontStyle.Regular, inner.Width);
                Draw(g, recommendedReason, reasonFont, Soft, new RectangleF(inner.X, line.Bottom, inner.Width, reasonFont.GetHeight(g) + 2), AlignLeft);
                if (drawn != null)
                {
                    var drawnFont = Fit(g, drawn, 12.5f, FontStyle.Regular, inner.Width);
                    Draw(g, drawn, drawnFont, Soft, new RectangleF(inner.X, line.Bottom + reasonFont.GetHeight(g) + 2, inner.Width,
                        drawnFont.GetHeight(g) + 2), AlignLeft);
                }
                y += cardHeight + 14 * s;
            }
            if (focus >= 0 && focus < rows.Count && y < side.Bottom - 80 * s)
            {
                var row = rows[focus];
                string helpText = row.Help();
                if (String.IsNullOrEmpty(helpText)) helpText = "Valor atual: " + row.Value() + ".";
                var helpFont = F(15, FontStyle.Regular);
                float textHeight = TextHeight(g, helpText, helpFont, Math.Max(10, side.Width - 40 * s));
                float cardHeight = Math.Min(side.Bottom - y, CardTitleHeight(g) + textHeight + 20 * s);
                var inner = CardBox(g, new RectangleF(side.X, y, side.Width, cardHeight), row.Title);
                Draw(g, helpText, helpFont, Color.FromArgb(214, 222, 235), new RectangleF(inner.X, inner.Y, inner.Width, inner.Height + 6 * s), Wrap);
                y += cardHeight + 14 * s;
            }
            if (section == 2 && y < side.Bottom - 120 * s)
            {
                var inner = CardBox(g, new RectangleF(side.X, y, side.Width, Math.Min(side.Bottom - y, 170 * s)), "No launcher");
                float gy = inner.Y + 4 * s;
                int[] buttons = { PadConfirm, PadBack, PadPrevious, PadGamePrevious };
                string[] what = { "Confirma ou liga e desliga", "Volta ao início", "Trocam de seção (com o seguinte)", "Escolhem o jogo na Moldura" };
                for (int i = 0; i < buttons.Length && gy + 26 * s < inner.Bottom + 10 * s; i++)
                {
                    float w = Glyph(g, ButtonName(buttons[i]), inner.X, gy + 12 * s, .8f);
                    if (buttons[i] == PadPrevious) w += Glyph(g, ButtonName(PadNext), inner.X + w + 4 * s, gy + 12 * s, .8f) + 4 * s;
                    if (buttons[i] == PadGamePrevious) w += Glyph(g, ButtonName(PadGameNext), inner.X + w + 4 * s, gy + 12 * s, .8f) + 4 * s;
                    float room = inner.Width - w - 12 * s;
                    Draw(g, what[i], Fit(g, what[i], 13.5f, FontStyle.Regular, room), Color.FromArgb(214, 222, 235),
                        new RectangleF(inner.X + w + 12 * s, gy, room, 24 * s), AlignLeft);
                    gy += 30 * s;
                }
            }
        }

        Bitmap BezelImage(string key, int width, int height)
        {
            string id = game + "|" + key + "|" + width + "x" + height;
            Bitmap image;
            if (bezelCache.TryGetValue(id, out image)) return image;
            if (bezelCache.Count > 40)
            {
                foreach (var old in bezelCache.Values) old.Dispose();
                bezelCache.Clear();
            }
            image = new Bitmap(Math.Max(1, width), Math.Max(1, height));
            using (var bg = Graphics.FromImage(image))
            {
                bg.SmoothingMode = SmoothingMode.AntiAlias;
                bg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                owner.PaintTvBezel(bg, new Rectangle(0, 0, width, height), game, key);
            }
            bezelCache.Add(id, image);
            return image;
        }

        void PaintPreview(Graphics g, RectangleF r)
        {
            string key = owner.TvBezelKey(game);
            var image = BezelImage(key, (int)r.Width, (int)r.Height);
            g.DrawImage(image, r.X, r.Y, r.Width, r.Height);
            Outline(g, r, 6 * s, Color.FromArgb(40, 255, 255, 255), Math.Max(1, s));
            var strip = new RectangleF(r.X, r.Bottom - 40 * s, r.Width, 40 * s);
            using (var shade = new LinearGradientBrush(strip, Color.FromArgb(0, 0, 0, 0), Color.FromArgb(190, 0, 0, 0), LinearGradientMode.Vertical))
                g.FillRectangle(shade, strip);
            var label = new RectangleF(r.X + 10 * s, r.Bottom - 34 * s, r.Width - 20 * s, 26 * s);
            Draw(g, TvBezelName(key) + (game == 2 ? "" : " · GT1") + " — como fica numa tela 16:9", F(13, FontStyle.Bold),
                Color.White, label, AlignLeft);
        }

        void PaintBezelSide(Graphics g, RectangleF side)
        {
            // miniaturas em 2 linhas (4 + 3); a prévia grande fica com o espaço que sobra
            int columns = 4;
            float cellGap = 10 * s;
            float cellWidth = (side.Width - (columns - 1) * cellGap) / columns;
            float cellHeight = cellWidth * 9 / 16f;
            float thumbs = 2 * (cellHeight + 26 * s);
            float previewHeight = Math.Max(40 * s, Math.Min(side.Width * 9 / 16f, side.Height - thumbs - 16 * s));
            if (previewHeight + thumbs + 16 * s > side.Height)
            {
                cellHeight = Math.Max(20 * s, (side.Height - previewHeight - 16 * s) / 2 - 26 * s);
                cellWidth = cellHeight * 16 / 9f;
            }
            var preview = new RectangleF(side.X + (side.Width - previewHeight * 16 / 9f) / 2, side.Y, previewHeight * 16 / 9f, previewHeight);
            PaintPreview(g, preview);
            float y = preview.Bottom + 16 * s;
            string current = owner.TvBezelKey(game);
            for (int i = 0; i < BezelStyles.Length; i++)
            {
                string key = game == 2 ? BezelStyles[i] + "-gt2" : BezelStyles[i];
                var r = new RectangleF(side.X + (i % columns) * (cellWidth + cellGap), y + (i / columns) * (cellHeight + 26 * s), cellWidth, cellHeight);
                if (r.Bottom + 20 * s > side.Bottom + 2) break;
                g.DrawImage(BezelImage(key, (int)cellWidth, (int)cellHeight), r);
                bool on = key == current;
                Outline(g, r, 5 * s, on ? Accent : Color.FromArgb(30, 255, 255, 255), on ? 3 * s : Math.Max(1, s));
                var caption = Fit(g, BezelStyleNames[i], 12, on ? FontStyle.Bold : FontStyle.Regular, r.Width + 8 * s);
                Draw(g, BezelStyleNames[i], caption, on ? Color.White : Soft,
                    new RectangleF(r.X - 6 * s, r.Bottom + 2 * s, r.Width + 12 * s, caption.GetHeight(g) + 2), AlignCenter);
                thumbAreas.Add(new KeyValuePair<RectangleF, string>(r, key));
            }
        }

        void PaintMemorySide(Graphics g, RectangleF side)
        {
            float y = side.Y;
            var lineFont = F(13.5f, FontStyle.Regular);
            float lineHeight = lineFont.GetHeight(g) + 4 * s;
            for (int card = 1; card <= 2; card++)
            {
                string path = MemoryCardPath(card);
                var saves = owner.ReadCardSaves(path);
                int lines = saves == null ? 0 : Math.Max(1, Math.Min(4, saves.Count));
                float square = Math.Min(24 * s, (side.Width - 40 * s - 14 * 6 * s) / 15);
                float height = CardTitleHeight(g) + square + 12 * s + lines * lineHeight + 18 * s;
                if (y + height > side.Bottom) break;
                var inner = CardBox(g, new RectangleF(side.X, y, side.Width, height), "Cartão " + card);
                int used = saves == null ? 0 : saves.Sum(save => save.Blocks.Count);
                string summary = !File.Exists(path) ? "Ainda não criado" : saves == null ? "Danificado" : used + " de 15 blocos";
                var summaryFont = F(13, FontStyle.Regular);
                Draw(g, summary, summaryFont, Soft, new RectangleF(inner.X, y + 12 * s, inner.Width, summaryFont.GetHeight(g) + 2), AlignRight);
                var owners = new Color[16];
                if (saves != null)
                    foreach (var save in saves)
                        foreach (int block in save.Blocks)
                            owners[block] = save.Game == 1 ? Gt1 : save.Game == 2 ? Gt2 : Color.FromArgb(150, 160, 178);
                for (int i = 0; i < 15; i++)
                    Fill(g, new RectangleF(inner.X + i * (square + 6 * s), inner.Y + 2 * s, square, square), 4 * s,
                        owners[i + 1].A > 0 ? owners[i + 1] : Color.FromArgb(22, 255, 255, 255));
                float ly = inner.Y + square + 12 * s;
                if (saves != null && saves.Count == 0)
                    Draw(g, "Vazio", lineFont, Soft, new RectangleF(inner.X, ly, inner.Width, lineHeight), AlignLeft);
                if (saves != null)
                    for (int i = 0; i < saves.Count && i < lines; i++)
                    {
                        var save = saves[i];
                        string text = i == lines - 1 && saves.Count > lines ? "+ " + (saves.Count - lines + 1) + " saves"
                            : SaveName(save) + " · " + save.Blocks.Count + (save.Blocks.Count == 1 ? " bloco" : " blocos");
                        Color dot = save.Game == 1 ? Gt1 : save.Game == 2 ? Gt2 : Color.FromArgb(150, 160, 178);
                        Fill(g, new RectangleF(inner.X, ly + lineHeight / 2 - 4 * s, 8 * s, 8 * s), 4 * s, dot);
                        Draw(g, text, Fit(g, text, 13.5f, FontStyle.Regular, inner.Width - 16 * s), Color.FromArgb(214, 222, 235),
                            new RectangleF(inner.X + 16 * s, ly, inner.Width - 16 * s, lineHeight), AlignLeft);
                        ly += lineHeight;
                    }
                y += height + 12 * s;
            }
            if (focus >= 0 && focus < rows.Count && rows[focus].StatePath != null)
            {
                var image = StateImage(rows[focus].StatePath);
                float height = Math.Min(side.Bottom - y, side.Width * 3 / 4f);
                if (image != null && height > 60 * s)
                {
                    var inner = CardBox(g, new RectangleF(side.X, y, side.Width, height), rows[focus].Title);
                    float scale = Math.Min(inner.Width / image.Width, inner.Height / image.Height);
                    g.DrawImage(image, inner.X + (inner.Width - image.Width * scale) / 2, inner.Y, image.Width * scale, image.Height * scale);
                }
            }
        }

        Bitmap StateImage(string path)
        {
            Bitmap image;
            if (stateCache.TryGetValue(path, out image)) return image;
            image = null;
            try
            {
                if (File.Exists(path + ".bmp"))
                    using (var source = Image.FromFile(path + ".bmp")) image = new Bitmap(source);
            }
            catch (IOException) { }
            catch (OutOfMemoryException) { }
            catch (ArgumentException) { }
            stateCache[path] = image;
            return image;
        }

        void PaintFooter(Graphics g)
        {
            using (var line = new Pen(Color.FromArgb(22, 255, 255, 255), Math.Max(1, s)))
                g.DrawLine(line, 0, footerTop, ClientSize.Width, footerTop);
            float center = footerTop + (ClientSize.Height - footerTop) / 2;

            bool ready = !owner.busy;
            string label = ShownGame == 2 ? "Selecionar modo do GT2" : !owner.installed ? "Selecionar disco" : "Jogar Gran Turismo";
            var playFont = F(17, FontStyle.Bold, "@bold");
            float lead = ready ? (Keyboard ? 22 * s + 20 * s : 22 * s + Glyph(g, ButtonName(PadStart), -1000, 0, .72f) + 26 * s) : 22 * s;
            float width = Math.Max(230 * s, lead + TextWidth(g, label, playFont) + 22 * s);
            width = Math.Min(width, (ClientSize.Width - 2 * pad) * .45f);
            float height = Math.Max(46 * s, playFont.GetHeight(g) + 18 * s);
            playArea = new RectangleF(ClientSize.Width - pad - width, center - height / 2, width, height);

            var row = focus >= 0 && focus < rows.Count ? rows[focus] : null;
            var hints = new List<KeyValuePair<string, string>>();
            if (row != null && row.Change != null && row.Enabled())
                hints.Add(new KeyValuePair<string, string>(Keyboard ? "← →" : "◀▶", "Alterar"));
            if (row != null && row.Activate != null && row.Enabled() && row.StatePath == null)
                hints.Add(new KeyValuePair<string, string>(ButtonName(PadConfirm), row.Toggle ? "Ligar/desligar" : row.Change != null ? "Próximo" : "Confirmar"));
            if (section == 0 || section == 3) hints.Add(new KeyValuePair<string, string>(ButtonName(PadSettings), "Padrão"));
            hints.Add(new KeyValuePair<string, string>(ButtonName(PadBack), "Voltar"));
            float room = playArea.X - pad - 16 * s;
            float px = 15;
            bool labels = true;
            Func<float> measure = () => {
                float total = 0;
                var f = F(px, FontStyle.Regular);
                foreach (var hint in hints)
                    total += Glyph(g, hint.Key, -1000, 0, 1) + (labels ? 8 * s + TextWidth(g, hint.Value, f) : 0) + 18 * s;
                return total;
            };
            while (px > 12 && measure() > room) px -= 1;
            if (measure() > room) labels = false;
            var font = F(px, FontStyle.Regular);
            var hintColor = Color.FromArgb(200, 209, 223);
            float x = pad;
            backArea = RectangleF.Empty;
            foreach (var hint in hints)
            {
                float start = x;
                x += Glyph(g, hint.Key, x, center, 1);
                if (labels)
                {
                    x += 8 * s;
                    float textWidth = TextWidth(g, hint.Value, font);
                    DrawAt(g, hint.Value, font, hintColor, x, center - font.GetHeight(g) / 2);
                    x += textWidth;
                }
                if (hint.Value == "Voltar") backArea = new RectangleF(start - 4 * s, center - 18 * s, x - start + 8 * s, 36 * s);
                x += 18 * s;
            }

            Fill(g, playArea, 8 * s, ready ? Accent : Color.FromArgb(44, 255, 255, 255));
            float textLeft = playArea.X + 22 * s;
            if (ready)
            {
                if (!Keyboard) textLeft += Glyph(g, ButtonName(PadStart), playArea.X + 14 * s, center, .72f) + 6 * s;
                using (var brush = new SolidBrush(Color.White))
                    g.FillPolygon(brush, new[] { new PointF(textLeft, center - 7 * s), new PointF(textLeft + 11 * s, center), new PointF(textLeft, center + 7 * s) });
                textLeft += 20 * s;
            }
            float labelRoom = playArea.Right - textLeft - 12 * s;
            Draw(g, label, Fit(g, label, 17, FontStyle.Bold, labelRoom, "@bold"), ready ? Color.White : Color.FromArgb(150, 255, 255, 255),
                new RectangleF(textLeft, playArea.Y, labelRoom, playArea.Height), AlignLeft);
        }

        bool Keyboard { get { return device == "Teclado e mouse"; } }
        bool PlayStation { get { return device == "Controle PlayStation"; } }
        bool Generic { get { return device == "Controle genérico"; } }

        // Nome do botão para a ação, conforme o último controle usado.
        string ButtonName(int action)
        {
            if (Keyboard)
                switch (action)
                {
                    case PadConfirm: return "Enter";
                    case PadBack: return "Esc";
                    case PadSettings: return "R";
                    case PadPrevious: return "PgUp";
                    case PadNext: return "PgDn";
                    case PadGamePrevious: return "1";
                    case PadGameNext: return "2";
                    default: return "Enter";
                }
            bool ps = PlayStation;
            switch (action)
            {
                case PadConfirm: return ps ? "ps:cross" : Generic ? "1" : "A";
                case PadBack: return ps ? "ps:circle" : Generic ? "2" : "B";
                case PadSettings: return ps ? "ps:triangle" : Generic ? "4" : "Y";
                case PadPrevious: return ps || Generic ? "L1" : "LB";
                case PadNext: return ps || Generic ? "R1" : "RB";
                case PadGamePrevious: return ps || Generic ? "L2" : "LT";
                case PadGameNext: return ps || Generic ? "R2" : "RT";
                default: return ps ? "ps:options" : "ps:menu";
            }
        }

        // Desenha o botão e devolve a largura usada.
        float Glyph(Graphics g, string name, float x, float centerY, float scale)
        {
            var font = F(12 * scale, FontStyle.Bold);
            float size = Math.Max(26 * s * scale, font.GetHeight(g) + 8 * s * scale);
            if (name.StartsWith("ps:") || name.Length == 1 && "AB Y1234".Contains(name))
            {
                var circle = new RectangleF(x, centerY - size / 2, size, size);
                Color fill = name == "A" ? Color.FromArgb(31, 122, 58) : name == "B" ? Color.FromArgb(154, 39, 48)
                    : name == "Y" ? Color.FromArgb(160, 122, 16) : Color.FromArgb(46, 54, 74);
                if (name == "ps:menu" || name == "ps:options")
                {
                    var pill = new RectangleF(x, centerY - size * .36f, size * 1.1f, size * .72f);
                    Fill(g, pill, size * .2f, Color.FromArgb(46, 54, 74));
                    using (var pen = new Pen(Color.White, 1.6f * s * scale))
                        for (int i = -1; i <= 1; i++)
                            g.DrawLine(pen, pill.X + pill.Width * .3f, centerY + i * 4 * s * scale, pill.Right - pill.Width * .3f, centerY + i * 4 * s * scale);
                    return pill.Width;
                }
                using (var brush = new SolidBrush(fill)) g.FillEllipse(brush, circle);
                float c = size / 2, cx = x + c, r = size * .22f;
                using (var pen = new Pen(Color.White, 2 * s * scale))
                {
                    if (name == "ps:cross")
                    {
                        pen.Color = Color.FromArgb(124, 178, 232);
                        g.DrawLine(pen, cx - r, centerY - r, cx + r, centerY + r);
                        g.DrawLine(pen, cx - r, centerY + r, cx + r, centerY - r);
                    }
                    else if (name == "ps:circle")
                    {
                        pen.Color = Color.FromArgb(255, 110, 110);
                        g.DrawEllipse(pen, cx - r, centerY - r, r * 2, r * 2);
                    }
                    else if (name == "ps:triangle")
                    {
                        pen.Color = Color.FromArgb(70, 220, 160);
                        g.DrawPolygon(pen, new[] { new PointF(cx, centerY - r * 1.1f), new PointF(cx + r * 1.1f, centerY + r * .8f), new PointF(cx - r * 1.1f, centerY + r * .8f) });
                    }
                    else Draw(g, name, font, Color.White, circle, AlignCenter);
                }
                return size;
            }
            if (name == "◀▶")
            {
                var box = new RectangleF(x, centerY - size / 2, size * 1.5f, size);
                Fill(g, box, size / 2, Color.FromArgb(46, 54, 74));
                Arrow(g, box.X + box.Width * .3f, centerY, -1, Color.White);
                Arrow(g, box.Right - box.Width * .3f, centerY, 1, Color.White);
                return box.Width;
            }
            float textWidth = TextWidth(g, name, font);
            var key = new RectangleF(x, centerY - size / 2, Math.Max(size, textWidth + 12 * s * scale), size);
            Fill(g, key, 6 * s * scale, Color.FromArgb(46, 54, 74));
            if (Keyboard) Outline(g, key, 6 * s * scale, Color.FromArgb(70, 255, 255, 255), Math.Max(1, s));
            Draw(g, name, font, Color.White, key, AlignCenter);
            return key.Width;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var font in fonts.Values) font.Dispose();
                foreach (var image in bezelCache.Values) image.Dispose();
                foreach (var image in stateCache.Values) if (image != null) image.Dispose();
                foreach (var image in logoCache.Values) image.Dispose();
                if (backdrop != null) backdrop.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

// Tela inicial "GT Recomp Hub": barra lateral (Jogar, Conquistas, Configurações, Sobre, Sair), cartões do
// GT1 e do GT2 e descrição do jogo escolhido. Tudo acende em azul com o GT1 e em vermelho com o GT2.
// A arte (fundo, cartões, desenhos e emblemas) vem embutida no launcher; um arquivo com o mesmo nome em system\home
// (gt1-fundo.jpg, gt2-fundo.jpg, cartao-gtN.png, linhas-gtN.png, marca-gtN.png) substitui a
// arte embutida sem recompilar. Com um gt2-fundo.jpg, o fundo troca com transição ao mudar de jogo.
sealed partial class Launcher
{
    const int PadOptions = 4096;   // X no Xbox, quadrado no PlayStation
    int favoriteGame = 1;

    int selectedGt2Disc;

    void ShowGt2Discs()
    {
        ShowPage(0);
        pictureHome.OpenGt2Picker();
    }

    void ShowAchievements(int game)
    {
        ShowPage(2);
        tv.OpenAchievements(game);
    }

    sealed class HubHome : Control
    {
        const float VW = 1672, VH = 941;
        static readonly string[] MenuNames = { "Jogar", "Conquistas", "Configurações", "Sobre", "Sair" };
        static readonly float[] MenuY = { 270.9f, 347.7f, 424.5f, 501.3f, 578.1f };
        const float MenuHalfHeight = 33.9f, MenuLeft = 31f, MenuRightInset = 9.38f;
        static readonly Color Gt1 = Color.FromArgb(38, 132, 255), Gt2 = Color.FromArgb(232, 40, 52);
                static readonly string[] Years = { "1997", "1999" };
        static readonly string[] Texts = {
            "Gran Turismo marcou o início de uma nova era nos jogos de corrida, trazendo realismo, uma vasta seleção de " +
            "carros e a experiência definitiva de simulação no PlayStation®.",
            "Gran Turismo 2 ampliou a fórmula do original, com mais de 600 carros, provas de rali, novas pistas e os " +
            "discos Arcade e Simulação." };
        // carro símbolo de cada jogo: nome, detalhe e especificações (motor, potência, torque, peso, tração)
        static readonly string[] CarNames = { "TOYOTA SUPRA RZ", "SUZUKI ESCUDO" };
            static readonly string[] SpecLabels = { "MOTOR", "POTÊNCIA", "TORQUE", "PESO", "TRAÇÃO" };
        static readonly string[][] Specs = {
            new[] { "3.0 L I6 TWIN-TURBO", "276 hp", "44,0 kgfm", "1.510 kg", "TRASEIRA (FR)" },
            new[] { "2.5 L V6 TWIN-TURBO", "981 hp", "95,1 kgfm", "800 kg", "INTEGRAL (4WD)" } };
        // barras: potência até 1.000 hp, torque até 100 kgfm, peso até 2.000 kg
        static readonly float[][] SpecBars = { new[] { .276f, .44f, .755f }, new[] { .981f, .951f, .40f } };
        static readonly string[] CarCodesHub = { "JZA80", "PIKES PEAK '98" };
        // cartões: paralelogramos na arte de 1670×942 (topo esquerdo, topo direito, base direita, base esquerda)
        static readonly PointF[][] Cards = {
            new[] { new PointF(432, 238), new PointF(1024, 238), new PointF(903, 615), new PointF(306, 615) },
            new[] { new PointF(1050, 238), new PointF(1532, 238), new PointF(1455, 613), new PointF(940, 613) } };
        static readonly RectangleF[] CardArt = { new RectangleF(306, 238, 719, 378), new RectangleF(940, 238, 593, 376) };

        readonly Launcher owner;
        readonly Bitmap[] backgrounds = new Bitmap[2], cards = new Bitmap[2], logos = new Bitmap[2], lines = new Bitmap[2], brands = new Bitmap[2];
        readonly Bitmap[] scaledBackgrounds = new Bitmap[2];
        Size scaledSize;
        // fundo dinâmico: troca com transição suave ao mudar de jogo
        int fadeFrom = -1, fadeStart;
        const int FadeMs = 650;
        readonly Timer animation = new Timer { Interval = 33 };
        int selected, menu, hoverMenu = -1, hoverCard = -1, hoverHint = -1;
        internal bool IsGt2Selected { get { return selected == 1; } }
        bool started;
        string device = "Teclado e mouse";
        string toast;
        int toastUntil;
        Point mouseAnchor = Cursor.Position;
        int lastControllerInput;
        readonly Timer toastTimer = new Timer { Interval = 250 };
        readonly RectangleF[] hintAreas = new RectangleF[4];
        readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        float fontScale = -1;

        public HubHome(Launcher owner)
        {
            this.owner = owner;
            SetStyle(ControlStyles.Selectable | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            RefreshLanguage();
            for (int i = 0; i < 2; i++)
            {
                string tag = i == 0 ? "gt1" : "gt2";
                backgrounds[i] = LoadArt(tag + "-fundo.jpg");
                cards[i] = LoadArt("cartao-" + tag + ".png");
                lines[i] = LoadArt("linhas-" + tag + ".png");
                brands[i] = LoadArt("marca-" + tag + ".png");
                var logo = Assembly.GetExecutingAssembly().GetManifestResourceStream(i == 0 ? "GT1.Logo" : "GT2.Logo");
                if (logo != null) using (logo) using (var image = Image.FromStream(logo)) logos[i] = new Bitmap(image);
            }
            animation.Tick += delegate { Animate(); };
            toastTimer.Tick += delegate {
                if (toast != null && unchecked(Environment.TickCount - toastUntil) >= 0) { toast = null; toastTimer.Stop(); Invalidate(); }
            };
        }

        static Bitmap LoadArt(string name)
        {
            try
            {
                string file = Path.Combine(SystemFolder, "home", name);
                if (File.Exists(file))
                    using (var image = Image.FromFile(file)) return new Bitmap(image);
            }
            catch (Exception) { }
            var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("GT.Home." + name);
            if (stream == null) return null;
            using (stream)
            using (var image = Image.FromStream(stream)) return new Bitmap(image);
        }

        void Animate()
        {
            if (!Visible || view.Width < 2) return;
            Form form = FindForm();
            if (form != null && form.WindowState == FormWindowState.Minimized) return;
            int now = Environment.TickCount;
            if (fadeFrom >= 0)
            {
                if (unchecked(now - fadeStart) >= FadeMs) fadeFrom = -1;
                Invalidate();
                return;
            }
            animation.Stop();  // parado até a próxima troca de jogo
        }

        // ---- estado ------------------------------------------------------------------------------
        Color Accent { get { return selected == 0 ? Gt1 : Gt2; } }

        public void Device(string name, string model = null)
        {
            if (name != "Teclado e mouse")
            {
                mouseAnchor = Cursor.Position;
                lastControllerInput = Environment.TickCount;
            }
            if (name == device) return;
            device = name;
            // (sem balão com o nome do controle: os botões na tela já mostram qual é)
            Invalidate();
        }

        public void SelectGame(int index)
        {
            index = Math.Max(0, Math.Min(1, index));
            if (index == selected) return;
            if (backgrounds[1] != null)  // o fundo só troca quando o GT2 tiver um fundo próprio
            {
                fadeFrom = selected;
                fadeStart = Environment.TickCount;
                animation.Start();
            }
            selected = index;
            if (IsHandleCreated && !gt2Picker) AccessibilityNotifyClients(AccessibleEvents.Selection, 5 + selected);
            Invalidate();
        }

        void Toast(string text)
        {
            toast = text;
            toastUntil = Environment.TickCount + 3500;
            toastTimer.Start();
            Invalidate();
        }

        bool gt2Picker, confirmingGt2;
        int gt2Mode;

        public async void OpenGt2Picker()
        {
            SelectGame(1);
            gt2Mode = owner.selectedGt2Disc;
            gt2Picker = true;
            Focus();
            AccessibilityNotifyClients(AccessibleEvents.Reorder, -1);
            NotifyHomeFocus();
            Invalidate();
            await owner.RefreshInstalledDiscs();
        }

        void CloseGt2Picker()
        {
            gt2Picker = false;
            AccessibilityNotifyClients(AccessibleEvents.Reorder, -1);
            NotifyHomeFocus();
            Invalidate();
        }

        void PickGt2Mode(int mode)
        {
            if (gt2Mode == mode) return;
            gt2Mode = owner.selectedGt2Disc = mode;
            NotifyHomeFocus();
            owner.SaveTvPreferences();
            Invalidate();
        }

        static RectangleF Gt2ModeBounds(int mode)
        {
            return Pk(mode == 0 ? 78 : 978, 190, 868, 328);
        }



        async void StartGt2()
        {
            if (confirmingGt2 || owner.busy) return;
            confirmingGt2 = true;
            try
            {
                await owner.RefreshInstalledDiscs();
                if (IsDisposed || !gt2Picker || owner.busy) return;
                CloseGt2Picker();
                await owner.PrimaryAction(gt2Mode, discListFresh: true);
            }
            finally { confirmingGt2 = false; }
        }

        void MoveMenu(int step)
        {
            hoverMenu = -1;
            menu = (menu + step + MenuNames.Length) % MenuNames.Length;
            NotifyHomeFocus();
            Invalidate();
        }

        void OpenSettings()
        {
            owner.ShowPage(1);
        }

        internal void RestoreFocus()
        {
            hoverMenu = -1;
            Focus();
            NotifyHomeFocus();
            Invalidate();
        }

        async void ActivateMenu()
        {
            switch (menu)
            {
                case 0:
                    if (selected == 1) { OpenGt2Picker(); return; }
                    await owner.PrimaryAction();
                    break;
                case 1: owner.ShowAchievements(selected + 1); break;
                case 2: owner.ShowPage(1); break;
                case 3: owner.ShowPage(6); break;
                case 4: owner.Close(); break;
            }
        }

        void ToggleFavorite()
        {
            owner.favoriteGame = selected + 1;
            owner.SaveTvPreferences();
            Toast(selected == 0
                ? "Gran Turismo agora abre selecionado ao iniciar o launcher."
                : "Gran Turismo 2 agora abre selecionado ao iniciar o launcher.");
        }

        public void StartGame()
        {
            menu = 0;
            ActivateMenu();
        }

        // ---- controle -----------------------------------------------------------------------------
        public void Pad(int pressed)
        {
            if (hoverMenu >= 0) { hoverMenu = -1; Invalidate(); }
            if (gt2Picker)
            {
                if ((pressed & PadBack) != 0) CloseGt2Picker();
                else if ((pressed & PadConfirm) != 0) StartGt2();
                else if ((pressed & (PadLeft | PadUp)) != 0) PickGt2Mode(0);
                else if ((pressed & (PadRight | PadDown)) != 0) PickGt2Mode(1);
                return;
            }
            if (discImportFocused)
            {
                if ((pressed & PadConfirm) != 0) ImportFooterAction();
                else if ((pressed & PadBack) != 0) DismissDiscImport();
                else if ((pressed & (PadUp | PadDown | PadLeft | PadRight)) != 0)
                {
                    discImportFocused = false;
                    Invalidate();
                }
                return;
            }
            if ((pressed & PadUp) != 0) MoveMenu(-1);
            if ((pressed & PadDown) != 0) MoveMenu(1);
            if ((pressed & (PadLeft | PadPrevious | PadGamePrevious)) != 0) SelectGame(0);
            if ((pressed & (PadRight | PadNext | PadGameNext)) != 0) SelectGame(1);
            if ((pressed & PadConfirm) != 0) ActivateMenu();
            if ((pressed & PadBack) != 0) { menu = 0; NotifyHomeFocus(); Invalidate(); }
            if ((pressed & PadOptions) != 0) OpenSettings();
            if ((pressed & PadSettings) != 0) ToggleFavorite();
            if ((pressed & PadStart) != 0) StartGame();
        }

        // ---- teclado e mouse ----------------------------------------------------------------------
        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new HomeAccessibility(this);
        }

        void NotifyHomeFocus()
        {
            if (!IsHandleCreated || !Focused) return;
            int child = gt2Picker ? gt2Mode : menu;
            AccessibilityNotifyClients(AccessibleEvents.Focus, child);
        }

        sealed class HomeAccessibility : Control.ControlAccessibleObject
        {
            readonly HubHome home;
            readonly HomeAction[] actions = new HomeAction[9];

            public HomeAccessibility(HubHome home) : base(home)
            {
                this.home = home;
                for (int i = 0; i < actions.Length; i++) actions[i] = new HomeAction(home, this, i);
            }

            public override AccessibleRole Role { get { return AccessibleRole.Pane; } }
            public override int GetChildCount() { return home.gt2Picker ? 2 : 7; }
            public override AccessibleObject GetChild(int index)
            {
                if (index < 0 || index >= GetChildCount()) return null;
                return actions[home.gt2Picker ? 7 + index : index];
            }

            public override AccessibleObject GetFocused()
            {
                return home.Focused ? GetChild(home.gt2Picker ? home.gt2Mode : home.menu) : null;
            }

            public override AccessibleObject GetSelected()
            {
                return GetChild(home.gt2Picker ? home.gt2Mode : 5 + home.selected);
            }
        }

        sealed class HomeAction : AccessibleObject
        {
            readonly HubHome home;
            readonly AccessibleObject parent;
            readonly int index;

            public HomeAction(HubHome home, AccessibleObject parent, int index)
            {
                this.home = home;
                this.parent = parent;
                this.index = index;
            }

            public override AccessibleObject Parent { get { return parent; } }
            public override string Name
            {
                get
                {
                    if (index < 5) return Translate(MenuNames[index]);
                    if (index < 7) return index == 5 ? "Gran Turismo" : "Gran Turismo 2";
                    return Translate(index == 7 ? "Arcade" : "Simulação");
                }
            }
            public override AccessibleRole Role { get { return AccessibleRole.PushButton; } }
            public override string DefaultAction { get { return Translate(index < 5 || index >= 7 ? "Ativar" : "Selecionar"); } }
            public override AccessibleStates State
            {
                get
                {
                    if (!home.Visible || (index >= 7) != home.gt2Picker) return AccessibleStates.Invisible;
                    var state = AccessibleStates.Focusable;
                    if (index == (home.gt2Picker ? 7 + home.gt2Mode : home.menu) && home.Focused)
                        state |= AccessibleStates.Focused;
                    if (index >= 5)
                    {
                        state |= AccessibleStates.Selectable;
                        if (index == (home.gt2Picker ? 7 + home.gt2Mode : 5 + home.selected)) state |= AccessibleStates.Selected;
                    }
                    return state;
                }
            }

            public override Rectangle Bounds
            {
                get
                {
                    if ((State & AccessibleStates.Invisible) != 0 || !home.IsHandleCreated) return Rectangle.Empty;
                    RectangleF bounds;
                    if (index >= 7) bounds = Gt2ModeBounds(index - 7);
                    else
                    {
                        var corners = index < 5 ? home.MenuPlateCorners(index) : Cards[index - 5];
                        bounds = RectangleF.FromLTRB(corners.Min(p => p.X), corners.Min(p => p.Y),
                            corners.Max(p => p.X), corners.Max(p => p.Y));
                    }
                    var viewport = home.Viewport;
                    float scale = viewport.Width / VW;
                    return home.RectangleToScreen(Rectangle.Round(new RectangleF(
                        (viewport.X + bounds.X * scale) * home.stretchX,
                        (viewport.Y + bounds.Y * scale) * home.stretchY,
                        bounds.Width * scale * home.stretchX, bounds.Height * scale * home.stretchY)));
                }
            }

            public override void DoDefaultAction()
            {
                if ((State & AccessibleStates.Invisible) != 0 || home.IsDisposed) return;
                if (home.InvokeRequired) { home.BeginInvoke(new Action(DoDefaultAction)); return; }
                if (index < 5)
                {
                    home.menu = index;
                    home.RestoreFocus();
                    home.ActivateMenu();
                }
                else if (index < 7) home.SelectGame(index - 5);
                else
                {
                    home.PickGt2Mode(index - 7);
                    home.StartGt2();
                }
            }
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            return key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right || key == Keys.Enter ||
                key == Keys.Escape || (key == Keys.Tab && owner.discImportFinished && !gt2Picker) || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (hoverMenu >= 0) { hoverMenu = -1; Invalidate(); }
            Device("Teclado e mouse");
            if (gt2Picker)
            {
                switch (e.KeyCode)
                {
                    case Keys.Escape: CloseGt2Picker(); break;
                    case Keys.Enter: case Keys.Space: StartGt2(); break;
                    case Keys.Left: case Keys.Up: PickGt2Mode(0); break;
                    case Keys.Right: case Keys.Down: PickGt2Mode(1); break;
                }
                e.Handled = e.SuppressKeyPress = true;
                return;
            }
            if (e.KeyCode == Keys.Tab && owner.discImportFinished)
            {
                discImportFocused = !discImportFocused;
                Invalidate();
                e.Handled = e.SuppressKeyPress = true;
                return;
            }
            if (discImportFocused)
            {
                if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) ImportFooterAction();
                else if (e.KeyCode == Keys.Escape) DismissDiscImport();
                else
                {
                    discImportFocused = false;
                    Invalidate();
                }
                e.Handled = e.SuppressKeyPress = true;
                return;
            }
            switch (e.KeyCode)
            {
                case Keys.Up: MoveMenu(-1); break;
                case Keys.Down: MoveMenu(1); break;
                case Keys.Left: case Keys.PageUp: case Keys.D1: case Keys.NumPad1: SelectGame(0); break;
                case Keys.Right: case Keys.PageDown: case Keys.D2: case Keys.NumPad2: SelectGame(1); break;
                case Keys.Enter: case Keys.Space: ActivateMenu(); break;
                case Keys.Escape: menu = 0; NotifyHomeFocus(); Invalidate(); break;
                case Keys.O: OpenSettings(); break;
                case Keys.F: ToggleFavorite(); break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = e.SuppressKeyPress = true;
        }

        // A janela quase nunca é 16:9 exato (maximizada, ela perde a barra de título e a barra de tarefas).
        // A tela é alongada um pouco para encher a janela (no máximo 12% num sentido, imperceptível); só além
        // disso (ultrawide, 4:3) sobra uma borda escura. Nada é espelhado nem desfocado.
        const float MaxStretch = 1.12f;
        float stretchX = 1, stretchY = 1;

        RectangleF Viewport
        {
            get
            {
                float W = Math.Max(1, ClientSize.Width), H = Math.Max(1, ClientSize.Height);
                float aspect = W / H, art = VW / VH;
                stretchX = aspect > art ? Math.Min(aspect / art, MaxStretch) : 1;
                stretchY = aspect < art ? Math.Min(art / aspect, MaxStretch) : 1;
                float lw = W / stretchX, lh = H / stretchY;  // tamanho lógico, antes do alongamento
                float scale = Math.Min(lw / VW, lh / VH);
                float w = VW * scale, h = VH * scale;
                return new RectangleF((lw - w) / 2, (lh - h) / 2, w, h);
            }
        }

        // ponto da janela -> ponto lógico (desfaz o alongamento)
        Point Logical(Point p) { return new Point((int)Math.Round(p.X / stretchX), (int)Math.Round(p.Y / stretchY)); }

        PointF ToArt(Point p)
        {
            var view = Viewport;
            var q = Logical(p);
            return new PointF((q.X - view.X) * VW / view.Width, (q.Y - view.Y) * VH / view.Height);
        }

        static bool InPolygon(PointF[] poly, PointF p)
        {
            using (var path = new GraphicsPath())
            {
                path.AddPolygon(poly);
                return path.IsVisible(p);
            }
        }

        internal void RefreshLanguage()
        {
            AccessibleName = Translate("GT Recomp. Cima e baixo escolhem o menu, esquerda e direita escolhem o jogo, Enter confirma.");
            Invalidate();
        }

        PointF[] MenuPlateCorners(int index)
        {
            float top = MenuY[index] - MenuHalfHeight, bottom = MenuY[index] + MenuHalfHeight;
            return new[] {
                new PointF(MenuLeft, top), new PointF(SlabRight(top) - MenuRightInset, top),
                new PointF(SlabRight(bottom) - MenuRightInset, bottom), new PointF(MenuLeft, bottom)
            };
        }

        int MenuAt(PointF a)
        {
            for (int i = 0; i < MenuY.Length; i++)
            {
                if (Math.Abs(a.Y - MenuY[i]) > MenuHalfHeight || a.X < MenuLeft || a.X > SlabRight(a.Y) - MenuRightInset) continue;
                using (var plate = ChamferedPolygon(MenuPlateCorners(i), 6))
                    if (plate.IsVisible(P(a.X, a.Y))) return i;
            }
            return -1;
        }

        int CardAt(PointF a)
        {
            for (int i = 0; i < 2; i++) if (InPolygon(Cards[i], a)) return i;
            return -1;
        }

        int HintAt(Point p)
        {
            var q = Logical(p);
            for (int i = 0; i < hintAreas.Length; i++) if (hintAreas[i].Contains(q)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Point position = Cursor.Position;
            if (device != "Teclado e mouse" && unchecked((uint)(Environment.TickCount - lastControllerInput)) >= 500 &&
                (Math.Abs(position.X - mouseAnchor.X) >= 20 || Math.Abs(position.Y - mouseAnchor.Y) >= 20))
                Device("Teclado e mouse");
            PointF a = ToArt(e.Location);
            if (gt2Picker)
            {
                if (Gt2ModeBounds(0).Contains(a)) PickGt2Mode(0);
                else if (Gt2ModeBounds(1).Contains(a)) PickGt2Mode(1);
                return;
            }
            int item = MenuAt(a), card = CardAt(a), hint = HintAt(e.Location);
            bool importAction = owner.discImportFinished && discImportAction.Contains(Logical(e.Location));
            Cursor = item >= 0 || card >= 0 || hint >= 0 || importAction ? Cursors.Hand : Cursors.Default;
            bool changed = false;
            if (item != hoverMenu) { hoverMenu = item; changed = true; }
            if (card != hoverCard) { hoverCard = card; changed = true; }
            if (hint != hoverHint) { hoverHint = hint; changed = true; }
            if (changed) Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverMenu == -1 && hoverCard == -1 && hoverHint == -1) return;
            hoverMenu = hoverCard = hoverHint = -1;
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            Device("Teclado e mouse");
            Focus();
            PointF a = ToArt(e.Location);
            if (gt2Picker)
            {
                if (Gt2ModeBounds(0).Contains(a)) { PickGt2Mode(0); StartGt2(); }
                else if (Gt2ModeBounds(1).Contains(a)) { PickGt2Mode(1); StartGt2(); }
                return;
            }
            int item = MenuAt(a), card = CardAt(a), hint = HintAt(e.Location);
            if (owner.discImportFinished && discImportAction.Contains(Logical(e.Location)))
            {
                ImportFooterAction();
            }
            else if (item >= 0) { discImportFocused = false; menu = item; NotifyHomeFocus(); ActivateMenu(); }
            else if (card >= 0) SelectGame(card);
            else if (hint == 0) ActivateMenu();
            else if (hint == 1) { menu = 0; Invalidate(); }
            else if (hint == 2) OpenSettings();
            else if (hint == 3) ToggleFavorite();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (!gt2Picker && e.Button == MouseButtons.Left && CardAt(ToArt(e.Location)) >= 0) StartGame();
        }

        // ---- desenho ------------------------------------------------------------------------------
        RectangleF view;
        float k;  // pixels da tela por pixel da arte

        PointF P(float x, float y) { return new PointF(view.X + x * k, view.Y + y * k); }
        RectangleF R(float x, float y, float w, float h) { return new RectangleF(view.X + x * k, view.Y + y * k, w * k, h * k); }
        PointF[] Poly(params float[] xy)
        {
            var points = new PointF[xy.Length / 2];
            for (int i = 0; i < points.Length; i++) points[i] = P(xy[i * 2], xy[i * 2 + 1]);
            return points;
        }
        PointF[] Poly(PointF[] art) { return art.Select(p => P(p.X, p.Y)).ToArray(); }

        static readonly System.Drawing.Text.PrivateFontCollection hubFonts = new System.Drawing.Text.PrivateFontCollection();
        static FontFamily techSemi, techBold, textMedium, textSemi;
        static bool hubFontsReady;

        static void PrepareHubFonts()
        {
            if (hubFontsReady) return;
            hubFontsReady = true;
            foreach (string key in new[] { "GT.Font.Oxanium.SemiBold", "GT.Font.Oxanium.Bold", "GT.Font.Rajdhani.Medium", "GT.Font.Rajdhani.SemiBold" })
            {
                try
                {
                    using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(key))
                    {
                        if (stream == null) continue;
                        var data = new byte[stream.Length];
                        stream.Read(data, 0, data.Length);
                        IntPtr memory = System.Runtime.InteropServices.Marshal.AllocCoTaskMem(data.Length);  // fica alocada enquanto o launcher roda
                        System.Runtime.InteropServices.Marshal.Copy(data, 0, memory, data.Length);
                        hubFonts.AddMemoryFont(memory, data.Length);
                    }
                }
                catch (Exception) { }
            }
            Func<string, FontFamily> find = name => {
                try { foreach (var family in hubFonts.Families) if (family.Name == name) return family; }
                catch (Exception) { }
                return null;
            };
            techSemi = UsableFamily(find("Oxanium SemiBold"), "Oxanium SemiBold", FontStyle.Regular);
            techBold = UsableFamily(find("Oxanium"), "Oxanium", FontStyle.Bold);
            textMedium = UsableFamily(find("Rajdhani Medium"), "Rajdhani Medium", FontStyle.Regular);
            textSemi = UsableFamily(find("Rajdhani SemiBold"), "Rajdhani SemiBold", FontStyle.Regular);
        }

        Font GetFont(string family, float px, FontStyle style)
        {
            if (Math.Abs(fontScale - k) > .001f)
            {
                foreach (var f in fonts.Values) f.Dispose();
                fonts.Clear();
                fontScale = k;
            }
            string key = family + "|" + px + "|" + (int)style;
            Font font;
            if (fonts.TryGetValue(key, out font)) return font;
            PrepareFonts();
            PrepareHubFonts();
            float size = Math.Max(8, px * k);
            FontFamily hub = family == "@tech" ? techSemi : family == "@techbold" ? techBold : family == "@text" ? textMedium : family == "@textsemi" ? textSemi : null;
            if (family.StartsWith("@t") && family != "@title")
            {
                font = hub != null ? new Font(hub, size, family == "@techbold" ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel)
                    : new Font(semiFamily, size, family == "@techbold" ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            }
            else if (family == "@bold" && titleBold != null) font = new Font(titleBold, size, FontStyle.Bold, GraphicsUnit.Pixel);
            else if (family == "@title" && titleSemibold != null) font = new Font(titleSemibold, size, FontStyle.Regular, GraphicsUnit.Pixel);
            else font = new Font(family == "@semi" ? semiFamily : family == "@body" ? bodyFamily : "Segoe UI", size,
                family == "@bold" || family == "@title" ? FontStyle.Bold : style, GraphicsUnit.Pixel);
            fonts.Add(key, font);
            return font;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (!started)
            {
                started = true;
                selected = Math.Max(0, Math.Min(1, owner.favoriteGame - 1));
            }
            Graphics g = e.Graphics;
            g.Clear(Color.FromArgb(3, 5, 9));
            view = Viewport;
            if (view.Width < 2 || view.Height < 2) return;
            k = view.Width / VW;
            g.ScaleTransform(stretchX, stretchY);
            PaintBackground(g);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            PaintSeams(g);
            PaintCards(g);
            PaintDescription(g);
            PaintHints(g);
            PaintSidebar(g);
            if (gt2Picker) PaintGt2Picker(g);
            PaintToast(g);
        }

        // ---- escolha do disco do GT2 (Arcade / Simulação) -------------------------------------------
        // Desenhada sobre a tela inicial, ocupando a área toda: fundo escuro com zebra vermelha e branca,
        // o logotipo GT, dois cartões grandes (o escolhido acende em vermelho).
        // As medidas seguem a arte de referência (1916 x 821), centrada na área da tela inicial.
        const float PS = VW / 1916f, PY = (VH - 821 * VW / 1916f) / 2;
        static RectangleF Pk(float x, float y, float w, float h) { return new RectangleF(x * PS, PY + y * PS, w * PS, h * PS); }
        RectangleF PR(float x, float y, float w, float h) { var a = Pk(x, y, w, h); return R(a.X, a.Y, a.Width, a.Height); }
        PointF PP(float x, float y) { return P(x * PS, PY + y * PS); }

        static GraphicsPath Rounded(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // texto em itálico (inclinado), como nos títulos da arte
        void Italic(Graphics g, string text, Font font, Brush brush, PointF at, float lean = .2f)
        {
            var saved = g.Save();
            g.TranslateTransform(at.X, at.Y + font.Size, MatrixOrder.Prepend);
            g.MultiplyTransform(new Matrix(1, 0, -lean, 1, 0, 0));
            g.DrawString(text, font, brush, 0, -font.Size, StringFormat.GenericTypographic);
            g.Restore(saved);
        }

        void PaintGt2Picker(Graphics g)
        {
            // fundo
            using (var shade = new LinearGradientBrush(view, Color.FromArgb(255, 16, 17, 20), Color.FromArgb(255, 6, 7, 9), LinearGradientMode.Vertical))
                g.FillRectangle(shade, view);
            using (var stripe = new Pen(Color.FromArgb(14, 255, 255, 255), Math.Max(1, 2 * k)))
            {
                var keep = g.Clip;
                g.SetClip(PR(1250, -60, 760, 300));
                for (float x = 1250; x < 2100; x += 18) g.DrawLine(stripe, PP(x, -60), PP(x - 300, 300));
                g.Clip = keep;
            }
            // brilho vermelho do lado esquerdo, embaixo
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(PR(-500, 560, 1300, 420));
                using (var glow = new PathGradientBrush(path))
                {
                    glow.CenterColor = Color.FromArgb(60, 160, 18, 26);
                    glow.SurroundColors = new[] { Color.FromArgb(0, 160, 18, 26) };
                    g.FillPath(glow, path);
                }
            }
            // pista: asfalto, a linha da estrada e a zebra no canto direito
            using (var line = new Pen(Color.FromArgb(55, 150, 150, 160), Math.Max(1, 2.5f * k)))
                g.DrawBezier(line, PP(1520, 560), PP(1600, 610), PP(1380, 600), PP(1180, 700));
            // zebra: um arco que entra pelo canto de baixo, com as peças afinando ao longe
            const int pieces = 14;
            Func<float, float, PointF> curb = (t, r) =>
            {
                double ang = .42 + t * .9;
                return PP(2060 - (float)(Math.Cos(ang) * r), 1290 - (float)(Math.Sin(ang) * r));
            };
            for (int i = 0; i < pieces; i++)
            {
                float t0 = i / (float)pieces, t1 = (i + 1) / (float)pieces;
                float w0 = 120 - 75 * t0, w1 = 120 - 75 * t1;
                var piece = new[] { curb(t0, 800), curb(t1, 800), curb(t1, 800 - w1), curb(t0, 800 - w0) };
                int alpha = (int)(190 - 120 * t0);
                using (var b = new SolidBrush(i % 2 == 0 ? Color.FromArgb(alpha, 168, 26, 32) : Color.FromArgb(alpha, 196, 196, 200))) g.FillPolygon(b, piece);
            }

            // cabeçalho: logotipo GT, título e a linha vermelha
            var logo = Hero.Logo2;
            if (logo != null)
                g.DrawImage(logo, PR(104, 50, 150, 80), new RectangleF(55, 50, 885, 450), GraphicsUnit.Pixel);
            var title = GetFont("@bold", 66 * PS, FontStyle.Bold);
            Italic(g, "Gran Turismo 2", title, Brushes.White, PP(282, 46));
            using (var red = new LinearGradientBrush(PR(885, 92, 1000, 4), Color.FromArgb(230, Gt2), Color.FromArgb(0, Gt2), LinearGradientMode.Horizontal))
                g.FillRectangle(red, PR(885, 93, 1000, 3));

            var heading = GetFont("@bold", 68 * PS, FontStyle.Bold);
            var sub = GetFont("@text", 33 * PS, FontStyle.Regular);
            var info = GetFont("@textsemi", 30 * PS, FontStyle.Regular);
            for (int mode = 0; mode < 2; mode++)
            {
                RectangleF art = Gt2ModeBounds(mode);
                var card = R(art.X, art.Y, art.Width, art.Height);
                float ox = mode == 0 ? 78 : 978;
                bool on = mode == gt2Mode;
                using (var shape = Rounded(card, 12 * k))
                {
                    if (on)
                        for (int i = 4; i >= 1; i--)
                            using (var glow = new Pen(Color.FromArgb(28, Gt2), i * 7 * k)) g.DrawPath(glow, shape);
                    using (var fill = new LinearGradientBrush(card, on ? Color.FromArgb(92, 14, 20) : Color.FromArgb(26, 30, 36),
                        on ? Color.FromArgb(24, 8, 10) : Color.FromArgb(14, 16, 20), LinearGradientMode.ForwardDiagonal))
                        g.FillPath(fill, shape);
                    var keep = g.Clip;
                    g.SetClip(shape, CombineMode.Intersect);
                    if (mode == 0) PaintFlag(g, ox, on); else PaintWheel(g, ox, on);
                    g.Clip = keep;
                    using (var edge = new Pen(on ? Gt2 : Color.FromArgb(58, 64, 74), (on ? 3 : 2) * k)) g.DrawPath(edge, shape);
                }
                Italic(g, Translate(mode == 0 ? "Arcade" : "Simulação"), heading, Brushes.White, PP(ox + 62, 236), .17f);
                using (var muted = new SolidBrush(Color.FromArgb(206, 210, 218)))
                    g.DrawString(Translate(mode == 0 ? "Corrida rápida e Time Trial" : "Carreira, licenças e garagem"), sub, muted, PP(ox + 58, 326));
                Color bar = on ? Gt2 : Color.FromArgb(120, 128, 140);
                using (var solid = new SolidBrush(bar)) g.FillRectangle(solid, PR(ox + 60, 396, 106, 5));
                using (var fade = new LinearGradientBrush(PR(ox + 166, 396, 90, 5), Color.FromArgb(120, bar), Color.FromArgb(0, bar), LinearGradientMode.Horizontal))
                    g.FillRectangle(fade, PR(ox + 166, 396, 90, 5));
                bool present = File.Exists(owner.installedDiscs[mode + 1]);
                using (var pen = new Pen(Color.FromArgb(220, 224, 230), 2.2f * k))
                using (var icon = Rounded(PR(ox + 61, 438, 44, 30), 7 * k))
                {
                    g.DrawPath(pen, icon);
                    g.DrawLine(pen, PP(ox + 61, 456), PP(ox + 105, 456));
                    using (var dot = new SolidBrush(Color.FromArgb(220, 224, 230))) g.FillEllipse(dot, PR(ox + 92, 459, 6, 6));
                }
                using (var text = new SolidBrush(present ? Color.White : Color.FromArgb(255, 120, 120)))
                    g.DrawString(Translate(present ? "Disco disponível" : "Disco ausente"), info, text, PP(ox + 122, 436));
            }

            // dicas com os botões do aparelho em uso (controle PlayStation, Xbox, genérico ou teclado),
            // como na barra de baixo da tela inicial
            var hint = GetFont("@textsemi", 30 * PS, FontStyle.Regular);
            float hx = 92 * PS, hy = PY + 592 * PS;
            using (var muted = new SolidBrush(Color.FromArgb(206, 212, 222)))
            using (var divider = new Pen(Color.FromArgb(110, 200, 210, 225), Math.Max(1, 1.3f * k)))
            {
                bool pad = device.StartsWith("Controle");
                string[] labels = { "Selecionar", "Jogar", "Voltar" };
                for (int i = 0; i < 3; i++)
                {
                    float glyph;
                    if (i == 0)
                    {
                        // esquerda e direita: o direcional no controle, as setas no teclado
                        string arrows = pad ? "◀ ▶" : "← →";
                        var size = g.MeasureString(arrows, hint);
                        g.DrawString(arrows, hint, Brushes.White, P(hx, 0).X, P(0, hy).Y - size.Height / 2);
                        glyph = size.Width / k;
                    }
                    else glyph = PaintGlyph(g, i == 1 ? PadConfirm : PadBack, hx, hy);
                    var text = g.MeasureString(Translate(labels[i]), hint);
                    g.DrawString(Translate(labels[i]), hint, muted, P(hx + glyph + 12, 0).X, P(0, hy).Y - text.Height / 2);
                    hx += glyph + 12 + text.Width / k + 24;
                    if (i < 2)
                    {
                        g.DrawLine(divider, P(hx, hy - 13), P(hx, hy + 13));
                        hx += 26;
                    }
                }
            }
        }

        // bandeira quadriculada ondulando, no lado direito do cartão Arcade
        void PaintFlag(Graphics g, float ox, bool on)
        {
            const int cols = 9, rows = 7;
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    if ((r + c) % 2 == 1) continue;
                    Func<int, int, PointF> at = (cc, rr) =>
                    {
                        float u = cc / (float)cols, v = rr / (float)rows;
                        float x = ox + 470 + u * 440 + v * 120;
                        float y = 170 + v * 330 - u * 180 + (float)Math.Sin(u * 5.5 + v * 2) * 26;
                        return PP(x, y);
                    };
                    var cell = new[] { at(c, r), at(c + 1, r), at(c + 1, r + 1), at(c, r + 1) };
                    float u0 = c / (float)cols;
                    int alpha = (int)(170 * u0 * u0 + 10);
                    using (var b = new SolidBrush(Color.FromArgb(on ? alpha : alpha / 2, 230, 214, 214))) g.FillPolygon(b, cell);
                }
        }

        // volante e conta-giros, no lado direito do cartão Simulação
        void PaintWheel(Graphics g, float ox, bool on)
        {
            int a = on ? 150 : 110;
            using (var rim = new Pen(Color.FromArgb(a, 70, 74, 82), 26 * PS * k))
            using (var hub = new SolidBrush(Color.FromArgb(a, 34, 36, 42)))
            using (var thin = new Pen(Color.FromArgb(a, 120, 124, 132), 2 * k))
            {
                g.DrawEllipse(rim, PR(ox + 580, 210, 360, 360));
                g.FillEllipse(hub, PR(ox + 700, 370, 130, 120));
                g.DrawLine(rim, PP(ox + 600, 420), PP(ox + 705, 420));
                g.DrawLine(rim, PP(ox + 765, 480), PP(ox + 765, 560));
                g.DrawEllipse(thin, PR(ox + 700, 230, 190, 190));
                for (int i = 0; i < 9; i++)
                {
                    double t = Math.PI * (.85 + i * .16);
                    var c = PP(ox + 795, 325);
                    float r1 = 85 * PS * k, r2 = 70 * PS * k;
                    g.DrawLine(thin, c.X + (float)Math.Cos(t) * r1, c.Y + (float)Math.Sin(t) * r1, c.X + (float)Math.Cos(t) * r2, c.Y + (float)Math.Sin(t) * r2);
                }
                using (var needle = new Pen(Color.FromArgb(a, Gt2), 2.5f * k)) g.DrawLine(needle, PP(ox + 795, 325), PP(ox + 850, 300));
            }
        }

        // fora da arte (só quando a janela é bem mais larga ou alta que 16:9): o tom escuro das bordas da arte
        void PaintSeams(Graphics g)
        {
            float lw = ClientSize.Width / stretchX, lh = ClientSize.Height / stretchY;
            using (var dark = new SolidBrush(Color.FromArgb(3, 5, 9)))
            {
                if (view.X > 0) g.FillRectangle(dark, 0, 0, view.X, lh);
                if (view.Right < lw) g.FillRectangle(dark, view.Right, 0, lw - view.Right, lh);
                if (view.Y > 0) g.FillRectangle(dark, 0, 0, lw, view.Y);
                if (view.Bottom < lh) g.FillRectangle(dark, 0, view.Bottom, lw, lh - view.Bottom);
            }
        }

        Bitmap ScaledBackground(int game, Rectangle area)
        {
            if (scaledSize != area.Size)
            {
                for (int i = 0; i < 2; i++) if (scaledBackgrounds[i] != null) { scaledBackgrounds[i].Dispose(); scaledBackgrounds[i] = null; }
                scaledSize = area.Size;
            }
            Bitmap art = backgrounds[game] ?? backgrounds[0];
            if (art == null) return null;
            if (scaledBackgrounds[game] == null)
            {
                scaledBackgrounds[game] = new Bitmap(area.Width, area.Height);
                using (var sg = Graphics.FromImage(scaledBackgrounds[game]))
                {
                    sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    sg.DrawImage(art, new Rectangle(0, 0, area.Width, area.Height));
                }
            }
            return scaledBackgrounds[game];
        }

        void PaintBackground(Graphics g)
        {
            var area = Rectangle.Round(view);
            Bitmap current = ScaledBackground(selected, area);
            if (current == null) return;
            float t = fadeFrom < 0 ? 1 : Math.Min(1, unchecked(Environment.TickCount - fadeStart) / (float)FadeMs);
            if (t >= 1) { g.DrawImageUnscaled(current, area.X, area.Y); return; }
            Bitmap before = ScaledBackground(fadeFrom, area);
            if (before != null) g.DrawImageUnscaled(before, area.X, area.Y);
            t = t * t * (3 - 2 * t);  // suaviza o começo e o fim
            float zoom = 1 + .045f * (1 - t);  // o fundo novo chega com um leve avanço de câmera
            var pushed = new RectangleF(area.X - area.Width * (zoom - 1) / 2, area.Y - area.Height * (zoom - 1) / 2, area.Width * zoom, area.Height * zoom);
            var state = g.Save();
            g.SetClip(area);
            g.InterpolationMode = InterpolationMode.Bilinear;
            DrawFaded(g, current, pushed, t);
            g.Restore(state);
        }

        static void DrawFaded(Graphics g, Image image, RectangleF target, float alpha, RectangleF? source = null)
        {
            using (var attributes = new System.Drawing.Imaging.ImageAttributes())
            {
                attributes.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = Math.Max(0, Math.Min(1, alpha)) });
                RectangleF from = source ?? new RectangleF(0, 0, image.Width, image.Height);
                var dest = new[] { target.Location, new PointF(target.Right, target.Top), new PointF(target.Left, target.Bottom) };
                g.DrawImage(image, dest, from, GraphicsUnit.Pixel, attributes);
            }
        }

        // ---- menu lateral ---------------------------------------------------------------------------
        static float SlabRight(float y) { return 336f - .295f * (y - 228f); }

        void PaintSidebar(Graphics g)
        {
            const float Icon = 71, Left = 114;
            const float RailLeft = 22f, RailPad = 9f;
            float railTop = MenuY[0] - MenuHalfHeight - RailPad;
            float railBottom = MenuY[MenuY.Length - 1] + MenuHalfHeight + RailPad;
            var railCorners = new[] {
                new PointF(RailLeft, railTop), new PointF(SlabRight(railTop), railTop),
                new PointF(SlabRight(railBottom), railBottom), new PointF(RailLeft, railBottom)
            };
            using (var rail = ChamferedPolygon(railCorners, 8))
            using (var backing = new LinearGradientBrush(P(RailLeft, railTop), P(RailLeft, railBottom),
                Color.FromArgb(248, 14, 16, 21), Color.FromArgb(252, 7, 9, 13)))
            using (var railCarbon = new HatchBrush(HatchStyle.DarkDownwardDiagonal, Color.FromArgb(14, 255, 255, 255), Color.Transparent))
            using (var railEdge = new Pen(Color.FromArgb(68, 130, 142, 162), Math.Max(1, 1.15f * k)) { LineJoin = LineJoin.Miter })
            {
                g.FillPath(backing, rail);
                g.FillPath(railCarbon, rail);
                g.DrawPath(railEdge, rail);
            }
            for (int i = 0; i < MenuNames.Length; i++)
            {
                float y = MenuY[i], top = y - MenuHalfHeight, bottom = y + MenuHalfHeight;
                bool on = i == (hoverMenu >= 0 ? hoverMenu : menu);
                bool retainedFocus = i == menu;
                string label = Translate(MenuNames[i]);
                float textLeft = Left;
                float textRight = SlabRight(y + 12) - MenuRightInset - 9;
                float px = 23;
                float width = SpacedWidth(g, label, "@textsemi", px, 0f) / stretchX;
                if (width > textRight - textLeft) textLeft = Math.Max(98, textRight - width);
                while (px > 14 && SpacedWidth(g, label, "@textsemi", px, 0f) / stretchX > textRight - textLeft)
                    px -= .5f;
                float rightTop = SlabRight(top) - MenuRightInset;
                var corners = MenuPlateCorners(i);
                using (var plate = ChamferedPolygon(corners, 6))
                {
                    if (on)
                    {
                        for (int glow = 2; glow >= 1; glow--)
                            using (var gp = new Pen(Color.FromArgb(glow == 2 ? 24 : 48, Accent), (glow * 5.5f + 2) * k) { LineJoin = LineJoin.Miter })
                                g.DrawPath(gp, plate);
                    }
                    var stateClip = g.Save();
                    g.SetClip(plate, CombineMode.Intersect);
                    if (on)
                    {
                        using (var fill = new LinearGradientBrush(P(MenuLeft, y), P(rightTop, y),
                            Mix(Color.FromArgb(20, 23, 30), Accent, .43f), Mix(Color.FromArgb(14, 16, 22), Accent, .27f)))
                            g.FillPath(fill, plate);
                    }
                    else
                    {
                        using (var fill = new LinearGradientBrush(P(MenuLeft, top), P(MenuLeft, bottom),
                            Color.FromArgb(28, 31, 38), Color.FromArgb(12, 14, 18)))
                            g.FillPath(fill, plate);
                    }
                    using (var carbon = new HatchBrush(HatchStyle.DarkDownwardDiagonal,
                        Color.FromArgb(on ? 24 : 16, 255, 255, 255), Color.Transparent))
                        g.FillPath(carbon, plate);
                    // filete superior metálico discreto
                    using (var sheen = new Pen(Color.FromArgb(on ? 95 : 40, 225, 234, 248), Math.Max(1, 1.1f * k)))
                        g.DrawLine(sheen, P(MenuLeft + 8, top + 1.2f), P(rightTop - 8, top + 1.2f));
                    // barra vertical neon na borda esquerda (identidade GT Hub)
                    float barW = on ? 6f : 3.2f;
                    using (var bar = new SolidBrush(on ? Accent : Color.FromArgb(95, Accent)))
                        g.FillRectangle(bar, R(MenuLeft, top, barW, bottom - top));
                    if (on)
                        using (var core = new SolidBrush(Mix(Accent, Color.White, .42f)))
                            g.FillRectangle(core, R(MenuLeft, top + 8, 2.2f, bottom - top - 16));
                    g.Restore(stateClip);

                    Color rim = on ? Mix(Accent, Color.White, .25f) : retainedFocus ? Mix(Accent, Color.FromArgb(84, 92, 106), .45f) : Color.FromArgb(84, 92, 106);
                    using (var edge = new Pen(rim, Math.Max(1, (on ? 1.85f : 1.15f) * k)) { LineJoin = LineJoin.Miter })
                        g.DrawPath(edge, plate);
                }

                Color ink = on ? Color.White : Color.FromArgb(218, 222, 230);
                var state = Unstretched(g, Icon, y);
                PaintIcon(g, i, Icon, y, on ? Mix(Color.White, Accent, .12f) : ink, .74f);
                g.Restore(state);
                state = Unstretched(g, textLeft, y);
                SpacedText(g, label, "@textsemi", px, textLeft, y, ink, 0f);
                g.Restore(state);
            }
        }

        // desfaz o alongamento da janela em volta de um ponto da arte (o desenho fica na proporção certa,
        // ancorado no mesmo lugar)
        GraphicsState Unstretched(Graphics g, float x, float y)
        {
            var state = g.Save();
            var anchor = P(x, y);
            g.TranslateTransform(anchor.X, anchor.Y);
            g.ScaleTransform(1 / stretchX, 1 / stretchY);
            g.TranslateTransform(-anchor.X, -anchor.Y);
            return state;
        }

        // texto com espaço entre as letras, centralizado na vertical em y; devolve a largura na arte
        float SpacedText(Graphics g, string text, string family, float px, float x, float cy, Color color, float spacing)
        {
            var font = GetFont(family, px, FontStyle.Regular);
            using (var format = StringFormat.GenericTypographic)
            using (var brush = new SolidBrush(color))
            {
                float height = font.GetHeight(g);
                float pos = P(x, 0).X, top = P(0, cy).Y - height / 2;
                float spaceW = font.Size * .34f;
                foreach (char c in text)
                {
                    if (c == ' ') { pos += spaceW + spacing * k; continue; }
                    string ch = c.ToString();
                    g.DrawString(ch, font, brush, pos, top, format);
                    pos += g.MeasureString(ch, font, 10000, format).Width + spacing * k;
                }
                return (pos - P(x, 0).X) / k - spacing;
            }
        }

        float SpacedWidth(Graphics g, string text, string family, float px, float spacing)
        {
            var font = GetFont(family, px, FontStyle.Regular);
            float width = 0;
            float spaceW = font.Size * .34f / k;
            using (var format = StringFormat.GenericTypographic)
                foreach (char c in text) width += (c == ' ' ? spaceW : g.MeasureString(c.ToString(), font, 10000, format).Width / k) + spacing;
            return width - spacing;
        }

        // polígono com cantos chanfrados a 45° (botões de carbono no padrão GT Hub)
        GraphicsPath ChamferedPolygon(PointF[] art, float cut)
        {
            var pts = Poly(art);
            float r = cut * k;
            var path = new GraphicsPath();
            int n = pts.Length;
            Func<PointF, PointF, float, PointF> toward = (a, b, d) => {
                float dx = b.X - a.X, dy = b.Y - a.Y, len = (float)Math.Sqrt(dx * dx + dy * dy);
                float t = len < 1e-3f ? 0 : Math.Min(.5f, d / len);
                return new PointF(a.X + dx * t, a.Y + dy * t);
            };
            var verts = new List<PointF>(n * 2);
            for (int i = 0; i < n; i++)
            {
                PointF prev = pts[(i + n - 1) % n], cur = pts[i], next = pts[(i + 1) % n];
                verts.Add(toward(cur, prev, r));
                verts.Add(toward(cur, next, r));
            }
            path.AddPolygon(verts.ToArray());
            return path;
        }

        // polígono com cantos arredondados (cartões e botões)
        GraphicsPath RoundedPolygon(PointF[] art, float radius)
        {
            var pts = Poly(art);
            float r = radius * k;
            var path = new GraphicsPath();
            int n = pts.Length;
            Func<PointF, PointF, float, PointF> toward = (a, b, d) => {
                float dx = b.X - a.X, dy = b.Y - a.Y, len = (float)Math.Sqrt(dx * dx + dy * dy);
                float t = len < 1e-3f ? 0 : Math.Min(.5f, d / len);
                return new PointF(a.X + dx * t, a.Y + dy * t);
            };
            path.StartFigure();
            for (int i = 0; i < n; i++)
            {
                PointF prev = pts[(i + n - 1) % n], cur = pts[i], next = pts[(i + 1) % n];
                PointF start = toward(cur, prev, r), end = toward(cur, next, r);
                path.AddBezier(start, new PointF((start.X + cur.X * 2) / 3, (start.Y + cur.Y * 2) / 3),
                    new PointF((end.X + cur.X * 2) / 3, (end.Y + cur.Y * 2) / 3), end);
            }
            path.CloseFigure();
            return path;
        }

        void PaintIcon(Graphics g, int which, float cx, float cy, Color color, float scale = 1)
        {
            var saved = g.Save();
            // ícones desenhados no tamanho 1 em volta de (cx, cy); a escala reduz em torno do centro
            g.TranslateTransform(P(cx, cy).X, P(cx, cy).Y);
            g.ScaleTransform(scale, scale);
            g.TranslateTransform(-P(cx, cy).X, -P(cx, cy).Y);
            try { PaintIconShape(g, which, cx, cy, color); }
            finally { g.Restore(saved); }
        }

        void PaintIconShape(Graphics g, int which, float cx, float cy, Color color)
        {
            using (var brush = new SolidBrush(color))
            using (var pen = new Pen(color, Math.Max(1.5f, 2.6f * k)) { LineJoin = LineJoin.Round })
            {
                switch (which)
                {
                    case 0:  // bandeira quadriculada
                        for (int row = 0; row < 3; row++)
                            for (int col = 0; col < 4; col++)
                            {
                                if ((row + col) % 2 == 1) continue;
                                float x = cx - 17 + col * 8.5f - row * 3, y = cy - 10 + row * 7 + (float)Math.Sin(col * 1.2) * 2;
                                g.FillPolygon(brush, Poly(x, y, x + 8.5f, y, x + 6, y + 7, x - 2.5f, y + 7));
                            }
                        break;
                    case 1:  // troféu
                        g.FillPolygon(brush, Poly(cx - 12, cy - 15, cx + 12, cy - 15, cx + 10, cy - 2, cx + 4, cy + 4, cx - 4, cy + 4, cx - 10, cy - 2));
                        g.DrawArc(pen, R(cx - 19, cy - 13, 10, 11), 90, 180);
                        g.DrawArc(pen, R(cx + 9, cy - 13, 10, 11), 270, 180);
                        g.FillRectangle(brush, R(cx - 2.5f, cy + 3, 5, 7));
                        g.FillPolygon(brush, Poly(cx - 10, cy + 10, cx + 10, cy + 10, cx + 11, cy + 15, cx - 11, cy + 15));
                        break;
                    case 2:  // engrenagem
                    {
                        var teeth = new List<PointF>();
                        for (int t = 0; t < 32; t++)
                        {
                            double angle = t * Math.PI * 2 / 32;
                            float r = (t / 2) % 2 == 0 ? 17 : 12.5f;
                            teeth.Add(P(cx + (float)Math.Cos(angle) * r, cy + (float)Math.Sin(angle) * r));
                        }
                        g.FillPolygon(brush, teeth.ToArray());
                        using (var hole = new SolidBrush(Color.FromArgb(3, 5, 9)))
                            g.FillEllipse(hole, R(cx - 6, cy - 6, 12, 12));
                        break;
                    }
                    case 3:  // informação
                        g.DrawEllipse(pen, R(cx - 15, cy - 15, 30, 30));
                        g.FillEllipse(brush, R(cx - 2.2f, cy - 9.5f, 4.4f, 4.4f));
                        g.FillRectangle(brush, R(cx - 2, cy - 3, 4, 12));
                        break;
                    case 4:  // sair
                        g.DrawLines(pen, Poly(cx + 4, cy - 9, cx + 4, cy - 14, cx - 13, cy - 14, cx - 13, cy + 14, cx + 4, cy + 14, cx + 4, cy + 9));
                        g.DrawLine(pen, P(cx - 4, cy), P(cx + 15, cy));
                        g.DrawLines(pen, Poly(cx + 9, cy - 6, cx + 15, cy, cx + 9, cy + 6));
                        break;
                }
            }
        }

        // ---- cartões dos jogos -------------------------------------------------------------------
        void PaintCards(Graphics g)
        {
            // sombra escura em volta dos dois: esconde o brilho que a arte original tem em volta dos cartões
            for (int i = 0; i < 2; i++)
                using (var path = RoundedPolygon(Cards[i], 24))
                    for (int band = 3; band >= 1; band--)
                        using (var pen = new Pen(Color.FromArgb(band == 1 ? 235 : 130, 3, 5, 10), (band * 14 + 8) * k) { LineJoin = LineJoin.Round })
                            g.DrawPath(pen, path);
            for (int i = 0; i < 2; i++)
            {
                using (var path = RoundedPolygon(Cards[i], 24))
                {
                    if (cards[i] != null) g.DrawImage(cards[i], R(CardArt[i].X, CardArt[i].Y, CardArt[i].Width, CardArt[i].Height));
                    Color color = i == 0 ? Gt1 : Gt2;
                    if (i != selected)
                    {
                        using (var dim = new SolidBrush(Color.FromArgb(hoverCard == i ? 45 : 105, 2, 4, 9))) g.FillPath(dim, path);
                        using (var pen = new Pen(Color.FromArgb(hoverCard == i ? 170 : 95, 145, 155, 171), Math.Max(1.5f, 2 * k))) g.DrawPath(pen, path);
                    }
                    else
                    {
                        for (int glow = 5; glow >= 1; glow--)
                            using (var pen = new Pen(Color.FromArgb(22 + (5 - glow) * 15, color), glow * 6 * k) { LineJoin = LineJoin.Round })
                                g.DrawPath(pen, path);
                        using (var pen = new Pen(Mix(color, Color.White, .45f), Math.Max(2, 3.2f * k))) g.DrawPath(pen, path);
                    }
                    if (i == 1) PaintBadge(g, owner.installedDiscs.Skip(1).Count(disc => disc != null) == 2 ? Translate("2 DISCOS") : "GT2", Cards[1][1].X - 30, Cards[1][1].Y + 28, Gt2);
                }
            }
            for (int i = 0; i < 2; i++)
                using (var brush = new SolidBrush(i == selected ? Accent : Color.FromArgb(120, 140, 148, 160)))
                using (var path = RoundRect(R(862 + i * 70, 636, 60, 8), 4 * k))
                    g.FillPath(brush, path);
        }

        void PaintBadge(Graphics g, string text, float right, float cy, Color color)
        {
            var font = GetFont("@bold", 15, FontStyle.Bold);
            var size = g.MeasureString(text, font);
            float w = size.Width / k + 16, h = 26;
            var box = R(right - w, cy - h / 2, w, h);
            using (var path = RoundRect(box, 6 * k))
            {
                using (var brush = new SolidBrush(Color.FromArgb(225, Mix(Color.Black, color, .55f)))) g.FillPath(brush, path);
                using (var pen = new Pen(Mix(color, Color.White, .4f), Math.Max(1, 1.4f * k))) g.DrawPath(pen, path);
            }
            using (var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(text, font, Brushes.White, box, center);
        }

        // ---- descrição -----------------------------------------------------------------------------
        void PaintDescription(Graphics g)
        {
            Color accent = Accent, soft = Mix(accent, Color.White, .3f);
            // faixas inclinadas do painel
            foreach (var line in new[] { new[] { 500f, 688f, 474f, 846f }, new[] { 1316f, 688f, 1290f, 842f } })
            {
                using (var glow = new Pen(Color.FromArgb(70, accent), 8 * k)) g.DrawLine(glow, P(line[0], line[1]), P(line[2], line[3]));
                using (var pen = new Pen(soft, Math.Max(1.5f, 2.6f * k))) g.DrawLine(pen, P(line[0], line[1]), P(line[2], line[3]));
            }

            // logotipo do jogo e ano de lançamento
            Bitmap logo = logos[selected];
            if (logo != null)
            {
                var box = R(262, 672, 210, 100);
                float scale = Math.Min(box.Width / logo.Width, box.Height / logo.Height);
                float w = logo.Width * scale, h = logo.Height * scale;
                g.DrawImage(logo, new RectangleF(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h));
            }
            float yearWidth = SpacedWidth(g, Years[selected], "@techbold", 44, 4);
            SpacedText(g, Years[selected], "@techbold", 44, 345 - yearWidth / 2, 840, Color.FromArgb(240, 244, 250), 4);

            // carro: emblema, nome e código
            float nameX = 538;
            Bitmap brand = brands[selected];
            if (brand != null)
            {
                float bh = selected == 0 ? 38 : 44, bw = bh * brand.Width / brand.Height;
                g.DrawImage(brand, R(560 - bw / 2, 713 - bh / 2, bw, bh));
                nameX = 598;
            }
            float px = 30;
            string code = CarCodesHub[selected];
            while (px > 18 && SpacedWidth(g, CarNames[selected], "@techbold", px, .8f) + 14 + SpacedWidth(g, code, "@tech", 16, 1) > 990 - nameX) px -= 1;
            float nameWidth = SpacedText(g, CarNames[selected], "@techbold", px, nameX, 714, Color.White, .8f);
            SpacedText(g, code, "@tech", 16, nameX + nameWidth + 14, 718, Mix(Accent, Color.White, .35f), 1);

            // desenho técnico na cor do jogo, como uma planta
            using (var path = RoundRect(R(508, 750, 490, 94), 7 * k))
            using (var shade = new LinearGradientBrush(R(508, 750, 490, 94), Color.FromArgb(242, 18, 20, 25), Color.FromArgb(242, 10, 11, 14), LinearGradientMode.Vertical))
                g.FillPath(shade, path);
            Bitmap drawing = lines[selected];
            if (drawing != null)
            {
                var box = R(512, 754, 480, 88);
                float scale = Math.Min(box.Width / drawing.Width, box.Height / drawing.Height);
                float w = drawing.Width * scale, h = drawing.Height * scale;
                Color tint = Mix(accent, Color.White, .55f);
                using (var attributes = new System.Drawing.Imaging.ImageAttributes())
                {
                    attributes.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix(new[] {
                        new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 }, new float[] { 0, 0, 0, 0, 0 },
                        new float[] { 0, 0, 0, 1.8f, 0 }, new float[] { tint.R / 255f, tint.G / 255f, tint.B / 255f, 0, 1 } }));
                    var dest = new RectangleF(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
                    g.DrawImage(drawing, new[] { dest.Location, new PointF(dest.Right, dest.Top), new PointF(dest.Left, dest.Bottom) },
                        new RectangleF(0, 0, drawing.Width, drawing.Height), GraphicsUnit.Pixel, attributes);
                }
            }

            // especificações: rótulo à esquerda, valor à direita e barras para potência, torque e peso
            using (var path = RoundRect(R(1044, 716, 240, 134), 6 * k))
            using (var shade = new SolidBrush(Color.FromArgb(235, 12, 14, 18)))
                g.FillPath(shade, path);
            var label = GetFont("@tech", 13, FontStyle.Regular);
            var value = GetFont("@techbold", 15, FontStyle.Bold);
            float[] rows = { 731, 755, 779, 803, 834 };
            using (var right = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
            using (var left = new StringFormat(StringFormat.GenericTypographic) { LineAlignment = StringAlignment.Center })
            using (var dim = new SolidBrush(Color.FromArgb(150, 160, 178)))
            using (var white = new SolidBrush(Color.White))
                for (int i = 0; i < rows.Length; i++)
                {
                    float y = rows[i];
                    g.DrawString(Translate(SpecLabels[i]), label, dim, R(1056, y - 10, 120, 20), left);
                    g.DrawString(Translate(Specs[selected][i]), value, white, R(1096, y - 10, 180, 20), right);
                    if (i >= 1 && i <= 3)
                    {
                        float t = SpecBars[selected][i - 1];
                        using (var track = new SolidBrush(Color.FromArgb(30, 255, 255, 255)))
                        using (var pathTrack = RoundRect(R(1056, y + 9, 220, 3.5f), 1.7f * k)) g.FillPath(track, pathTrack);
                        using (var glow = new SolidBrush(Color.FromArgb(70, accent)))
                        using (var pathGlow = RoundRect(R(1056, y + 7.5f, 220 * t, 6.5f), 3 * k)) g.FillPath(glow, pathGlow);
                        using (var bar = new SolidBrush(accent))
                        using (var pathBar = RoundRect(R(1056, y + 9, 220 * t, 3.5f), 1.7f * k)) g.FillPath(bar, pathBar);
                    }
                }

            // descrição
            var body = GetFont("@text", 18.5f, FontStyle.Regular);
            using (var brush = new SolidBrush(Color.FromArgb(228, 232, 240)))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisWord })
                g.DrawString(Translate(Texts[selected]), body, brush, R(1328, 690, 296, 150), format);
        }

        float TextWidth(Graphics g, string text, float px)
        {
            var font = GetFont("@bold", px, FontStyle.Bold);
            using (var format = StringFormat.GenericTypographic) return g.MeasureString(text, font, 10000, format).Width / k;
        }

        // ícones das especificações: motor, raio, engrenagem, peso e eixo de tração
        void PaintSpecIcon(Graphics g, int which, float cx, float cy, Color color)
        {
            using (var pen = new Pen(color, Math.Max(1.2f, 1.7f * k)) { LineJoin = LineJoin.Round })
            using (var brush = new SolidBrush(color))
            {
                switch (which)
                {
                    case 0:
                        g.DrawRectangle(pen, P(cx - 8, cy - 5).X, P(cx - 8, cy - 5).Y, 14 * k, 10 * k);
                        g.DrawLine(pen, P(cx - 5, cy - 5), P(cx - 5, cy - 8)); g.DrawLine(pen, P(cx - 7, cy - 8), P(cx - 2, cy - 8));
                        g.DrawLine(pen, P(cx + 6, cy - 2), P(cx + 9, cy - 2)); g.DrawLine(pen, P(cx + 9, cy - 4), P(cx + 9, cy + 2));
                        g.DrawLine(pen, P(cx - 8, cy), P(cx - 11, cy));
                        break;
                    case 1:
                        g.FillPolygon(brush, Poly(cx + 2, cy - 10, cx - 6, cy + 1, cx, cy + 1, cx - 3, cy + 10, cx + 7, cy - 2, cx + 1, cy - 2));
                        break;
                    case 2:
                    {
                        var teeth = new List<PointF>();
                        for (int t = 0; t < 24; t++)
                        {
                            double angle = t * Math.PI * 2 / 24;
                            float r = (t / 2) % 2 == 0 ? 9.5f : 7;
                            teeth.Add(P(cx + (float)Math.Cos(angle) * r, cy + (float)Math.Sin(angle) * r));
                        }
                        g.FillPolygon(brush, teeth.ToArray());
                        using (var hole = new SolidBrush(Color.FromArgb(14, 16, 20))) g.FillEllipse(hole, R(cx - 3.5f, cy - 3.5f, 7, 7));
                        break;
                    }
                    case 3:
                        g.DrawArc(pen, R(cx - 4, cy - 10, 8, 7), 180, 180);
                        g.FillPolygon(brush, Poly(cx - 7, cy - 4, cx + 7, cy - 4, cx + 9, cy + 9, cx - 9, cy + 9));
                        break;
                    case 4:
                        g.DrawLine(pen, P(cx - 6, cy - 7), P(cx - 6, cy + 7)); g.DrawLine(pen, P(cx + 6, cy - 7), P(cx + 6, cy + 7));
                        g.DrawLine(pen, P(cx - 6, cy), P(cx + 6, cy));
                        g.FillRectangle(brush, R(cx - 10, cy - 9, 6, 5)); g.FillRectangle(brush, R(cx + 4, cy - 9, 6, 5));
                        g.FillRectangle(brush, R(cx - 10, cy + 4, 6, 5)); g.FillRectangle(brush, R(cx + 4, cy + 4, 6, 5));
                        break;
                }
            }
        }

        // desenha o texto inclinado (itálico falso, igual para qualquer fonte) e devolve a largura na arte
        float ItalicText(Graphics g, string text, string family, float px, float x, float baseline, Color color)
        {
            var font = GetFont(family, px, FontStyle.Bold);
            using (var path = new GraphicsPath())
            using (var format = StringFormat.GenericTypographic)
            {
                float emSize = font.Size;
                float ascent = emSize * font.FontFamily.GetCellAscent(font.Style) / font.FontFamily.GetEmHeight(font.Style);
                var origin = P(x, 0);
                path.AddString(text, font.FontFamily, (int)font.Style, emSize, new PointF(origin.X, P(0, baseline).Y - ascent), format);
                var bounds = path.GetBounds();
                using (var shear = new Matrix(1, 0, -.2f, 1, 0, 0))
                {
                    float pivot = P(0, baseline).Y;
                    shear.Translate(0, 0);
                    var matrix = new Matrix();
                    matrix.Translate(.2f * pivot, 0);
                    matrix.Multiply(shear);
                    path.Transform(matrix);
                    matrix.Dispose();
                }
                using (var shadow = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
                {
                    var state = g.Save();
                    g.TranslateTransform(1.5f * k, 2 * k);
                    g.FillPath(shadow, path);
                    g.Restore(state);
                }
                using (var brush = new SolidBrush(color)) g.FillPath(brush, path);
                return bounds.Width / k;
            }
        }

        void PaintHints(Graphics g)
        {
            if (owner.discImportFile != null)
            {
                PaintDiscImport(g);
                return;
            }
            string[] labels = { "Selecionar", "Voltar", "Opções do Jogo", "Favorito" };
            for (int i = 0; i < labels.Length; i++) labels[i] = Translate(labels[i]);
            int[] actions = { PadConfirm, PadBack, PadOptions, PadSettings };
            float cx = 188, cy = 906;
            var font = GetFont("@textsemi", 22, FontStyle.Regular);
            for (int i = 0; i < 4; i++)
            {
                float start = cx;
                float glyph = PaintGlyph(g, actions[i], cx, cy);
                var size = g.MeasureString(labels[i], font);
                using (var brush = new SolidBrush(hoverHint == i ? Color.White : Color.FromArgb(230, 234, 242)))
                    g.DrawString(labels[i], font, brush, P(cx + glyph + 12, 0).X, P(0, cy).Y - size.Height / 2);
                float end = cx + glyph + 12 + size.Width / k;
                hintAreas[i] = R(start - 6, cy - 22, end - start + 12, 44);
                if (hoverHint == i)
                    using (var pen = new Pen(Color.FromArgb(120, Accent), Math.Max(1, 1.5f * k)))
                    using (var path = RoundRect(hintAreas[i], 8 * k)) g.DrawPath(pen, path);
                cx = end + 22;
                if (i < 3)
                {
                    using (var pen = new Pen(Color.FromArgb(110, 200, 210, 225), Math.Max(1, 1.3f * k)))
                        g.DrawLine(pen, P(cx, cy - 13), P(cx, cy + 13));
                    cx += 24;
                }
            }
        }

        RectangleF discImportAction;
        bool discImportFocused;

        public void RefreshDiscImport()
        {
            discImportFocused = owner.discImportFinished;
            AccessibleDescription = owner.discImportMessage == null ? null :
                Translate(owner.discImportMessage) + " · " + owner.discImportFile +
                (owner.discImportError == null ? "" : " · " + Translate(owner.discImportError));
            Invalidate();
        }

        void DismissDiscImport()
        {
            owner.discImportFinished = false;
            owner.discImportFile = owner.discImportMessage = owner.discImportError = null;
            discImportAction = RectangleF.Empty;
            RefreshDiscImport();
        }

        async void ImportFooterAction()
        {
            int mode = owner.discImportMode;
            bool succeeded = owner.discImportSucceeded;
            SelectGame(mode < 0 ? 0 : 1);
            if (succeeded) DismissDiscImport();
            await owner.PrimaryAction(mode);
        }

        void PaintDiscImport(Graphics g)
        {
            var bounds = R(184, 880, 1457, 52);
            using (var background = new LinearGradientBrush(bounds, Color.FromArgb(35, 40, 51), Color.FromArgb(11, 15, 23), 90))
            using (var edge = new Pen(Color.FromArgb(95, 110, 136), Math.Max(1, k)))
            {
                g.FillRectangle(background, bounds);
                g.DrawRectangle(edge, bounds.X, bounds.Y, bounds.Width, bounds.Height);
            }
            Array.Clear(hintAreas, 0, hintAreas.Length);
            string text = Translate(owner.discImportMessage);
            if (owner.discImportError != null) text += " · " + Translate(owner.discImportError);
            Color tone = !owner.discImportFinished ? Accent :
                owner.discImportSucceeded ? Color.FromArgb(108, 224, 140) : Color.FromArgb(255, 125, 128);
            using (var trim = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (var brush = new SolidBrush(tone))
            {
                var font = GetFont("@textsemi", 17, FontStyle.Regular);
                g.DrawString(owner.discImportFile, font, Brushes.White, R(200, 883, 1000, 22), trim);
                g.DrawString(text, font, brush, R(200, 906, 1090, 22), trim);
                if (owner.discImportFinished)
                {
                    discImportAction = R(1310, 886, 313, 40);
                    using (var edge = new Pen(tone, Math.Max(1, k)))
                    using (var centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        if (discImportFocused)
                            using (var selectedFill = new SolidBrush(Color.FromArgb(40, tone)))
                                g.FillRectangle(selectedFill, discImportAction);
                        g.DrawRectangle(edge, discImportAction.X, discImportAction.Y, discImportAction.Width, discImportAction.Height);
                        g.DrawString(Translate(owner.discImportSucceeded ? "Jogar" : "Selecionar outra imagem"),
                            font, Brushes.White, discImportAction, centered);
                    }
                    return;
                }
                discImportAction = RectangleF.Empty;
                var rail = R(1310, 900, 237, 10);
                using (var track = new SolidBrush(Color.FromArgb(53, 64, 83))) g.FillRectangle(track, rail);
                int percent = owner.discImportPercent;
                if (percent >= 0)
                {
                    g.FillRectangle(brush, rail.X, rail.Y, rail.Width * percent / 100, rail.Height);
                    g.DrawString(percent + "%", font, Brushes.White, R(1560, 892, 64, 23), trim);
                }
                else
                    using (var waiting = new HatchBrush(HatchStyle.ForwardDiagonal, tone, Color.FromArgb(53, 64, 83)))
                        g.FillRectangle(waiting, rail);
            }
        }

        // botão no estilo da arte: contorno branco; símbolo do PlayStation, letra do Xbox ou tecla do teclado
        float PaintGlyph(Graphics g, int action, float x, float cy)
        {
            bool ps = device == "Controle PlayStation", xbox = device == "Controle Xbox", generic = device == "Controle genérico";
            using (var pen = new Pen(Color.FromArgb(235, 240, 248), Math.Max(1.3f, 1.8f * k)))
            {
                if (ps || xbox || generic)
                {
                    float r = 16;
                    g.DrawEllipse(pen, R(x, cy - r, r * 2, r * 2));
                    float c = x + r;
                    if (ps)
                    {
                        float s = 7;
                        if (action == PadConfirm) { g.DrawLine(pen, P(c - s, cy - s), P(c + s, cy + s)); g.DrawLine(pen, P(c - s, cy + s), P(c + s, cy - s)); }
                        else if (action == PadBack) using (var red = new Pen(Color.FromArgb(255, 70, 70), pen.Width * 1.2f)) g.DrawEllipse(red, R(c - 8, cy - 8, 16, 16));
                        else if (action == PadOptions) g.DrawRectangle(pen, P(c - 7, cy - 7).X, P(c - 7, cy - 7).Y, 14 * k, 14 * k);
                        else g.DrawPolygon(pen, Poly(c, cy - 8.5f, c + 8.5f, cy + 6.5f, c - 8.5f, cy + 6.5f));
                    }
                    else
                    {
                        string letter = xbox ? (action == PadConfirm ? "A" : action == PadBack ? "B" : action == PadOptions ? "X" : "Y")
                                             : (action == PadConfirm ? "1" : action == PadBack ? "2" : action == PadOptions ? "3" : "4");
                        Color tint = !xbox ? Color.White : action == PadConfirm ? Color.FromArgb(110, 210, 120) : action == PadBack ? Color.FromArgb(255, 95, 95)
                            : action == PadOptions ? Color.FromArgb(90, 160, 255) : Color.FromArgb(255, 205, 70);
                        using (var brush = new SolidBrush(tint))
                        using (var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                            g.DrawString(letter, GetFont("@bold", 18, FontStyle.Bold), brush, R(x, cy - r, r * 2, r * 2), center);
                    }
                    return r * 2;
                }
                string key = action == PadConfirm ? "Enter" : action == PadBack ? "Esc" : action == PadOptions ? "O" : "F";
                var font = GetFont("@semi", 15, FontStyle.Regular);
                float w = Math.Max(32, g.MeasureString(key, font).Width / k + 16);
                var box = R(x, cy - 15, w, 30);
                using (var path = RoundRect(box, 6 * k))
                {
                    using (var brush = new SolidBrush(Color.FromArgb(28, 34, 46))) g.FillPath(brush, path);
                    g.DrawPath(pen, path);
                }
                using (var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(key, font, Brushes.White, box, center);
                return w;
            }
        }

        void PaintToast(Graphics g)
        {
            if (toast == null) return;
            var font = GetFont("@semi", 18, FontStyle.Regular);
            var size = g.MeasureString(Translate(toast), font);
            float w = Math.Min(560, size.Width / k + 36);
            var box = R(1640 - w, 28, w, 44);
            using (var path = RoundRect(box, 10 * k))
            {
                using (var brush = new SolidBrush(Color.FromArgb(235, 8, 11, 18))) g.FillPath(brush, path);
                using (var pen = new Pen(Color.FromArgb(200, Accent), Math.Max(1.5f, 2 * k))) g.DrawPath(pen, path);
            }
            using (var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
                g.DrawString(Translate(toast), font, Brushes.White, RectangleF.Inflate(box, -12 * k, 0), center);
        }

        static GraphicsPath RoundRect(RectangleF r, float radius)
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

        static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                toastTimer.Dispose();
                animation.Dispose();
                foreach (var set in new[] { backgrounds, cards, logos, lines, brands, scaledBackgrounds })
                    foreach (var image in set) if (image != null) image.Dispose();
                foreach (var f in fonts.Values) f.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

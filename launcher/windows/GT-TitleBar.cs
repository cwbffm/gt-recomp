using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Barra de título própria, no estilo da placa "GT RECOMP HUB", no lugar da barra do Windows.
// A janela continua com a moldura do Windows (sombra, encaixe nas bordas, Win+setas, arrastar para
// o topo para maximizar): só a faixa do título deixa de ser desenhada pelo sistema (WM_NCCALCSIZE)
// e passa a ser este controle. Arrastar, clicar duas vezes e o menu do clique direito continuam
// sendo os do Windows, porque a faixa responde ao sistema como "título" (HTCAPTION).
// Em tela cheia (sem moldura) a barra some.
sealed partial class Launcher
{
    CarbonTitleBar titleBar;

    internal int CaptionHeight { get { return titleBar != null && titleBar.Visible ? titleBar.Height : 0; } }

    bool CustomCaption { get { return FormBorderStyle != FormBorderStyle.None; } }

    void BuildTitleBar()
    {
        titleBar = new CarbonTitleBar(this) { Height = D(30) };
        Controls.Add(titleBar);
        // o ícone GTR (todos os tamanhos, para a barra de tarefas nítida em qualquer escala)
        try
        {
            using (var stream = typeof(Launcher).Assembly.GetManifestResourceStream("GT.Icon"))
                if (stream != null) Icon = new Icon(stream);
                else Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch (ArgumentException) { }
        catch (System.ComponentModel.Win32Exception) { }
        UpdateCaption();
        RefreshShellIcons();
    }

    // O Windows guarda os ícones dos programas num cache e pode continuar mostrando o ícone antigo
    // depois que o launcher é atualizado. Na primeira abertura de cada versão nova, o launcher
    // avisa o Windows para redesenhar os ícones (o mesmo que o ie4uinit -show).
    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    static void RefreshShellIcons()
    {
        try
        {
            string marker = System.IO.Path.Combine(LauncherDataFolder, "icone-launcher.txt");
            string stamp = System.IO.File.GetLastWriteTimeUtc(Application.ExecutablePath).Ticks.ToString();
            if (System.IO.File.Exists(marker) && System.IO.File.ReadAllText(marker).Trim() == stamp) return;
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);  // SHCNE_ASSOCCHANGED: ícones redesenhados
            System.IO.Directory.CreateDirectory(LauncherDataFolder);
            System.IO.File.WriteAllText(marker, stamp);
        }
        catch (Exception) { }
    }

    void UpdateCaption()
    {
        if (titleBar == null) return;
        bool on = CustomCaption;
        titleBar.Visible = on;
        if (on)
        {
            titleBar.Bounds = new Rectangle(0, 0, ClientSize.Width, D(30));
            titleBar.BringToFront();
        }
        Padding = new Padding(0, on ? titleBar.Height : 0, 0, 0);
        if (IsHandleCreated)
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);  // FRAMECHANGED
        if (gameView.Visible) LayoutGame();
    }

    protected override void OnStyleChanged(EventArgs e)
    {
        base.OnStyleChanged(e);
        UpdateCaption();
    }

    void FitTitleBar()
    {
        if (titleBar == null || !titleBar.Visible) return;
        int height = D(30);
        bool grew = height != titleBar.Height;
        titleBar.Bounds = new Rectangle(0, 0, ClientSize.Width, height);
        titleBar.Invalidate();
        if (grew)
        {
            Padding = new Padding(0, height, 0, 0);
            if (gameView.Visible) LayoutGame();
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        FitTitleBar();
    }

    protected override void OnMove(EventArgs e)
    {
        base.OnMove(e);
        FitTitleBar();  // passou para outro monitor
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr window);

    // Mensagens da moldura; true quando a mensagem já foi tratada.
    bool TitleBarMessage(ref Message message)
    {
        if (titleBar == null || !CustomCaption) return false;
        if (message.Msg == 0x0083 && message.WParam != IntPtr.Zero)  // WM_NCCALCSIZE
        {
            var before = (NativeRect)Marshal.PtrToStructure(message.LParam, typeof(NativeRect));
            base.WndProc(ref message);
            var after = (NativeRect)Marshal.PtrToStructure(message.LParam, typeof(NativeRect));
            // tira só a faixa do título; as bordas de redimensionar continuam. Maximizada, a janela
            // passa um pouco das bordas da tela, então desconta a espessura da moldura em cima.
            if (IsZoomed(Handle))
            {
                var proposed = Rectangle.FromLTRB(before.Left, before.Top, before.Right, before.Bottom);
                after.Top = Screen.FromRectangle(proposed).WorkingArea.Top;
            }
            else after.Top = before.Top;
            Marshal.StructureToPtr(after, message.LParam, false);
            message.Result = IntPtr.Zero;
            return true;
        }
        if (message.Msg == 0x0084)  // WM_NCHITTEST
        {
            base.WndProc(ref message);
            if (message.Result.ToInt32() != 1) return true;  // só decide sobre a área interna
            long packed = message.LParam.ToInt64();
            var point = PointToClient(new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF)));
            int edge = D(5);
            if (point.Y < edge && WindowState == FormWindowState.Normal)
            {
                message.Result = new IntPtr(point.X < edge * 2 ? 13 : point.X >= ClientSize.Width - edge * 2 ? 14 : 12);  // HTTOPLEFT, HTTOPRIGHT, HTTOP
                return true;
            }
            if (titleBar.Visible && point.Y < titleBar.Height && titleBar.ButtonAt(point) < 0)
                message.Result = new IntPtr(2);  // HTCAPTION
            return true;
        }
        return false;
    }

    internal void TitleButton(int index)
    {
        switch (index)
        {
            case 0: WindowState = FormWindowState.Minimized; break;
            case 1: WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; break;
            case 2: Close(); break;
        }
    }

    sealed class CarbonTitleBar : Control
    {
        readonly Launcher owner;
        int hover = -1, pressed = -1;

        public CarbonTitleBar(Launcher owner)
        {
            this.owner = owner;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            TabStop = false;
            AccessibleName = Translate("Barra de título");
        }

        int ButtonWidth { get { return (int)Math.Round(Height * 1.3); } }  // proporção dos botões do Windows

        internal int ButtonAt(Point formPoint)
        {
            if (formPoint.Y < 0 || formPoint.Y >= Height) return -1;
            int fromRight = Width - formPoint.X;
            if (fromRight <= 0) return -1;
            int index = 2 - (fromRight - 1) / ButtonWidth;
            return index >= 0 ? index : -1;
        }

        Rectangle ButtonRect(int index)
        {
            return new Rectangle(Width - (3 - index) * ButtonWidth, 0, ButtonWidth, Height);
        }

        protected override void WndProc(ref Message message)
        {
            // fora dos botões a faixa é "transparente" para o sistema: quem responde é a janela (título)
            if (message.Msg == 0x0084)
            {
                long packed = message.LParam.ToInt64();
                var point = PointToClient(new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF)));
                if (ButtonAt(point) < 0 || point.Y < D(4) && owner.WindowState == FormWindowState.Normal)
                {
                    message.Result = new IntPtr(-1);  // HTTRANSPARENT
                    return;
                }
            }
            base.WndProc(ref message);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int now = ButtonAt(e.Location);
            if (now != hover) { hover = now; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != -1 || pressed != -1) { hover = pressed = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) { pressed = ButtonAt(e.Location); Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int was = pressed;
            pressed = -1;
            Invalidate();
            if (e.Button == MouseButtons.Left && was >= 0 && was == ButtonAt(e.Location)) owner.TitleButton(was);
        }

        // No estilo da placa "GT RECOMP HUB" da tela inicial: metal escuro com riscas diagonais,
        // filete cromado, as duas faixas azul e vermelha e o nome em branco, inclinado.
        static readonly Color StripeBlue = Color.FromArgb(28, 84, 240), StripeRed = Color.FromArgb(228, 30, 36);

        Bitmap backdrop;

        Bitmap Backdrop()
        {
            if (backdrop != null && backdrop.Width == Width && backdrop.Height == Height) return backdrop;
            if (backdrop != null) backdrop.Dispose();
            backdrop = new Bitmap(Math.Max(1, Width), Math.Max(1, Height));
            using (var g = Graphics.FromImage(backdrop))
            {
                var all = new Rectangle(0, 0, backdrop.Width, backdrop.Height);
                using (var carbon = new HatchBrush(HatchStyle.DarkDownwardDiagonal,
                    Color.FromArgb(36, 39, 45), Color.FromArgb(12, 14, 17)))
                    g.FillRectangle(carbon, all);
                using (var topEdge = new Pen(Color.FromArgb(185, 192, 202)))
                    g.DrawLine(topEdge, 0, 0, Width, 0);
                // filete cromado embaixo
                int line = Math.Max(1, D(1));
                var chrome = new Rectangle(0, Height - line - 1, Width, line + 1);
                using (var brush = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(1, Width), 1), Color.Black, Color.Black, LinearGradientMode.Horizontal))
                {
                    var blend = new ColorBlend(5);
                    blend.Colors = new[] { Color.FromArgb(120, 124, 132), Color.FromArgb(236, 238, 242), Color.FromArgb(150, 154, 162), Color.FromArgb(222, 225, 230), Color.FromArgb(110, 114, 122) };
                    blend.Positions = new[] { 0f, .18f, .5f, .78f, 1f };
                    brush.InterpolationColors = blend;
                    g.FillRectangle(brush, chrome);
                }
                using (var dark = new SolidBrush(Color.FromArgb(160, 0, 0, 0))) g.FillRectangle(dark, 0, Height - 1, Width, 1);
            }
            return backdrop;
        }

        static void Stripe(Graphics g, float x, float y, float w, float h, Color color)
        {
            float skew = h * .45f;
            var points = new[] { new PointF(x + skew, y), new PointF(x + w + skew, y), new PointF(x + w, y + h), new PointF(x, y + h) };
            using (var brush = new LinearGradientBrush(new RectangleF(x, y - 1, w + skew, h + 2), ControlPaint.Light(color, .45f), color, LinearGradientMode.Vertical))
                g.FillPolygon(brush, points);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.DrawImageUnscaled(Backdrop(), 0, 0);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int bar = Height - Math.Max(1, D(1)) - 1;  // altura útil acima do filete

            // tudo proporcional à altura da barra, centrado na faixa acima do filete
            float unit = bar / 33f;
            float x = 10 * unit;
            // só as duas faixas da placa (o ícone GTR fica no arquivo e na barra de tarefas)
            float sh = 9 * unit, sw = 15 * unit;
            Stripe(g, x, (bar - sh) / 2f, sw, sh, StripeBlue);
            Stripe(g, x + sw + 3 * unit, (bar - sh) / 2f, sw, sh, StripeRed);

            float top = 4 * unit, bottom = bar - 3 * unit;
            float plateLeft = ButtonRect(0).Left - 12 * unit;
            float right = Width - 5 * unit;
            float height = bottom - top;
            if (height > 1 && plateLeft < right - 20 * unit)
            {
                using (var cluster = new GraphicsPath())
                {
                    cluster.AddPolygon(new[] { new PointF(plateLeft + height * .58f, top),
                        new PointF(right - 5 * unit, top), new PointF(right, top + 4 * unit),
                        new PointF(right, bottom - 5 * unit), new PointF(right - 6 * unit, bottom),
                        new PointF(plateLeft, bottom) });
                    using (var metal = new LinearGradientBrush(new RectangleF(plateLeft, top, right - plateLeft, height),
                        Color.FromArgb(50, 54, 61), Color.FromArgb(13, 16, 20), 90f))
                        g.FillPath(metal, cluster);
                    var state = g.Save();
                    g.SetClip(cluster);
                    Stripe(g, plateLeft + unit, top + unit, 6 * unit, height - 2 * unit, StripeBlue);
                    Stripe(g, plateLeft + 8 * unit, top + unit, 6 * unit, height - 2 * unit, StripeRed);
                    for (int i = 0; i < 3; i++)
                    {
                        var cell = ButtonRect(i);
                        if (i == hover || i == pressed)
                        {
                            Color tint = i == 2 ? Color.FromArgb(i == pressed ? 180 : 125, StripeRed)
                                : Color.FromArgb(i == pressed ? 75 : 42, Color.White);
                            int inset = i == 0 ? Math.Max(1, (int)(8 * unit)) : 0;
                            using (var highlight = new SolidBrush(tint))
                                g.FillRectangle(highlight, cell.Left + inset, top, cell.Width - inset, height);
                        }
                        if (i > 0)
                            using (var separator = new Pen(Color.FromArgb(116, 123, 133)))
                                g.DrawLine(separator, cell.Left, top + 3 * unit, cell.Left, bottom - 3 * unit);
                    }
                    g.Restore(state);
                    using (var edge = new Pen(Color.FromArgb(172, 180, 192), Math.Max(1, unit)))
                        g.DrawPath(edge, cluster);
                }
            }

            for (int i = 0; i < 3; i++)
            {
                var r = ButtonRect(i);
                r.Height = bar;
                int cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2, s = (int)Math.Round(bar * .15f);
                using (var pen = new Pen(Color.FromArgb(232, 234, 240), Math.Max(1f, bar / 30f)))
                {
                    if (i == 0) g.DrawLine(pen, cx - s, cy, cx + s, cy);
                    else if (i == 1)
                    {
                        if (owner.WindowState == FormWindowState.Maximized)
                        {
                            int o = Math.Max(2, s / 3);
                            g.DrawRectangle(pen, cx - s, cy - s + o, 2 * s - o, 2 * s - o);
                            g.DrawLines(pen, new[] { new Point(cx - s + o, cy - s + o), new Point(cx - s + o, cy - s), new Point(cx + s, cy - s), new Point(cx + s, cy + s - o), new Point(cx + s - o, cy + s - o) });
                        }
                        else g.DrawRectangle(pen, cx - s, cy - s, 2 * s, 2 * s);
                    }
                    else
                    {
                        g.DrawLine(pen, cx - s, cy - s, cx + s, cy + s);
                        g.DrawLine(pen, cx - s, cy + s, cx + s, cy - s);
                    }
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (backdrop != null) backdrop.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

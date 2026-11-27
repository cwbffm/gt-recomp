using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Drawing;
using System.Windows.Forms;

sealed partial class Launcher
{
    static readonly string[] LanguageCodes = { "pt-BR", "en-US", "en-GB", "es", "de", "fr", "it" };
    static readonly string[] LanguageNames = { "Português (Brasil)", "English (US)", "English (UK)", "Español", "Deutsch", "Français", "Italiano" };
    static readonly Lazy<Dictionary<string, string[]>> LanguageStrings = new Lazy<Dictionary<string, string[]>>(ReadLanguageStrings);
    static int uiLanguage;
    readonly Dictionary<Control, string> localizedPanelLabels = new Dictionary<Control, string>();

    void AddLocalizedPanelPlate(string title, int y, int width, int height, int fontSize, Color accent)
    {
        var plate = PanelPlate(Translate(title), y, width, height, fontSize, accent);
        localizedPanelLabels.Add(plate, title);
        livePanel.Controls.Add(plate);
    }

    void RefreshPanelLanguage()
    {
        foreach (var label in localizedPanelLabels)
            label.Key.Text = Translate(label.Value);
        liveMove.AccessibleName = Translate("Mudar a posição do painel");
        liveClose.AccessibleName = Translate("Fechar o painel");
        tip.SetToolTip(liveMove, liveMove.AccessibleName);
        tip.SetToolTip(liveClose, liveClose.AccessibleName);
        UpdateLiveBezelLabel();
        RefreshLiveAspect();
        volumeLabel.Text = String.Format(Translate("Volume · {0}%"), volume.Value);
        fullButton.Text = Translate("Tela cheia  F11");
        sessionMenu.Text = Translate("Menu  Esc");
        stopButton.Text = Translate("Fechar jogo");
        overlayButton.Text = Translate("Painel");
        dashboardFullscreenButton.Text = Translate(dashboardFullscreen ? "Sair da tela cheia" : "Tela cheia  F11");
        UpdateInstallControls();
        DescribeDevices();
    }

    static Dictionary<string, string[]> ReadLanguageStrings()
    {
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("GT.Languages")))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                var columns = line.Split('\t');
                if (columns.Length == 6) result[columns[0]] = columns;
            }
        }
        return result;
    }

    static void LoadStartupLanguage()
    {
        try
        {
            if (!File.Exists(TvPreferences)) return;
            foreach (string line in File.ReadLines(TvPreferences))
            {
                var entry = line.Split(new[] { '=' }, 2);
                if (entry.Length == 2 && entry[0] == "language")
                {
                    int lang = Array.IndexOf(LanguageCodes, entry[1].Trim());
                    if (lang >= 0) uiLanguage = lang;
                    return;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static string Translate(string source)
    {
        if (uiLanguage == 0 || String.IsNullOrEmpty(source)) return source;
        string[] entry;
        int column = Math.Max(1, uiLanguage - 1);
        if (LanguageStrings.Value.TryGetValue(source, out entry)) return uiLanguage == 2 ? entry[column].Replace("Favorite", "Favourite").Replace("color", "colour").Replace("Colors", "Colours").Replace("licenses", "licences") : entry[column];
        const string actionSuffix = "  ›";
        if (source.EndsWith(actionSuffix, StringComparison.Ordinal))
            return Translate(source.Substring(0, source.Length - actionSuffix.Length)) + actionSuffix;
        return source;
    }

    void SetUiLanguage(int index)
    {
        uiLanguage = index;
        raGeneration++;
        raPending.Clear();
        raLists.Clear();
        raStatus.Clear();
        SaveTvPreferences();
        RefreshPanelLanguage();
        pictureHome.RefreshLanguage();
        tv.AccessibleName = Translate("Configurações");
        if (titleBar != null) titleBar.AccessibleName = Translate("Barra de título");
        if (raToken != null && tv != null && tv.Visible)
        {
            FetchAchievements(1);
            FetchAchievements(2);
        }
        tv.Rebuild(false);
    }
}

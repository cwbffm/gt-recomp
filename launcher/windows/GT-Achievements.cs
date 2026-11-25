using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

sealed partial class Launcher
{
    static string raUser, raToken;
    static readonly HttpClient raHttp = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
    readonly Dictionary<int,List<TvRow>> raLists = new Dictionary<int,List<TvRow>>();
    readonly Dictionary<int,string> raStatus = new Dictionary<int,string>();
    readonly HashSet<int> raPending = new HashSet<int>();
    readonly Dictionary<int,string> raTitles = new Dictionary<int,string>();
    NotifyIcon raNotice;
    void ShowAchievementNotice(int id)
    {
        if (raNotice == null)
        {
            raNotice = new NotifyIcon { Icon = SystemIcons.Information, Visible = true, Text = "GT Recomp" };
            Disposed += delegate { raNotice.Dispose(); };
        }
        string title;
        raNotice.ShowBalloonTip(3500, "RetroAchievements", raTitles.TryGetValue(id, out title) ? title : "Conquista desbloqueada", ToolTipIcon.Info);
    }
    int raGeneration;
    static string RaAccount { get { return Path.Combine(DataFolder,"retroachievements.account"); } }

    void LoadAchievementAccount()
    {
        if (!File.Exists(RaAccount)) return;
        try {
            string[] account = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(RaAccount),null,DataProtectionScope.CurrentUser)).Split('\n');
            if (account.Length == 2 && account.All(v => v.Length > 0)) { raUser = account[0]; raToken = account[1]; }
        } catch (CryptographicException) { } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    static async Task<Dictionary<string,object>> RaRequest(params string[] fields)
    {
        var args = new Dictionary<string,string>();
        for (int i=0;i<fields.Length;i+=2) args.Add(fields[i],fields[i+1]);
        using(var req = new HttpRequestMessage(HttpMethod.Post,"https://retroachievements.org/dorequest.php")) {
            req.Headers.UserAgent.ParseAdd("GTRecomp/1.0");
            req.Content = new FormUrlEncodedContent(args);
            using(var reply = await raHttp.SendAsync(req)) {
                var json = new JavaScriptSerializer {MaxJsonLength=8388608}.Deserialize<Dictionary<string,object>>(await reply.Content.ReadAsStringAsync());
                if (!reply.IsSuccessStatusCode || json == null || !json.ContainsKey("Success") || !Equals(json["Success"],true))
                    throw new InvalidOperationException(json != null && json.ContainsKey("Error") ? Convert.ToString(json["Error"]) : "Serviço indisponível.");
                return json;
            }
        }
    }

    readonly Dictionary<int,string[]> raPortuguese = new Dictionary<int,string[]>();
    readonly Dictionary<string,Bitmap> raImages = new Dictionary<string,Bitmap>();
    System.Resources.ResourceSet raBadges;

    void LoadAchievementArt()
    {
        var assembly = typeof(Launcher).Assembly;
        using (var text = new StreamReader(assembly.GetManifestResourceStream("GT.Achievements.pt-BR"), Encoding.UTF8))
        {
            string line;
            while ((line = text.ReadLine()) != null)
            {
                string[] fields = line.Split('\t');
                int id = Int32.Parse(fields[1]);
                raPortuguese.Add(id, fields);
                raTitles[id] = fields[5];
            }
        }
        raBadges = new System.Resources.ResourceSet(assembly.GetManifestResourceStream("GT.Achievements.Badges"));
        Disposed += delegate {
            foreach (var image in raImages.Values) if (image != null) image.Dispose();
            raBadges.Close();
        };
    }

    Bitmap AchievementBadge(string key)
    {
        Bitmap image;
        if (!raImages.TryGetValue(key, out image))
        {
            var bytes = raBadges.GetObject(key) as byte[];
            if (bytes != null)
                using (var stream = new MemoryStream(bytes))
                using (var original = new Bitmap(stream)) image = new Bitmap(original);
            raImages[key] = image;
        }
        return image;
    }

    async Task ConnectAchievements(string user, string password, Control editor, Action<string,bool> report, Action<bool> busy, int game)
    {
        if (user.Length == 0 || password.Length == 0) { report("Preencha o usuário e a senha.", true); return; }
        busy(true);
        report("Conectando ao RetroAchievements…", false);
        try
        {
            var result = await RaRequest("r","login2","u",user,"p",password);
            if (editor.IsDisposed) return;
            string name = (string)result["User"], token = (string)result["Token"];
            if (String.IsNullOrEmpty(name) || String.IsNullOrEmpty(token)) throw new InvalidDataException();
            Directory.CreateDirectory(DataFolder);
            WriteAtomic(RaAccount, ProtectedData.Protect(Encoding.UTF8.GetBytes(name+"\n"+token),null,DataProtectionScope.CurrentUser));
            raUser = name; raToken = token;
            tv.CloseLogin();
            tv.Rebuild(true);
            FetchAchievements(game);
        }
        catch (Exception ex)
        {
            if (editor.IsDisposed) return;
            report(ex is InvalidOperationException ? "Login recusado. Confira o usuário e a senha." :
                ex is IOException || ex is UnauthorizedAccessException || ex is CryptographicException ?
                    "Falha ao salvar a sessão neste computador." : "Falha na conexão. Verifique a internet e tente de novo.", true);
            busy(false);
        }
    }

    async void FetchAchievements(int game)
    {
        if(raToken==null || !raPending.Add(game)) return;
        int generation=raGeneration;
        string id=game==1 ? "11320":"11278";
        raStatus[game]="Atualizando…";
        try {
            var sets=RaRequest("r","achievementsets","u",raUser,"t",raToken,"g",id,"v","2");
            var unlocked=RaRequest("r","unlocks","u",raUser,"t",raToken,"g",id,"h","0");
            await Task.WhenAll(sets,unlocked);
            if(generation!=raGeneration || IsDisposed) return;
            var earned=new HashSet<int>(((IEnumerable)unlocked.Result["UserUnlocks"]).Cast<object>().Select(Convert.ToInt32));
            var list=new List<TvRow>(); int count=0;
            foreach(Dictionary<string,object> set in (IEnumerable)sets.Result["Sets"]) {
                if(!Equals(set["Type"],"core")) continue;
                foreach(Dictionary<string,object> a in (IEnumerable)set["Achievements"]) {
                    if(Convert.ToInt32(a["Flags"])!=3) continue;
                    int idAchievement = Convert.ToInt32(a["ID"]);
                    if (idAchievement == 101000001) continue; // aviso de compatibilidade do cliente
                    bool done=earned.Contains(idAchievement); if(done) count++;
                    string description=Convert.ToString(a["Description"]), title=Convert.ToString(a["Title"]);
                    string[] translation;
                    if (raPortuguese.TryGetValue(idAchievement, out translation))
                    {
                        title = translation[5];
                        description = translation[6];
                    }
                    raTitles[idAchievement]=title;
                    string value=(done?"Obtida":"Bloqueada")+" · "+a["Points"]+" pts";
                    var row = TvAction(title,value,null,description,null);
                    object badge;
                    if (a.TryGetValue("BadgeName", out badge))
                        row.BadgeKey = Convert.ToString(badge) + (done ? "" : "_lock");
                    list.Add(row);
                }
            }
            raLists[game]=list; raStatus[game]=count+" de "+list.Count;
        } catch(Exception) { if(generation==raGeneration) raStatus[game]="Falha na consulta · tente atualizar"; }
        finally { if(generation==raGeneration){raPending.Remove(game); if(!IsDisposed && tv.Visible) tv.Rebuild(false);} }
    }

    // Lista das conquistas a partir dos textos e ícones embutidos no launcher (funciona sem internet)
    void AddAchievementPreview(List<TvRow> rows, int game)
    {
        var list = raPortuguese.Values.Where(f => f[0] == (game == 1 ? "1" : "2")).ToList();
        if (list.Count == 0) return;
        rows.Add(TvInfo(game == 1 ? "Conquistas do Gran Turismo" : "Conquistas do Gran Turismo 2", () => list.Count + " conquistas",
            game == 1 ? "Entre na conta para que as conquistas sejam registradas enquanto você joga."
                      : "Entre na conta para que as conquistas sejam registradas enquanto você joga (o RetroAchievements reconhece cada disco)."));
        foreach (var f in list)
        {
            var fields = f;
            rows.Add(new TvRow { Title = fields[5], Help = () => fields[6], BadgeKey = fields[2] + "_lock" });
        }
    }

    void AddAchievementRows(List<TvRow> rows,int game)
    {
        if(raToken==null)
        {
            rows.Add(TvAction("Conta RetroAchievements","Entrar",()=>tv.OpenLogin(game),"Conecte sua conta para ver as conquistas, registrar as novas e acompanhar o seu progresso.",null));
            return;
        }
        rows.Add(TvAction(raUser,"Sair da conta",()=>{
            if(File.Exists(RaAccount)) File.Delete(RaAccount);
            if(File.Exists(RaAccount+".antes-substituir.bak")) File.Delete(RaAccount+".antes-substituir.bak");
            raGeneration++; raToken=raUser=null; raPending.Clear(); raLists.Clear(); raStatus.Clear(); tv.Rebuild(true);
        },"Desconectar deste computador.",null));
        rows.Add(TvAction(game==1?"Gran Turismo":"Gran Turismo 2 · Arcade e Simulação",raStatus.ContainsKey(game)?raStatus[game]:"Atualizar",()=>FetchAchievements(game),"Atualizar conquistas da conta.",()=>!raPending.Contains(game)));
        if(raLists.ContainsKey(game)) rows.AddRange(raLists[game]);
    }
}


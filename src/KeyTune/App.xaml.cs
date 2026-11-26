using System;
using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using WF = System.Windows.Forms;

namespace KeyTune
{
    public class KeyBind
    {
        public int Vk;
        public string Action = "PlayPause";
    }

    public class Config
    {
        public System.Collections.Generic.List<KeyBind> Bindings = new();
        // campos antigos (uma tecla só) — usados pra migrar a config
        public int Vk = 0xC0;              // tecla ` ~ (layout US) / ' " (ABNT2)
        public string Action = "PlayPause";
        public bool ShiftNext = true;
        public bool Suppress = true;
        public bool Osd = true;
        public bool Startup = true;
        public string SpClientId = "";
        public string SpRefresh = "";
        public string SpScopes = "";
        public string SpPlaylistUri = "";
        public string SpPlaylistName = "";
        public string SpLastDevice = "";
    }

    public partial class App : System.Windows.Application
    {
        public static Config Cfg = new Config();
        static readonly string CfgPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KeyTune", "config.json");
        static readonly JsonSerializerOptions JsonOpt = new JsonSerializerOptions { IncludeFields = true, WriteIndented = true };

        Mutex mutex;
        EventWaitHandle showEvent;
        WF.NotifyIcon tray;
        MainWindow win;
        Osd osd;
        bool hintShown;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            mutex = new Mutex(true, "KeyTune_SingleInstance", out bool created);
            showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "KeyTune_Show");
            if (!created) { showEvent.Set(); Shutdown(); return; }

            Resources["Accent"] = new System.Windows.Media.SolidColorBrush(Native.AccentColor());
            LoadCfg();
            ApplyStartup();
            _ = Media.Init();
            Hook.Triggered += OnTrigger;
            Hook.Install();
            osd = new Osd();
            SetupTray();

            new Thread(() => { while (true) { showEvent.WaitOne(); Dispatcher.BeginInvoke(new Action(ShowMain)); } }) { IsBackground = true }.Start();

            if (Array.IndexOf(e.Args, "--tray") < 0) ShowMain();
        }

        void ShowMain()
        {
            if (win == null)
            {
                win = new MainWindow();
                win.Closed += (s, a) =>
                {
                    win = null;
                    if (!hintShown) { hintShown = true; tray.ShowBalloonTip(3000, "KeyTune", "Continuo rodando aqui na bandeja 😉", WF.ToolTipIcon.None); }
                };
            }
            win.Show();
            if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
            Native.ForceForeground(win);
        }

        void SetupTray()
        {
            tray = new WF.NotifyIcon
            {
                Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath),
                Text = "KeyTune",
                Visible = true
            };
            tray.MouseClick += (s, e) => { if (e.Button == WF.MouseButtons.Left) ShowMain(); };
            var menu = new WF.ContextMenuStrip();
            menu.Items.Add("Abrir", null, (s, e) => ShowMain());
            var pause = new WF.ToolStripMenuItem("Pausar atalho");
            pause.Click += (s, e) =>
            {
                Hook.Enabled = !Hook.Enabled;
                pause.Checked = !Hook.Enabled;
                win?.UpdateStatus();
            };
            menu.Items.Add(pause);
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add("Sair", null, (s, e) => Shutdown());
            tray.ContextMenuStrip = menu;
        }

        async void OnTrigger(int vk, bool shift)
        {
            var bind = Cfg.Bindings.Find(b => b.Vk == vk);
            if (bind == null) return;
            if (shift) { ShowMain(); return; }   // Shift + tecla abre o app
            string act = bind.Action;
            await Actions.Run(act);
            if (!Cfg.Osd) return;

            string glyph, title, sub = "";
            switch (act)
            {
                case "Mute": osd.Pop("", "Mudo", "Som ligado/desligado"); return;
                case "VolUp": osd.Pop("", "Volume +", ""); return;
                case "VolDown": osd.Pop("", "Volume −", ""); return;
            }
            await Task.Delay(act == "PlayPause" ? 250 : 700);
            var i = await Media.Get();
            if (i.Has) sub = string.IsNullOrEmpty(i.Artist) ? i.Title : i.Title + " — " + i.Artist;
            if (act == "PlayPause") { glyph = i.Playing ? "" : ""; title = i.Playing ? "Tocando" : "Pausado"; }
            else if (act == "Next") { glyph = ""; title = "Próxima faixa"; }
            else { glyph = ""; title = "Faixa anterior"; }
            osd.Pop(glyph, title, sub, i.Art);
        }

        static void LoadCfg()
        {
            // o app se chamava "Tecla Mágica": traz a config antiga (teclas, login do Spotify) na primeira vez
            try
            {
                var oldPath = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(CfgPath)), "TeclaMagica", "config.json");
                if (!File.Exists(CfgPath) && File.Exists(oldPath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(CfgPath));
                    File.Copy(oldPath, CfgPath);
                }
            }
            catch { }
            try { if (File.Exists(CfgPath)) Cfg = JsonSerializer.Deserialize<Config>(File.ReadAllText(CfgPath), JsonOpt) ?? new Config(); }
            catch
            {
                // config estragada: usa a cópia de segurança
                try { Cfg = JsonSerializer.Deserialize<Config>(File.ReadAllText(CfgPath + ".bak"), JsonOpt) ?? new Config(); }
                catch { Cfg = new Config(); }
            }
            Cfg.Bindings ??= new();
            if (Cfg.Bindings.Count == 0) { Cfg.Bindings.Add(new KeyBind { Vk = Cfg.Vk, Action = Cfg.Action }); SaveCfg(); }
        }

        public static void SaveCfg()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CfgPath));
                // grava num arquivo temporário e troca de uma vez: desligar o PC no meio não corrompe a config
                var tmp = CfgPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Cfg, JsonOpt));
                if (File.Exists(CfgPath)) File.Replace(tmp, CfgPath, CfgPath + ".bak");
                else File.Move(tmp, CfgPath);
            }
            catch { }
        }

        public static void ApplyStartup()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                if (Cfg.Startup) key.SetValue("KeyTune", $"\"{Environment.ProcessPath}\" --tray");
                else key.DeleteValue("KeyTune", false);
                key.DeleteValue("TeclaMagica", false); // nome antigo
            }
            catch { }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            Hook.Uninstall();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            base.OnExit(e);
        }
    }
}

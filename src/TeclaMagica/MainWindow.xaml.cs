using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TeclaMagica
{
    public partial class MainWindow : Window
    {
        DispatcherTimer timer;
        bool recording;

        public MainWindow()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Closed += (s, e) =>
            {
                timer?.Stop(); Hook.Recorded = null;
                if (App.Cfg.Bindings.RemoveAll(b => b.Vk == 0) > 0) App.SaveCfg();
            };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            Native.ApplyMica(this);
            // nunca maior que a tela (notebook): cabe na área útil e fica centralizada
            var wa = SystemParameters.WorkArea;
            if (Height > wa.Height - 16) Height = wa.Height - 16;
            if (Width > wa.Width - 16) Width = wa.Width - 16;
            Left = wa.Left + (wa.Width - Width) / 2;
            Top = wa.Top + (wa.Height - Height) / 2;
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            var c = App.Cfg;
            BuildRows();
            OptSuppress.IsChecked = c.Suppress;
            OptOsd.IsChecked = c.Osd;
            OptStartup.IsChecked = c.Startup;
            UpdateStatus();
            UpdateSpotifyUi();

            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += async (s, a) => await Refresh();
            timer.Start();
            _ = Refresh();
        }

        public void UpdateStatus()
        {
            StatusDot.Fill = new SolidColorBrush(Hook.Enabled ? Color.FromRgb(0x6C, 0xCB, 0x5F) : Color.FromRgb(0xFC, 0xB9, 0x00));
            int n = App.Cfg.Bindings.FindAll(b => b.Vk != 0).Count;
            StatusText.Text = !Hook.Enabled ? "Pausado pela bandeja"
                            : n == 0 ? "Nenhuma tecla configurada"
                            : n == 1 ? "Ativo · 1 tecla configurada" : $"Ativo · {n} teclas configuradas";
        }

        async Task Refresh()
        {
            var i = await Media.Get();
            if (!i.Has)
            {
                SongTitle.Text = "Nada tocando";
                SongArtist.Text = "Dá o play em qualquer coisa no PC";
                SongApp.Text = "";
                ArtBorder.Background = null;
                PlayGlyph.Text = "";
                SetProgress(TimeSpan.Zero, TimeSpan.Zero);
                return;
            }
            SongTitle.Text = string.IsNullOrEmpty(i.Title) ? "Sem título" : i.Title;
            SongArtist.Text = i.Artist;
            SongApp.Text = (string.IsNullOrEmpty(i.App) ? "Áudio" : i.App) + (i.Playing ? " · tocando" : " · pausado");
            ArtBorder.Background = i.Art != null ? new ImageBrush(i.Art) { Stretch = Stretch.UniformToFill } : null;
            PlayGlyph.Text = i.Playing ? "" : "";
            SetProgress(i.Pos, i.Dur);
        }

        static string Fmt(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

        void SetProgress(TimeSpan pos, TimeSpan dur)
        {
            bool ok = dur.TotalSeconds > 1;
            ProgressRow.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
            PosText.Text = ok ? Fmt(pos) : "";
            DurText.Text = ok ? Fmt(dur) : "";
            double target = ok ? Track.ActualWidth * Math.Clamp(pos.TotalSeconds / dur.TotalSeconds, 0, 1) : 0;
            TrackFill.BeginAnimation(WidthProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(450)));
        }

        async void Media_Do(string act)
        {
            await Actions.Run(act);
            await Task.Delay(300);
            await Refresh();
        }
        void Prev_Click(object s, RoutedEventArgs e) => Media_Do("Prev");
        void Play_Click(object s, RoutedEventArgs e) => Media_Do("PlayPause");
        void Next_Click(object s, RoutedEventArgs e) => Media_Do("Next");

        // ---------- Spotify ----------
        async void UpdateSpotifyUi()
        {
            bool c = Spotify.Connected;
            SpSetup.Visibility = c ? Visibility.Collapsed : Visibility.Visible;
            SpPlaylistRow.Visibility = c ? Visibility.Visible : Visibility.Collapsed;
            SpPlaylistText.Text = Spotify.NeedsReconnect ? "Liberar playlists"
                                : string.IsNullOrEmpty(App.Cfg.SpPlaylistName) ? "Escolher" : App.Cfg.SpPlaylistName;
            SpPlaylistHint.Text = Spotify.NeedsReconnect
                ? "Clique pra liberar o acesso às suas playlists (abre o login do Spotify de novo)"
                : "Começa a tocar quando nada estiver tocando e você apertar Tocar/Pausar";
            SpBtn.Content = c ? "Desconectar" : "Conectar";
            SpClientId.Text = App.Cfg.SpClientId;
            if (c)
            {
                if (Spotify.UserName == "") await Spotify.LoadUser();
                SpTitle.Text = "Conectado" + (Spotify.UserName != "" ? " como " + Spotify.UserName : "");
                SpStatus.Text = Spotify.LastError != "" ? Spotify.LastError : "A tecla controla o Spotify em qualquer aparelho";
            }
            else
            {
                SpTitle.Text = "Conta do Spotify";
                SpStatus.Text = Spotify.LastError != "" ? Spotify.LastError : "Controla a música em qualquer aparelho, até no celular";
            }
        }

        async void SpBtn_Click(object sender, RoutedEventArgs e)
        {
            if (Spotify.Connected) { Spotify.Logout(); Spotify.LastError = ""; UpdateSpotifyUi(); return; }
            var id = SpClientId.Text.Trim();
            if (id.Length < 20)
            {
                SpStatus.Text = "Cole o Client ID do teu app do Spotify primeiro.";
                SpClientId.Focus();
                return;
            }
            SpBtn.IsEnabled = false;
            SpStatus.Text = "Termine o login na janela do navegador…";
            bool ok = await Spotify.Login(id);
            SpBtn.IsEnabled = true;
            if (ok) Spotify.LastError = "";
            UpdateSpotifyUi();
            Activate();
            await Refresh();
        }

        async void Playlist_Click(object sender, RoutedEventArgs e)
        {
            if (Spotify.NeedsReconnect)
            {
                SpPlaylistBtn.IsEnabled = false;
                SpStatus.Text = "Termine o login na janela do navegador…";
                bool ok = await Spotify.Login(App.Cfg.SpClientId);
                SpPlaylistBtn.IsEnabled = true;
                if (ok) Spotify.LastError = "";
                UpdateSpotifyUi();
                Activate();
                if (!ok || Spotify.NeedsReconnect) return;
            }

            SpPlaylistBtn.IsEnabled = false;
            SpPlaylistText.Text = "Carregando…";
            var list = await Spotify.Playlists();
            SpPlaylistBtn.IsEnabled = true;
            UpdateSpotifyUi();
            if (list == null) { SpStatus.Text = Spotify.LastError; return; }

            var menu = new ContextMenu { PlacementTarget = SpPlaylistBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            var none = new MenuItem { Header = "Nenhuma", Icon = Icon("", 13), IsChecked = string.IsNullOrEmpty(App.Cfg.SpPlaylistUri) };
            none.Click += (s, a) => { App.Cfg.SpPlaylistUri = ""; App.Cfg.SpPlaylistName = ""; App.SaveCfg(); UpdateSpotifyUi(); };
            menu.Items.Add(none);

            // playlists feitas pelo Spotify (On Repeat, Daily Mix...) não aparecem na lista: usa o link
            var linkHeader = new StackPanel();
            linkHeader.Children.Add(new TextBlock { Text = "Usar link copiado" });
            linkHeader.Children.Add(new TextBlock { Text = "Pra On Repeat, Daily Mix e afins", FontSize = 12, Foreground = (Brush)FindResource("Secondary") });
            var link = new MenuItem { Header = linkHeader, Icon = Icon("", 13) };
            link.Click += async (s, a) =>
            {
                string clip = "";
                try { clip = Clipboard.GetText(); } catch { }
                var uri = Spotify.PlaylistUriFromLink(clip);
                if (uri == null)
                {
                    SpStatus.Text = "No Spotify, abre a playlist › ⋯ › Compartilhar › Copiar link da playlist. Depois clica aqui de novo.";
                    return;
                }
                var name = await Spotify.PlaylistName(uri) ?? "Playlist do link";
                App.Cfg.SpPlaylistUri = uri; App.Cfg.SpPlaylistName = name; App.SaveCfg();
                UpdateSpotifyUi();
                SpStatus.Text = "Playlist definida: " + name;
            };
            menu.Items.Add(link);
            menu.Items.Add(new Separator { Background = new SolidColorBrush(Color.FromArgb(0x20, 255, 255, 255)), Margin = new Thickness(4) });

            if (list.Count == 0) menu.Items.Add(new MenuItem { Header = "Você não tem playlists", IsEnabled = false });
            foreach (var p in list)
            {
                var pl = p;
                var header = new StackPanel();
                header.Children.Add(new TextBlock { Text = pl.Name, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis });
                if (pl.Tracks > 0) header.Children.Add(new TextBlock { Text = pl.Tracks + " músicas", FontSize = 12, Foreground = (Brush)FindResource("Secondary") });
                var mi = new MenuItem { Header = header, Icon = Icon("", 13), IsChecked = pl.Uri == App.Cfg.SpPlaylistUri };
                mi.Click += (s, a) => { App.Cfg.SpPlaylistUri = pl.Uri; App.Cfg.SpPlaylistName = pl.Name; App.SaveCfg(); UpdateSpotifyUi(); };
                menu.Items.Add(mi);
            }
            menu.IsOpen = true;
        }

        void CopyRedirect_Click(object s, RoutedEventArgs e)
        {
            try { Clipboard.SetText(Spotify.Redirect); SpStatus.Text = "Endereço copiado."; } catch { }
        }

        void OpenDashboard_Click(object s, RoutedEventArgs e)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://developer.spotify.com/dashboard") { UseShellExecute = true }); } catch { }
        }

        void Opt_Click(object sender, RoutedEventArgs e)
        {
            var c = App.Cfg;
            c.Suppress = OptSuppress.IsChecked == true;
            c.Osd = OptOsd.IsChecked == true;
            c.Startup = OptStartup.IsChecked == true;
            App.SaveCfg();
            App.ApplyStartup();
        }

        // ---------- Lista de teclas ----------
        KeyBind recordingBind;
        static readonly Brush Faint = new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255));
        static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        static TextBlock Icon(string g, double size = 14) =>
            new TextBlock { Text = g, FontFamily = IconFont, FontSize = size, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };

        void BuildRows()
        {
            BindList.Children.Clear();
            var list = App.Cfg.Bindings;
            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i];
                if (i > 0) BindList.Children.Add(new Border { Style = (Style)FindResource("Divider") });

                var row = new Grid { Margin = new Thickness(16, 10, 10, 10) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                // tecla (clica pra gravar outra)
                bool rec = recordingBind == b;
                var capText = new TextBlock
                {
                    Text = rec ? "Aperte uma tecla…" : (b.Vk == 0 ? "Definir" : Native.KeyName(b.Vk)),
                    FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
                };
                var cap = new Border
                {
                    MinWidth = 44, Height = 32, CornerRadius = new CornerRadius(4), Padding = new Thickness(12, 0, 12, 0),
                    Background = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)),
                    BorderBrush = rec ? (Brush)FindResource("Accent") : Faint,
                    BorderThickness = new Thickness(1, 1, 1, 2), Child = capText, Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = rec ? "Esc cancela" : "Clique pra trocar a tecla"
                };
                if (rec)
                {
                    var anim = new DoubleAnimation(1, 0.45, TimeSpan.FromSeconds(0.6)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
                    capText.BeginAnimation(OpacityProperty, anim);
                }
                cap.MouseLeftButtonUp += (s, e) => StartRecording(b);
                row.Children.Add(cap);

                var arrow = Icon("", 12);
                arrow.Margin = new Thickness(14, 0, 14, 0);
                arrow.Foreground = (Brush)FindResource("Secondary");
                Grid.SetColumn(arrow, 1);
                row.Children.Add(arrow);

                // ação (menu)
                var info = Actions.Info(b.Action);
                var actPanel = new Grid();
                actPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                actPanel.ColumnDefinitions.Add(new ColumnDefinition());
                actPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var ag = Icon(info.Glyph, 13); ag.Margin = new Thickness(0, 0, 10, 0);
                var al = new TextBlock { Text = info.Label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                var chev = Icon("", 10); chev.Margin = new Thickness(10, 0, 0, 0);
                Grid.SetColumn(al, 1); Grid.SetColumn(chev, 2);
                actPanel.Children.Add(ag); actPanel.Children.Add(al); actPanel.Children.Add(chev);
                var actBtn = new Button { Content = actPanel, HorizontalContentAlignment = HorizontalAlignment.Stretch, MinWidth = 170, HorizontalAlignment = HorizontalAlignment.Left };
                actBtn.Click += (s, e) => ShowActionMenu(actBtn, b);
                Grid.SetColumn(actBtn, 2);
                row.Children.Add(actBtn);

                // remover
                var del = new Button { Style = (Style)FindResource("Media"), Content = Icon("", 14), ToolTip = "Remover tecla", Margin = new Thickness(8, 0, 0, 0) };
                System.Windows.Automation.AutomationProperties.SetName(del, "Remover tecla");
                del.Click += (s, e) =>
                {
                    if (recordingBind == b) StopRecording();
                    App.Cfg.Bindings.Remove(b); App.SaveCfg(); BuildRows(); UpdateStatus();
                };
                Grid.SetColumn(del, 3);
                row.Children.Add(del);

                BindList.Children.Add(row);
            }
            if (list.Count == 0)
                BindList.Children.Add(new TextBlock { Text = "Nenhuma tecla ainda. Clique em Adicionar tecla.", Margin = new Thickness(16, 14, 16, 14), Foreground = (Brush)FindResource("Secondary") });
        }

        void ShowActionMenu(Button target, KeyBind b)
        {
            var menu = new ContextMenu { PlacementTarget = target, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var a in Actions.All)
            {
                var id = a.Id;
                var mi = new MenuItem { Header = a.Label, Icon = Icon(a.Glyph, 13), IsChecked = b.Action == id };
                mi.Click += (s, e) => { b.Action = id; App.SaveCfg(); BuildRows(); };
                menu.Items.Add(mi);
            }
            menu.IsOpen = true;
        }

        void Add_Click(object sender, RoutedEventArgs e)
        {
            // sugere uma ação que ainda não foi usada
            string act = "PlayPause";
            foreach (var a in Actions.All) if (!App.Cfg.Bindings.Exists(x => x.Action == a.Id)) { act = a.Id; break; }
            var b = new KeyBind { Vk = 0, Action = act };
            App.Cfg.Bindings.Add(b);
            App.SaveCfg();
            StartRecording(b);
        }

        void StartRecording(KeyBind b)
        {
            if (recordingBind == b) { StopRecording(); return; }
            recordingBind = b;
            BindHint.Text = "Aperte a tecla que você quer usar. Esc cancela.";
            Hook.Recorded = vk =>
            {
                if (vk != 0x1B)
                {
                    var other = App.Cfg.Bindings.Find(x => x != b && x.Vk == vk);
                    if (other != null)
                    {
                        BindHint.Text = $"A tecla {Native.KeyName(vk)} já está em uso. Escolha outra.";
                        recordingBind = null; Hook.Recorded = null;
                        if (b.Vk == 0) App.Cfg.Bindings.Remove(b);
                        App.SaveCfg(); BuildRows(); UpdateStatus();
                        return;
                    }
                    b.Vk = vk;
                }
                StopRecording();
            };
            BuildRows();
        }

        void StopRecording()
        {
            var b = recordingBind;
            recordingBind = null;
            Hook.Recorded = null;
            if (b != null && b.Vk == 0) App.Cfg.Bindings.Remove(b); // cancelou uma tecla nova
            App.SaveCfg();
            BindHint.Text = "Clique na tecla pra trocar. Cada tecla faz uma ação.";
            BuildRows();
            UpdateStatus();
        }
    }
}

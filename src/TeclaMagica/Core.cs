using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;

namespace TeclaMagica
{
    // ---------- Hook global de teclado ----------
    public static class Hook
    {
        delegate IntPtr Proc(int n, IntPtr w, IntPtr l);
        [StructLayout(LayoutKind.Sequential)] struct KB { public uint vk, scan, flags, time; public IntPtr extra; }

        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, Proc fn, IntPtr mod, uint tid);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int n, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

        static readonly Proc proc = Callback;
        static IntPtr handle;
        static readonly System.Collections.Generic.HashSet<int> downKeys = new();

        public static bool Enabled = true;
        public static Action<int> Recorded;     // != null enquanto grava uma nova tecla
        public static event Action<int, bool> Triggered;

        public static void Install() => handle = SetWindowsHookEx(13, proc, GetModuleHandle(null), 0);
        public static void Uninstall() { if (handle != IntPtr.Zero) UnhookWindowsHookEx(handle); }

        static IntPtr Callback(int n, IntPtr w, IntPtr l)
        {
            if (n >= 0)
            {
                var k = Marshal.PtrToStructure<KB>(l);
                bool injected = (k.flags & 0x10) != 0;
                int msg = (int)w;
                bool down = msg == 0x100 || msg == 0x104;
                int vk = (int)k.vk;

                if (!injected)
                {
                    var rec = Recorded;
                    if (rec != null && down && vk is not (0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5))
                    {
                        Recorded = null;
                        downKeys.Add(vk);
                        Dispatch(() => rec(vk));
                        return (IntPtr)1;
                    }
                    bool bound = Enabled && App.Cfg.Bindings.Exists(b => b.Vk == vk);
                    if (bound)
                    {
                        if (down)
                        {
                            if (downKeys.Add(vk))
                            {
                                bool shift = (GetAsyncKeyState(0x10) & 0x8000) != 0;
                                Dispatch(() => Triggered?.Invoke(vk, shift));
                            }
                        }
                        else downKeys.Remove(vk);
                        if (App.Cfg.Suppress) return (IntPtr)1;
                    }
                    else if (!down) downKeys.Remove(vk);
                }
            }
            return CallNextHookEx(handle, n, w, l);
        }

        static void Dispatch(Action a) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(a);
    }

    // ---------- Envio das teclas de mídia ----------
    public static class Actions
    {
        // ação -> (ícone, nome)
        public static readonly (string Id, string Glyph, string Label)[] All =
        {
            ("PlayPause", "", "Tocar/Pausar"),
            ("Next", "", "Próxima faixa"),
            ("Prev", "", "Faixa anterior"),
            ("Mute", "", "Mudo"),
            ("VolDown", "", "Volume −"),
            ("VolUp", "", "Volume +"),
        };
        public static (string Id, string Glyph, string Label) Info(string id)
        {
            foreach (var a in All) if (a.Id == id) return a;
            return All[0];
        }

        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        public static async Task Run(string act)
        {
            if (await Media.Control(act)) return;
            byte vk = act switch
            {
                "Next" => 0xB0, "Prev" => 0xB1, "Mute" => 0xAD,
                "VolDown" => 0xAE, "VolUp" => 0xAF, _ => 0xB3
            };
            keybd_event(vk, 0, 1, UIntPtr.Zero);
            keybd_event(vk, 0, 1 | 2, UIntPtr.Zero);
        }
    }

    // ---------- Info da música tocando (Spotify etc.) ----------
    public class MediaInfo
    {
        public bool Has, Playing;
        public string Title = "", Artist = "", App = "";
        public BitmapImage Art;
        public TimeSpan Pos, Dur;
    }

    public static class Media
    {
        static GlobalSystemMediaTransportControlsSessionManager mgr;
        static readonly System.Collections.Generic.HashSet<string> pausedByUs = new();
        static bool spotifyPausedByUs;
        static string artKey; static BitmapImage art;
        static string spArtUrl; static BitmapImage spArt;

        // relógio próprio pra barra de progresso das sessões do Windows
        static string posKey; static TimeSpan anchorPos; static DateTime anchorAt; static TimeSpan lastRawPos;

        public static async Task Init()
        {
            try { mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); } catch { }
        }

        static bool IsPlaying(GlobalSystemMediaTransportControlsSession s)
        {
            try { return s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
            catch { return false; }
        }

        static System.Collections.Generic.IReadOnlyList<GlobalSystemMediaTransportControlsSession> Sessions()
        {
            try { return mgr?.GetSessions() ?? (System.Collections.Generic.IReadOnlyList<GlobalSystemMediaTransportControlsSession>)Array.Empty<GlobalSystemMediaTransportControlsSession>(); }
            catch { return Array.Empty<GlobalSystemMediaTransportControlsSession>(); }
        }

        static GlobalSystemMediaTransportControlsSession PlayingSession()
        {
            var cur = mgr?.GetCurrentSession();
            if (cur != null && IsPlaying(cur)) return cur;
            foreach (var s in Sessions()) if (IsPlaying(s)) return s;
            return null;
        }

        // Controla tudo: Spotify da conta (qualquer aparelho) + qualquer áudio do PC
        public static async Task<bool> Control(string act)
        {
            if (mgr == null) await Init();
            var sp = await Spotify.Get(force: true);
            bool spPlaying = sp != null && sp.Has && sp.Playing;
            var local = PlayingSession();

            if (act == "PlayPause")
            {
                if (spPlaying || local != null)
                {
                    // pausa tudo que está tocando e lembra quem foi
                    pausedByUs.Clear();
                    spotifyPausedByUs = false;
                    foreach (var s in Sessions())
                        if (IsPlaying(s)) { pausedByUs.Add(s.SourceAppUserModelId ?? ""); try { await s.TryPauseAsync(); } catch { } }
                    if (spPlaying) { spotifyPausedByUs = await Spotify.Do("pause"); }
                    return true;
                }
                // nada tocando: volta o que a gente pausou
                bool did = false;
                foreach (var s in Sessions())
                    if (pausedByUs.Contains(s.SourceAppUserModelId ?? "")) { try { await s.TryPlayAsync(); did = true; } catch { } }
                if (spotifyPausedByUs || (!did && sp != null && sp.Has)) { if (await Spotify.Do("play")) did = true; }
                pausedByUs.Clear(); spotifyPausedByUs = false;
                if (did) return true;
                // nada pra retomar (Spotify parado faz tempo / nenhum aparelho ativo): toca a playlist padrão
                if (await Spotify.PlayDefaultPlaylist()) return true;
                // nada pra retomar: dá play no último player do Windows
                var cur = mgr?.GetCurrentSession();
                if (cur != null) { try { return await cur.TryTogglePlayPauseAsync(); } catch { } }
                return false;
            }

            if (act == "Next" || act == "Prev")
            {
                if (local != null)
                {
                    try { return act == "Next" ? await local.TrySkipNextAsync() : await local.TrySkipPreviousAsync(); } catch { }
                }
                if (sp != null && sp.Has) return await Spotify.Do(act == "Next" ? "next" : "previous");
                var cur = mgr?.GetCurrentSession();
                if (cur != null) { try { return act == "Next" ? await cur.TrySkipNextAsync() : await cur.TrySkipPreviousAsync(); } catch { } }
            }
            return false;
        }

        public static async Task<MediaInfo> Get()
        {
            if (mgr == null) await Init();
            var local = PlayingSession();
            var sp = await Spotify.Get();

            // Spotify da conta ganha quando está tocando, ou quando nada toca no PC
            if (sp != null && sp.Has && (sp.Playing || local == null))
            {
                var i = new MediaInfo
                {
                    Has = true, Playing = sp.Playing, Title = sp.Title, Artist = sp.Artist,
                    App = "Spotify" + (string.IsNullOrEmpty(sp.Device) ? "" : " em " + sp.Device),
                    Pos = sp.Pos, Dur = sp.Dur
                };
                if (sp.ArtUrl != spArtUrl)
                {
                    spArtUrl = sp.ArtUrl;
                    spArt = null;
                    if (!string.IsNullOrEmpty(sp.ArtUrl)) try { spArt = new BitmapImage(new Uri(sp.ArtUrl)); } catch { }
                }
                i.Art = spArt;
                return i;
            }
            return await GetLocal(local ?? mgr?.GetCurrentSession());
        }

        static async Task<MediaInfo> GetLocal(GlobalSystemMediaTransportControlsSession s)
        {
            var info = new MediaInfo();
            if (s == null) return info;
            try
            {
                var sid = s.SourceAppUserModelId ?? "";
                bool playing = IsPlaying(s);
                var p = await s.TryGetMediaPropertiesAsync();
                info.Has = true;
                info.Playing = playing;
                info.Title = p.Title ?? "";
                info.Artist = p.Artist ?? "";

                var low = sid.ToLowerInvariant();
                var app = sid.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? sid[..^4] : sid;
                if (app.Contains('!')) app = app[(app.LastIndexOf('!') + 1)..];
                info.App = low.Contains("chrome") ? "Chrome" : low.Contains("msedge") ? "Edge" : low.Contains("firefox") ? "Firefox"
                         : low.Contains("opera") ? "Opera" : low.Contains("brave") ? "Brave"
                         : app.Length > 0 ? char.ToUpper(app[0]) + app[1..] : "";

                try
                {
                    var tl = s.GetTimelineProperties();
                    info.Dur = tl.EndTime - tl.StartTime;
                    var raw = tl.Position;
                    string pk = sid + "|" + info.Title + "|" + info.Artist;
                    var now = DateTime.Now;
                    if (pk != posKey || raw != lastRawPos) { posKey = pk; lastRawPos = raw; anchorPos = raw; anchorAt = now; }
                    if (playing) info.Pos = anchorPos + (now - anchorAt);
                    else { info.Pos = anchorPos; anchorAt = now; }
                    if (info.Pos < TimeSpan.Zero) info.Pos = TimeSpan.Zero;
                    if (info.Dur > TimeSpan.Zero && info.Pos > info.Dur) info.Pos = info.Dur;
                }
                catch { }

                string key = info.Title + "|" + info.Artist;
                if (key != artKey)
                {
                    artKey = key;
                    art = null;
                    if (p.Thumbnail != null)
                    {
                        using var ras = await p.Thumbnail.OpenReadAsync();
                        using var st = ras.AsStream();
                        var ms = new MemoryStream();
                        await st.CopyToAsync(ms);
                        ms.Position = 0;
                        var bi = new BitmapImage();
                        bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.StreamSource = ms; bi.EndInit(); bi.Freeze();
                        art = bi;
                    }
                }
                info.Art = art;
            }
            catch { }
            return info;
        }
    }

    // ---------- Coisas nativas do Windows ----------
    public static class Native
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
        [StructLayout(LayoutKind.Sequential)] struct MARGINS { public int l, r, t, b; }
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetKeyNameText(int lParam, StringBuilder sb, int size);

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);

        // O Windows não deixa app em segundo plano roubar o foco (só pisca na barra).
        // Grudar na thread da janela da frente libera o SetForegroundWindow.
        public static void ForceForeground(Window w)
        {
            var h = new WindowInteropHelper(w).Handle;
            var fg = GetForegroundWindow();
            uint fgThread = GetWindowThreadProcessId(fg, IntPtr.Zero);
            uint me = GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            try
            {
                ShowWindow(h, 9); // SW_RESTORE
                BringWindowToTop(h);
                SetForegroundWindow(h);
                w.Topmost = true; w.Topmost = false;
                w.Activate();
            }
            finally { if (attached) AttachThreadInput(me, fgThread, false); }
        }

        public static void ApplyMica(Window w)
        {
            var h = new WindowInteropHelper(w).Handle;
            HwndSource.FromHwnd(h).CompositionTarget.BackgroundColor = Colors.Transparent;
            int dark = 1; DwmSetWindowAttribute(h, 20, ref dark, 4);
            int mica = 2; DwmSetWindowAttribute(h, 38, ref mica, 4);
            var m = new MARGINS { l = -1, r = -1, t = -1, b = -1 };
            DwmExtendFrameIntoClientArea(h, ref m);
        }

        // Cor de destaque do Windows (tom claro usado no modo escuro)
        public static Color AccentColor()
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
                if (k?.GetValue("AccentPalette") is byte[] p && p.Length >= 8) return Color.FromRgb(p[4], p[5], p[6]);
            }
            catch { }
            return Color.FromRgb(0x4C, 0xC2, 0xFF);
        }

        public static string KeyName(int vk)
        {
            uint sc = MapVirtualKey((uint)vk, 0);
            bool ext = vk is >= 0x21 and <= 0x2E or 0x5B or 0x5C or 0x6F or 0x90;
            var sb = new StringBuilder(64);
            int len = GetKeyNameText((int)(sc << 16 | (ext ? 1u << 24 : 0)), sb, 64);
            string name = len > 0 ? sb.ToString() : "";
            if (name.Trim().Length == 0) name = "Tecla " + vk.ToString("X2");
            return name.Length == 1 ? name.ToUpper() : name;
        }
    }

    // ---------- Pop-up na tela (tipo o do volume do Windows) ----------
    public class Osd : Window
    {
        readonly TextBlock glyph = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 20, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };
        readonly TextBlock title = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = Brushes.White };
        readonly TextBlock sub = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255)), MaxWidth = 300, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly Border art = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Color.FromArgb(0x20, 255, 255, 255)) };
        readonly DispatcherTimer hide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };

        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);

        public Osd()
        {
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
            Topmost = true; ShowInTaskbar = false; ShowActivated = false; Focusable = false;
            SizeToContent = SizeToContent.WidthAndHeight; Opacity = 0;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

            art.Child = glyph;
            var text = new StackPanel { Margin = new Thickness(12, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(title); text.Children.Add(sub);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(art); row.Children.Add(text);
            Content = new Border
            {
                Margin = new Thickness(16), Padding = new Thickness(12, 10, 18, 10), CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x2B, 0x2B, 0x2B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), BorderThickness = new Thickness(1),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.45 },
                Child = row
            };
            hide.Tick += (s, e) => { hide.Stop(); Fade(0, () => Hide()); };
            SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x08000000 | 0x20 | 0x80); // NOACTIVATE | TRANSPARENT | TOOLWINDOW
            };
        }

        public void Pop(string g, string t, string s, BitmapImage img = null)
        {
            title.Text = t; sub.Text = s;
            sub.Visibility = string.IsNullOrEmpty(s) ? Visibility.Collapsed : Visibility.Visible;
            if (img != null) { art.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill }; glyph.Text = ""; }
            else { art.Background = new SolidColorBrush(Color.FromArgb(0x20, 255, 255, 255)); glyph.Text = g; }
            if (!IsVisible) Show();
            UpdateLayout();
            var wa = SystemParameters.WorkArea;
            Left = wa.Left + (wa.Width - ActualWidth) / 2;
            Top = wa.Bottom - ActualHeight - 40;
            Fade(1, null);
            hide.Stop(); hide.Start();
        }

        void Fade(double to, Action done)
        {
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(to > 0 ? 120 : 250));
            if (done != null) a.Completed += (s, e) => { if (Opacity == 0) done(); };
            BeginAnimation(OpacityProperty, a);
        }
    }
}
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KeyTune
{
    // Integração com a API oficial do Spotify (controla a música em qualquer aparelho: celular, PC, etc.)
    // Login com PKCE: não precisa de senha nem "client secret", só o Client ID do app criado no painel do Spotify.
    public static class Spotify
    {
        public const string Redirect = "http://127.0.0.1:8888/callback";
        const string Scopes = "user-read-playback-state user-modify-playback-state user-read-currently-playing playlist-read-private playlist-read-collaborative";

        // conectou antes da função de playlist existir? precisa reconectar pra liberar
        public static bool NeedsReconnect => Connected && !App.Cfg.SpScopes.Contains("playlist-read-private");

        static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        static string access;
        static DateTime accessExp;
        public static string LastError = "";
        public static string UserName = "";

        public class State
        {
            public bool Has, Playing;
            public string Title = "", Artist = "", Device = "", ArtUrl = "";
            public TimeSpan Pos, Dur;
            public DateTime At;
        }
        static State cache;
        static DateTime cacheAt;

        public static bool Connected => !string.IsNullOrEmpty(App.Cfg.SpRefresh) && !string.IsNullOrEmpty(App.Cfg.SpClientId);

        static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        // ---------- Login ----------
        public static async Task<bool> Login(string clientId)
        {
            LastError = "";
            string verifier = B64Url(RandomNumberGenerator.GetBytes(48));
            string challenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            string state = B64Url(RandomNumberGenerator.GetBytes(12));

            var listener = new TcpListener(IPAddress.Loopback, 8888);
            try { listener.Start(); }
            catch { LastError = "A porta 8888 está ocupada por outro programa."; return false; }

            string code = null;
            try
            {
                string url = "https://accounts.spotify.com/authorize?response_type=code"
                           + "&client_id=" + Uri.EscapeDataString(clientId)
                           + "&scope=" + Uri.EscapeDataString(Scopes)
                           + "&redirect_uri=" + Uri.EscapeDataString(Redirect)
                           + "&code_challenge_method=S256&code_challenge=" + challenge
                           + "&state=" + state;
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                while (code == null)
                {
                    using var client = await listener.AcceptTcpClientAsync(cts.Token);
                    using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, true);
                    string line = await reader.ReadLineAsync() ?? "";
                    var parts = line.Split(' ');
                    string target = parts.Length > 1 ? parts[1] : "";
                    bool ok = false; string msg;
                    if (target.StartsWith("/callback"))
                    {
                        var q = System.Web.HttpUtility.ParseQueryString(target.Contains('?') ? target[(target.IndexOf('?') + 1)..] : "");
                        if (q["state"] == state && !string.IsNullOrEmpty(q["code"])) { code = q["code"]; ok = true; }
                        else LastError = q["error"] == "access_denied" ? "Você cancelou o login." : "O Spotify recusou o login (" + q["error"] + ").";
                        msg = ok ? "Pronto! Conta conectada. Pode fechar esta aba e voltar pro KeyTune."
                                 : "Não deu certo: " + WebUtility.HtmlEncode(LastError);
                    }
                    else msg = "";
                    string html = "<!doctype html><meta charset=utf-8><title>KeyTune</title>"
                                + "<body style=\"font-family:Segoe UI,sans-serif;background:#202020;color:#fff;display:grid;place-items:center;height:100vh;margin:0\">"
                                + "<p style=\"font-size:18px\">" + msg + "</p>";
                    var body = Encoding.UTF8.GetBytes(html);
                    var head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(head);
                    await stream.WriteAsync(body);
                    if (target.StartsWith("/callback") && !ok) return false;
                }
            }
            catch (OperationCanceledException) { LastError = "O login demorou demais. Tenta de novo."; return false; }
            catch (Exception ex) { LastError = ex.Message; return false; }
            finally { listener.Stop(); }

            var res = await http.PostAsync("https://accounts.spotify.com/api/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = Redirect,
                ["client_id"] = clientId, ["code_verifier"] = verifier
            }));
            if (!await ReadToken(res)) return false;
            App.Cfg.SpClientId = clientId;
            App.SaveCfg();
            await LoadUser();
            return true;
        }

        public static void Logout()
        {
            App.Cfg.SpRefresh = "";
            App.SaveCfg();
            access = null; cache = null; UserName = "";
        }

        static async Task<bool> ReadToken(HttpResponseMessage res)
        {
            var txt = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode)
            {
                LastError = txt.Contains("invalid_client") ? "Client ID inválido." : "Falha no login do Spotify.";
                return false;
            }
            using var doc = JsonDocument.Parse(txt);
            var r = doc.RootElement;
            access = r.GetProperty("access_token").GetString();
            accessExp = DateTime.Now.AddSeconds(r.GetProperty("expires_in").GetInt32() - 60);
            if (r.TryGetProperty("scope", out var sc) && sc.GetString() is string scs && scs.Length > 0) App.Cfg.SpScopes = scs;
            if (r.TryGetProperty("refresh_token", out var rt) && rt.GetString() is string s && s.Length > 0)
                App.Cfg.SpRefresh = s;
            App.SaveCfg();
            return true;
        }

        // Uma renovação por vez: o Spotify troca o refresh token a cada uso, então dois pedidos
        // ao mesmo tempo fariam o segundo usar uma chave já trocada (e parecer que o login expirou).
        static readonly SemaphoreSlim refreshLock = new SemaphoreSlim(1, 1);
        static int badGrants;

        static async Task<string> Token()
        {
            if (access != null && DateTime.Now < accessExp) return access;
            if (!Connected) return null;
            await refreshLock.WaitAsync();
            try
            {
                if (access != null && DateTime.Now < accessExp) return access; // outro pedido já renovou
                string used = App.Cfg.SpRefresh;
                var res = await http.PostAsync("https://accounts.spotify.com/api/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token", ["refresh_token"] = used, ["client_id"] = App.Cfg.SpClientId
                }));
                if ((int)res.StatusCode == 400)
                {
                    var body = await res.Content.ReadAsStringAsync();
                    // Só desconecta se o Spotify recusar a MESMA chave várias vezes (acesso revogado de verdade).
                    // Qualquer outra falha (sem internet no boot, instabilidade) só tenta de novo depois.
                    if (body.Contains("invalid_grant") && used == App.Cfg.SpRefresh && ++badGrants >= 3)
                    {
                        Logout();
                        LastError = "O Spotify cancelou o acesso. Conecte de novo.";
                    }
                    return null;
                }
                if (!res.IsSuccessStatusCode) return null;
                badGrants = 0;
                return await ReadToken(res) ? access : null;
            }
            catch { return null; } // sem internet (ex.: logo depois de ligar o PC): tenta no próximo ciclo
            finally { refreshLock.Release(); }
        }

        static async Task<HttpResponseMessage> Api(HttpMethod m, string path, string json = null)
        {
            var tok = await Token();
            if (tok == null) return null;
            var req = new HttpRequestMessage(m, "https://api.spotify.com" + path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tok);
            if (json != null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            else if (m != HttpMethod.Get) req.Content = new StringContent("");
            return await http.SendAsync(req);
        }

        // ---------- Playlists ----------
        public class Playlist { public string Name = "", Uri = ""; public int Tracks; }

        public static async Task<List<Playlist>> Playlists()
        {
            var list = new List<Playlist>();
            try
            {
                for (int offset = 0; offset < 300; offset += 50)
                {
                    var r = await Api(HttpMethod.Get, $"/v1/me/playlists?limit=50&offset={offset}");
                    if (r == null) return null;
                    if (!r.IsSuccessStatusCode)
                    {
                        LastError = (int)r.StatusCode is 401 or 403 ? "Reconecte o Spotify pra liberar as playlists." : "Não consegui carregar as playlists.";
                        return null;
                    }
                    using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
                    var items = doc.RootElement.GetProperty("items");
                    foreach (var it in items.EnumerateArray())
                    {
                        if (it.ValueKind != JsonValueKind.Object) continue;
                        var p = new Playlist { Name = it.GetProperty("name").GetString() ?? "", Uri = it.GetProperty("uri").GetString() ?? "" };
                        if (it.TryGetProperty("tracks", out var tr) && tr.ValueKind == JsonValueKind.Object && tr.TryGetProperty("total", out var tt)) p.Tracks = tt.GetInt32();
                        list.Add(p);
                    }
                    if (items.GetArrayLength() < 50) break;
                }
            }
            catch { return null; }
            return list;
        }

        // Link copiado do Spotify (Compartilhar > Copiar link) -> spotify:playlist:ID
        public static string PlaylistUriFromLink(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            text = text.Trim();
            var m = System.Text.RegularExpressions.Regex.Match(text, @"(?:open\.spotify\.com/(?:[\w-]+/)?playlist/|spotify:playlist:)([A-Za-z0-9]{10,})");
            return m.Success ? "spotify:playlist:" + m.Groups[1].Value : null;
        }

        // Nome da playlist (playlists feitas pelo Spotify às vezes não deixam ler: aí volta null)
        public static async Task<string> PlaylistName(string uri)
        {
            try
            {
                var id = uri.Substring(uri.LastIndexOf(':') + 1);
                var r = await Api(HttpMethod.Get, $"/v1/playlists/{id}?fields=name");
                if (r == null || !r.IsSuccessStatusCode) return null;
                using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
                return doc.RootElement.GetProperty("name").GetString();
            }
            catch { return null; }
        }

        // Toca a playlist padrão: no aparelho ativo, senão no último usado, senão no primeiro disponível
        public static async Task<bool> PlayDefaultPlaylist()
        {
            var uri = App.Cfg.SpPlaylistUri;
            if (!Connected || string.IsNullOrEmpty(uri)) return false;
            try
            {
                var r = await Api(HttpMethod.Get, "/v1/me/player/devices");
                if (r == null || !r.IsSuccessStatusCode) return false;
                using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
                string pick = null, byName = null, first = null;
                foreach (var d in doc.RootElement.GetProperty("devices").EnumerateArray())
                {
                    if (d.TryGetProperty("is_restricted", out var rs) && rs.ValueKind == JsonValueKind.True) continue;
                    var id = d.GetProperty("id").GetString();
                    if (string.IsNullOrEmpty(id)) continue;
                    first ??= id;
                    if (d.GetProperty("name").GetString() == App.Cfg.SpLastDevice) byName = id;
                    if (d.TryGetProperty("is_active", out var ac) && ac.ValueKind == JsonValueKind.True) pick = id;
                }
                var dev = pick ?? byName ?? first;
                if (dev == null) { LastError = "Abre o Spotify em algum aparelho (celular ou PC) pra ele tocar a playlist."; return false; }

                var json = JsonSerializer.Serialize(new Dictionary<string, string> { ["context_uri"] = uri });
                var p = await Api(HttpMethod.Put, "/v1/me/player/play?device_id=" + Uri.EscapeDataString(dev), json);
                if (p != null && p.IsSuccessStatusCode)
                {
                    LastError = "";
                    cache = new State { Has = true, Playing = true, At = DateTime.Now, Title = App.Cfg.SpPlaylistName };
                    cacheAt = DateTime.Now.AddSeconds(-1.5); // busca a música real logo em seguida
                    return true;
                }
                LastError = p?.StatusCode == HttpStatusCode.Forbidden ? "O Spotify só deixa controlar com conta Premium." : "Não consegui tocar a playlist.";
            }
            catch { }
            return false;
        }

        public static async Task LoadUser()
        {
            try
            {
                var r = await Api(HttpMethod.Get, "/v1/me");
                if (r == null || !r.IsSuccessStatusCode) return;
                using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
                UserName = doc.RootElement.TryGetProperty("display_name", out var n) ? n.GetString() ?? "" : "";
            }
            catch { }
        }

        // ---------- Estado do player ----------
        public static async Task<State> Get(bool force = false)
        {
            if (!Connected) return null;
            if (cache != null && ((!force && (DateTime.Now - cacheAt).TotalSeconds < 2.5) || (DateTime.Now - lastCmd).TotalSeconds < 3))
                return Now(cache);
            try
            {
                var r = await Api(HttpMethod.Get, "/v1/me/player?additional_types=episode");
                if (r == null) return null;
                if (r.StatusCode == HttpStatusCode.NoContent) cache = new State();
                else if (r.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
                    var root = doc.RootElement;
                    var st = new State { At = DateTime.Now };
                    st.Playing = root.TryGetProperty("is_playing", out var ip) && ip.ValueKind == JsonValueKind.True;
                    if (root.TryGetProperty("progress_ms", out var pm) && pm.ValueKind == JsonValueKind.Number) st.Pos = TimeSpan.FromMilliseconds(pm.GetDouble());
                    if (root.TryGetProperty("device", out var dev) && dev.ValueKind == JsonValueKind.Object) st.Device = dev.GetProperty("name").GetString() ?? "";
                    if (st.Device.Length > 0 && st.Device != App.Cfg.SpLastDevice) { App.Cfg.SpLastDevice = st.Device; App.SaveCfg(); }
                    if (root.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object)
                    {
                        st.Has = true;
                        st.Title = item.GetProperty("name").GetString() ?? "";
                        st.Dur = TimeSpan.FromMilliseconds(item.GetProperty("duration_ms").GetDouble());
                        var names = new List<string>();
                        if (item.TryGetProperty("artists", out var ar)) foreach (var a in ar.EnumerateArray()) names.Add(a.GetProperty("name").GetString());
                        else if (item.TryGetProperty("show", out var sh)) names.Add(sh.GetProperty("name").GetString());
                        st.Artist = string.Join(", ", names);
                        JsonElement imgs = default;
                        bool hasImgs = (item.TryGetProperty("album", out var al) && al.TryGetProperty("images", out imgs))
                                       || item.TryGetProperty("images", out imgs);
                        if (hasImgs && imgs.ValueKind == JsonValueKind.Array && imgs.GetArrayLength() > 0)
                            st.ArtUrl = imgs[imgs.GetArrayLength() > 1 ? 1 : 0].GetProperty("url").GetString() ?? "";
                    }
                    else st.Has = st.Device.Length > 0;
                    cache = st;
                }
                cacheAt = DateTime.Now;
            }
            catch { }
            return cache == null ? null : Now(cache);
        }

        // posição atual estimada (a API só manda de tempos em tempos)
        static State Now(State s)
        {
            var c = (State)s.MemberwiseCloneHelper();
            if (c.Playing && c.At != default) c.Pos += DateTime.Now - c.At;
            if (c.Dur > TimeSpan.Zero && c.Pos > c.Dur) c.Pos = c.Dur;
            return c;
        }
        static object MemberwiseCloneHelper(this State s) => new State
        {
            Has = s.Has, Playing = s.Playing, Title = s.Title, Artist = s.Artist, Device = s.Device,
            ArtUrl = s.ArtUrl, Pos = s.Pos, Dur = s.Dur, At = s.At
        };

        // ---------- Comandos ----------
        public static async Task<bool> Do(string cmd)
        {
            try
            {
                var m = cmd is "play" or "pause" ? HttpMethod.Put : HttpMethod.Post;
                var r = await Api(m, "/v1/me/player/" + cmd);
                if (r == null) return false;
                if (r.IsSuccessStatusCode)
                {
                    // atualização otimista: a API demora pra refletir, e sem isso a próxima tecla erraria
                    if (cache != null)
                    {
                        var now = Now(cache);
                        if (cmd == "pause") { now.Playing = false; now.At = DateTime.Now; }
                        else if (cmd == "play") { now.Playing = true; now.At = DateTime.Now; }
                        else { now.Pos = TimeSpan.Zero; now.At = DateTime.Now; }
                        cache = now;
                        cacheAt = DateTime.Now;
                    }
                    // depois de pular faixa, busca a música nova logo; play/pause segura o estado otimista
                    lastCmd = cmd is "next" or "previous" ? DateTime.MinValue : DateTime.Now;
                    if (cmd is "next" or "previous") cacheAt = DateTime.Now.AddSeconds(-1.8);
                    LastError = "";
                    return true;
                }
                LastError = r.StatusCode == HttpStatusCode.Forbidden ? "O Spotify só deixa controlar com conta Premium."
                          : r.StatusCode == HttpStatusCode.NotFound ? "Nenhum aparelho com o Spotify aberto."
                          : "O Spotify recusou o comando.";
                return false;
            }
            catch { return false; }
        }

        static DateTime lastCmd = DateTime.MinValue;
    }
}

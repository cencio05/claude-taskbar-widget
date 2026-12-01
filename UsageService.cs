using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudeTaskbar;

internal enum UsageState { Unknown, NotLoggedIn, Ok, Error }

internal sealed class UsageSnapshot
{
    public double? SessionPct { get; set; }
    public DateTimeOffset? SessionReset { get; set; }
    public double? WeekPct { get; set; }
    public DateTimeOffset? WeekReset { get; set; }
    public DateTimeOffset FetchedAt { get; set; }
}

/// <summary>
/// OAuth credentials written by Claude Code ("claude auth login"). The widget uses its own login,
/// stored in a dedicated CLAUDE_CONFIG_DIR so it never touches the desktop app's sessions.
/// </summary>
internal sealed class Credentials
{
    public string FilePath;
    public bool Owned;           // our own login: we may refresh it and write it back
    JsonNode _root;
    public string AccessToken, RefreshToken;
    public long ExpiresAt;       // unix ms
    public string[] Scopes = Array.Empty<string>();

    public static string OwnPath => Path.Combine(AppPaths.AuthDir, ".credentials.json");
    public static string SharedPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", ".credentials.json");

    public bool CanRefresh => Owned && !string.IsNullOrEmpty(RefreshToken);
    public bool ExpiresSoon => ExpiresAt > 0 && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() > ExpiresAt - 5 * 60 * 1000;

    public static Credentials Load()
    {
        foreach (var (path, owned) in new[] { (OwnPath, true), (SharedPath, false) })
        {
            try
            {
                if (!File.Exists(path)) continue;
                var root = JsonNode.Parse(File.ReadAllText(path));
                var o = root?["claudeAiOauth"];
                var at = Str(o?["accessToken"]);
                if (string.IsNullOrEmpty(at)) continue;
                return new Credentials
                {
                    FilePath = path,
                    Owned = owned,
                    _root = root,
                    AccessToken = at,
                    RefreshToken = Str(o["refreshToken"]),
                    ExpiresAt = (long)(UsageService.Num(o["expiresAt"]) ?? 0),
                    Scopes = (o["scopes"] as JsonArray)?.Select(Str).Where(s => s != null).ToArray() ?? Array.Empty<string>(),
                };
            }
            catch (Exception ex) { Log.Write($"credentials read failed ({(owned ? "own" : "shared")}): {ex.GetType().Name}"); }
        }
        return null;
    }

    static string Str(JsonNode n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public void Save()
    {
        var o = _root["claudeAiOauth"];
        o["accessToken"] = AccessToken;
        o["refreshToken"] = RefreshToken;
        o["expiresAt"] = ExpiresAt;
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, _root.ToJsonString());
        File.Move(tmp, FilePath, true);
    }
}

internal sealed class UsageService
{
    const string UsageUrl = "https://api.anthropic.com/api/oauth/usage";
    const string TokenUrl = "https://platform.claude.com/v1/oauth/token";
    const string ClientId = "9d1c250a-e61b-44d9-88ed-5944d1962f5e";
    const string OAuthBeta = "oauth-2025-04-20";

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public UsageSnapshot Current { get; private set; }
    public bool IsFresh { get; private set; }
    public UsageState State { get; private set; } = UsageState.Unknown;
    public string LastError { get; private set; }
    public bool Busy { get; private set; }
    public event Action Changed;

    DateTime _nextFetch = DateTime.Now.AddSeconds(1);
    int _failures;
    public TimeSpan RefreshInterval { get; private set; } = TimeSpan.FromSeconds(60);
    public TimeSpan MaxRetryDelay { get; private set; } = TimeSpan.FromMinutes(15);

    /// <summary>Applies the timings from config.jsonc; a shorter interval takes effect right away.</summary>
    public void ApplyTimings(TimeSpan interval, TimeSpan maxRetry)
    {
        RefreshInterval = interval;
        MaxRetryDelay = maxRetry;
        var latest = DateTime.Now + (State == UsageState.Error ? MaxRetryDelay : RefreshInterval);
        if (_nextFetch > latest) _nextFetch = latest;
    }

    public static bool HasOwnLogin => File.Exists(Credentials.OwnPath);

    internal void SetPreview(UsageSnapshot snapshot, bool fresh = true)
    {
        Current = snapshot;
        IsFresh = fresh;
        State = UsageState.Ok;
    }

    public void LoadCache()
    {
        try
        {
            if (File.Exists(AppPaths.UsageCacheFile))
                Current = JsonSerializer.Deserialize<UsageSnapshot>(File.ReadAllText(AppPaths.UsageCacheFile));
        }
        catch (Exception ex) { Log.Write("usage cache read failed: " + ex.Message); }
    }

    void SaveCache()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(AppPaths.UsageCacheFile, JsonSerializer.Serialize(Current));
        }
        catch (Exception ex) { Log.Write("usage cache write failed: " + ex.Message); }
    }

    /// <summary>Called every second by the UI: decides when to poll.</summary>
    public void Tick()
    {
        var now = DateTime.Now;
        if (State == UsageState.NotLoggedIn && _nextFetch > now.AddSeconds(5)
            && (File.Exists(Credentials.OwnPath) || File.Exists(Credentials.SharedPath)))
            _nextFetch = now.AddSeconds(3);

        // A window just reset: fetch shortly after so the bar drops back without waiting.
        foreach (var reset in new[] { Current?.SessionReset, Current?.WeekReset })
        {
            if (reset is { } r && r.LocalDateTime < now && Current.FetchedAt < r && _nextFetch > now.AddSeconds(30))
                _nextFetch = now.AddSeconds(20);
        }

        if (!Busy && now >= _nextFetch) _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (Busy) return;
        Busy = true;
        Changed?.Invoke();
        try
        {
            var cred = Credentials.Load();
            if (cred == null)
            {
                State = UsageState.NotLoggedIn;
                LastError = null;
                _nextFetch = DateTime.Now + RefreshInterval;
                return;
            }

            if (cred.CanRefresh && cred.ExpiresSoon) await RefreshTokenAsync(cred);

            var (status, body, retryAfter) = await GetUsageAsync(cred.AccessToken);
            if (status == HttpStatusCode.Unauthorized && cred.CanRefresh)
            {
                await RefreshTokenAsync(cred);
                (status, body, retryAfter) = await GetUsageAsync(cred.AccessToken);
            }

            if (status == HttpStatusCode.Unauthorized)
                throw new UsageException("accesso scaduto: clic destro → «Accedi per leggere i limiti…»");
            if (status == (HttpStatusCode)429)
            {
                OnRateLimited(retryAfter);
                return;
            }
            if (status != HttpStatusCode.OK)
                throw new UsageException($"risposta inattesa dal server (HTTP {(int)status})");

            Current = Parse(body);
            State = UsageState.Ok;
            IsFresh = true;
            LastError = null;
            _failures = 0;
            SaveCache();
            _nextFetch = DateTime.Now + RefreshInterval;
        }
        catch (Exception ex)
        {
            State = UsageState.Error;
            IsFresh = false;
            LastError = ex is UsageException ? ex.Message
                      : ex is TaskCanceledException ? "il server non ha risposto in tempo"
                      : ex is HttpRequestException ? "nessuna connessione al server"
                      : ex.GetType().Name;
            _failures++;
            var backoff = TimeSpan.FromTicks((long)(RefreshInterval.Ticks * Math.Pow(2, Math.Min(_failures, 6))));
            _nextFetch = DateTime.Now + (backoff < MaxRetryDelay ? backoff : MaxRetryDelay);
            Log.Write("usage refresh failed: " + LastError + (ex is UsageException ? "" : " / " + ex.Message));
        }
        finally
        {
            Busy = false;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// The usage endpoint refuses some requests (HTTP 429) when polled about once a minute. That is
    /// not a real failure: wait longer (Retry-After if given, otherwise twice the interval) and keep
    /// showing the last data as current while it is less than 5 minutes old.
    /// </summary>
    void OnRateLimited(TimeSpan? retryAfter)
    {
        var wait = retryAfter ?? RefreshInterval * 2;
        if (wait < RefreshInterval) wait = RefreshInterval;
        if (wait > MaxRetryDelay) wait = MaxRetryDelay;
        _nextFetch = DateTime.Now + wait;

        bool stale = Current == null || DateTimeOffset.Now - Current.FetchedAt > TimeSpan.FromMinutes(5);
        if (stale)
        {
            State = UsageState.Error;
            IsFresh = false;
            LastError = $"il server sta limitando le richieste, riprovo alle {_nextFetch:HH:mm}";
        }
        else
        {
            State = UsageState.Ok; // recent data is still good: no warning, no faded bars
            IsFresh = true;
            LastError = null;
        }
        Log.Write($"usage: HTTP 429, next try in {wait.TotalSeconds:0}s" + (retryAfter != null ? " (Retry-After)" : "") + (stale ? " - data stale" : ""));
    }

    static async Task<(HttpStatusCode, string, TimeSpan?)> GetUsageAsync(string accessToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, UsageUrl);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Headers.Add("anthropic-beta", OAuthBeta);
        req.Headers.UserAgent.ParseAdd("claude-taskbar-widget/1.0");
        req.Headers.Accept.ParseAdd("application/json");
        using var resp = await Http.SendAsync(req);
        TimeSpan? retryAfter = null;
        if (resp.Headers.RetryAfter is { } ra)
            retryAfter = ra.Delta ?? (ra.Date is { } d ? d - DateTimeOffset.UtcNow : null);
        return (resp.StatusCode, await resp.Content.ReadAsStringAsync(), retryAfter);
    }

    static async Task RefreshTokenAsync(Credentials cred)
    {
        var payload = new JsonObject
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = cred.RefreshToken,
            ["client_id"] = ClientId,
        };
        if (cred.Scopes.Length > 0) payload["scope"] = string.Join(" ", cred.Scopes);

        using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await Http.PostAsync(TokenUrl, content);
        if (!resp.IsSuccessStatusCode)
        {
            Log.Write($"token refresh failed: HTTP {(int)resp.StatusCode}");
            if (resp.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
                throw new UsageException("accesso scaduto: clic destro → «Accedi per leggere i limiti…»");
            throw new UsageException($"rinnovo dell'accesso non riuscito (HTTP {(int)resp.StatusCode})");
        }
        var data = JsonNode.Parse(await resp.Content.ReadAsStringAsync());
        var access = data?["access_token"]?.GetValue<string>();
        if (string.IsNullOrEmpty(access)) throw new UsageException("risposta di rinnovo non valida");
        cred.AccessToken = access;
        var newRefresh = data["refresh_token"]?.GetValue<string>();
        if (!string.IsNullOrEmpty(newRefresh)) cred.RefreshToken = newRefresh;
        var expiresIn = Num(data["expires_in"]) ?? 3600;
        cred.ExpiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + (long)(expiresIn * 1000);
        cred.Save();
        Log.Write("token refreshed");
    }

    static UsageSnapshot Parse(string json)
    {
        var root = JsonNode.Parse(json);
        var snap = new UsageSnapshot { FetchedAt = DateTimeOffset.Now };
        (snap.SessionPct, snap.SessionReset) = ParseWindow(root?["five_hour"]);
        (snap.WeekPct, snap.WeekReset) = ParseWindow(root?["seven_day"]);
        return snap;
    }

    static (double?, DateTimeOffset?) ParseWindow(JsonNode node)
    {
        if (node is not JsonObject o) return (null, null);
        double? pct = Num(o["utilization"]);
        DateTimeOffset? reset = null;
        if ((o["resets_at"] ?? o["resetsAt"]) is JsonValue v)
        {
            if (v.TryGetValue<string>(out var s)
                && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d))
                reset = d;
            else if (Num(v) is double x && x > 0)
                reset = x > 1e12 ? DateTimeOffset.FromUnixTimeMilliseconds((long)x) : DateTimeOffset.FromUnixTimeSeconds((long)x);
        }
        return (pct, reset);
    }

    internal static double? Num(JsonNode n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
        return null;
    }

    // ---- Login ------------------------------------------------------------------------------

    public static string FindCli()
    {
        var standalone = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
        if (File.Exists(standalone)) return standalone;
        var bundled = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Claude-Data", "claude_pzs8sxrjxfjjc", "claude-code");
        if (!Directory.Exists(bundled)) return null;
        return new DirectoryInfo(bundled).EnumerateFiles("claude.exe", SearchOption.AllDirectories)
            .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
    }

    static ProcessStartInfo CliStartInfo(string arguments)
    {
        var psi = new ProcessStartInfo("cmd.exe", arguments) { UseShellExecute = false };
        foreach (var key in psi.Environment.Keys.ToList())
            if (key.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) || key.StartsWith("ANTHROPIC", StringComparison.OrdinalIgnoreCase))
                psi.Environment.Remove(key);
        psi.Environment["CLAUDE_CONFIG_DIR"] = AppPaths.AuthDir;
        return psi;
    }

    /// <summary>Opens a console running "claude auth login" against the widget's private config dir.</summary>
    public static bool StartLogin()
    {
        var cli = FindCli();
        if (cli == null) return false;
        Directory.CreateDirectory(AppPaths.AuthDir);
        var psi = CliStartInfo(
            $"/s /c \"title Accesso widget limiti Claude & echo Accesso per il widget dei limiti di Claude sulla barra delle applicazioni. & echo Si aprira' il browser: accedi con il tuo account Claude. & echo. & \"{cli}\" auth login --claudeai & echo. & pause\"");
        Process.Start(psi);
        return true;
    }

    public static void Logout()
    {
        try
        {
            var cli = FindCli();
            if (cli != null)
            {
                var psi = CliStartInfo($"/s /c \"\"{cli}\" auth logout\"");
                psi.CreateNoWindow = true;
                using var p = Process.Start(psi);
                p?.WaitForExit(15000);
            }
        }
        catch (Exception ex) { Log.Write("logout failed: " + ex.Message); }
        try { if (File.Exists(Credentials.OwnPath)) File.Delete(Credentials.OwnPath); } catch { }
    }
}

internal sealed class UsageException(string message) : Exception(message);

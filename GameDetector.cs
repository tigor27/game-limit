using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace GameTimeLimiter;

/// <summary>
/// Looks at currently running processes that aren't already tracked or
/// excluded, and checks each unrecognized one against Steam's public,
/// keyless store-search API to guess whether it's a game. Confirmed
/// matches are persisted into games.json's processNames. Confirmed
/// non-matches are persisted into games.json's excludedProcessNames, so
/// a process is checked against Steam at most once, ever — it's then
/// permanently filtered out of future detection passes. (A result can
/// always be undone by hand: remove the entry from excludedProcessNames
/// in games.json to let the detector reconsider it.)
///
/// Coverage note: this can only recognize games that are listed on Steam.
/// It won't catch things like Minecraft (Mojang launcher aside), Roblox,
/// or console-exclusive titles unless they also happen to be on Steam.
/// Manual entries in games.json remain the reliable fallback.
/// </summary>
public class GameDetector
{
    private readonly ILogger _logger;
    private readonly HttpClient _http;
    private readonly string _cachePath;
    private readonly object _cacheLock = new();
    private Dictionary<string, CacheEntry> _cache = new();

    // Both positive and negative results are permanent: a positive result
    // lands in processNames, and a negative result lands in
    // excludedProcessNames, which keeps it from ever becoming a candidate
    // again. This cache is just a same-process-lifetime record of what was
    // decided and when; it isn't what enforces "never ask twice" (the
    // config file is), but it keeps a quick in-memory lookup and an audit
    // trail in detection-cache.json.

    public GameDetector(ILogger logger)
    {
        _logger = logger;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("GameTimeLimiter/1.0");

        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "GameTimeLimiter");
        Directory.CreateDirectory(dir);
        _cachePath = Path.Combine(dir, "detection-cache.json");
        LoadCache();
    }

    public async Task RunDetectionPassAsync(GameConfig config, CancellationToken ct)
    {
        var candidates = GetCandidateProcesses(config);
        if (candidates.Count == 0) return;

        foreach (var (processName, displayName) in candidates)
        {
            if (ct.IsCancellationRequested) break;

            try
            {
                if (GetCached(processName) != null)
                {
                    _logger.LogDebug("Analyzing process: '{Process}' -> already checked this run, skipping lookup.", processName);
                    continue; // already decided this process-lifetime; config file governs future passes
                }

                _logger.LogInformation(
                    "Analyzing process: '{Process}' -> checking Steam store search for '{Display}'...",
                    processName, displayName);

                var (isGame, matchedTitle) = await CheckAgainstSteamAsync(displayName, ct);

                // Fall back to searching by the raw process/exe name if the
                // display name (from the exe's embedded "Product Name"
                // metadata) didn't match anything. This matters a lot for
                // games built on generic engines/toolkits (RPG Maker, some
                // Unity/Godot exports) - the engine often stamps its own
                // name (e.g. "RPG Maker MZ") into ProductName rather than
                // the actual game's title, which would otherwise make the
                // lookup search for completely the wrong term. Only bother
                // if the two names actually differ once normalized.
                if (!isGame && Normalize(displayName) != Normalize(processName))
                {
                    _logger.LogInformation(
                        "Analyzing process: '{Process}' -> no match for display name '{Display}', retrying with the raw process name...",
                        processName, displayName);
                    (isGame, matchedTitle) = await CheckAgainstSteamAsync(processName, ct);
                }

                SetCached(processName, isGame, matchedTitle);

                if (isGame)
                {
                    var added = GameConfig.TryAddDetectedGame(processName, matchedTitle);
                    if (added)
                    {
                        _logger.LogInformation(
                            "Auto-detected game '{Process}' (matched Steam title: {Title}) — added to processNames.",
                            processName, matchedTitle);
                    }
                }
                else
                {
                    // Permanently exclude it so it's never re-checked again —
                    // it won't even show up as a candidate on future passes.
                    var excluded = GameConfig.TryAddExcludedProcess(processName);
                    if (excluded)
                    {
                        _logger.LogInformation(
                            "Checked '{Process}' ({Display}) — not recognized as a game, added to excludedProcessNames.",
                            processName, displayName);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Game-detection lookup failed for {Process}", processName);
            }
        }
    }

    /// <summary>
    /// Running processes that aren't already tracked or excluded, and look
    /// like something a user runs (not an OS component).
    ///
    /// IMPORTANT: this deliberately does NOT use Process.MainWindowHandle /
    /// MainWindowTitle. The service runs as LocalSystem in Windows Session
    /// 0, which is isolated from the interactive desktop session — from
    /// Session 0, a process's window handles for windows in Session 1+
    /// are invisible, so MainWindowHandle is always IntPtr.Zero for every
    /// process, every time, regardless of what's actually running on
    /// screen. That filter would silently find zero candidates forever.
    /// Instead, this uses Process.SessionId (available across sessions,
    /// no window-station access needed) to find processes running in a
    /// real user session, and skips anything launched from the Windows
    /// system folder as a cheap non-game filter.
    /// </summary>
    private List<(string ProcessName, string DisplayName)> GetCandidateProcesses(GameConfig config)
    {
        var tracked = new HashSet<string>(config.ProcessNames.Select(n => n.ToLowerInvariant()));
        var excluded = new HashSet<string>(
            config.ExcludedProcessNames.Select(n => n.ToLowerInvariant())
                .Concat(DefaultExclusions.List));
        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        var results = new List<(string, string)>();
        var seen = new HashSet<string>();
        var allProcesses = Process.GetProcesses();

        _logger.LogDebug("Detection pass: scanning {Count} running processes.", allProcesses.Length);

        foreach (var proc in allProcesses)
        {
            var name = "(unknown)";
            try
            {
                name = proc.ProcessName.ToLowerInvariant();

                if (tracked.Contains(name))
                {
                    _logger.LogDebug("Analyzing process: '{Process}' -> already tracked, skipping.", name);
                    continue;
                }

                if (excluded.Contains(name))
                {
                    _logger.LogDebug("Analyzing process: '{Process}' -> excluded, skipping.", name);
                    continue;
                }

                if (seen.Contains(name))
                {
                    continue; // duplicate instance of a process already queued this pass
                }

                int sessionId;
                try
                {
                    sessionId = proc.SessionId;
                }
                catch
                {
                    _logger.LogDebug("Analyzing process: '{Process}' -> could not read session id, skipping.", name);
                    continue;
                }

                if (sessionId == 0)
                {
                    _logger.LogDebug("Analyzing process: '{Process}' -> running in session 0 (system/service), skipping.", name);
                    continue;
                }

                string? filePath = null;
                string displayName = name;
                try
                {
                    var module = proc.MainModule;
                    filePath = module?.FileName;
                    var productName = module?.FileVersionInfo?.ProductName;
                    if (!string.IsNullOrWhiteSpace(productName))
                        displayName = productName!;
                }
                catch
                {
                    // Access to MainModule can be denied (e.g. a LocalSystem
                    // service inspecting a process owned by a different,
                    // lower-privileged user account); fall back to the exe name.
                }

                if (!string.IsNullOrEmpty(filePath) &&
                    filePath.StartsWith(windowsDir, StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogDebug("Analyzing process: '{Process}' -> runs from the Windows system folder, skipping.", name);
                    continue;
                }

                _logger.LogDebug(
                    "Analyzing process: '{Process}' (display name '{Display}', session {Session}) -> candidate for Steam lookup.",
                    name, displayName, sessionId);

                seen.Add(name);
                results.Add((name, displayName));
            }
            catch
            {
                _logger.LogDebug("Analyzing process: '{Process}' -> exited mid-scan or inaccessible, skipping.", name);
            }
            finally
            {
                proc.Dispose();
            }
        }

        _logger.LogDebug("Detection pass: {Count} candidate(s) found for Steam lookup.", results.Count);
        return results;
    }

    // A match must score at least this high to be trusted. Deliberately
    // strict: a false positive here means a non-game process gets tracked
    // and, eventually, killed. A missed real game is a much smaller
    // problem (the user can always add it to processNames by hand).
    private const double MatchThreshold = 0.85;

    // Display names shorter than this (after stripping non-alphanumerics)
    // are too generic to safely match against Steam's whole catalog -
    // short/common words are far more likely to coincidentally appear
    // inside an unrelated game's title. Skip the lookup entirely for these
    // rather than risk a bad match.
    private const int MinimumNormalizedNameLength = 4;

    private async Task<(bool IsGame, string? MatchedTitle)> CheckAgainstSteamAsync(string displayName, CancellationToken ct)
    {
        var normalizedDisplay = Normalize(displayName);
        if (normalizedDisplay.Length < MinimumNormalizedNameLength)
        {
            _logger.LogDebug(
                "Skipping Steam lookup for '{Display}' -> name too short/generic to match safely.",
                displayName);
            return (false, null);
        }

        var term = Uri.EscapeDataString(displayName);
        var url = $"https://store.steampowered.com/api/storesearch/?term={term}&cc=us&l=en";

        var json = await _http.GetStringAsync(url, ct);
        var parsed = JsonSerializer.Deserialize<SteamSearchResponse>(json);

        if (parsed?.Items == null || parsed.Items.Count == 0)
            return (false, null);

        foreach (var item in parsed.Items.Take(5))
        {
            if (item.Name == null) continue;

            // Steam's storesearch "type" field distinguishes "game" from
            // dlc/demo/music/hardware/etc (coverage isn't perfect - some
            // non-game listings come back tagged generically - but it's a
            // useful extra filter at near-zero cost).
            if (!string.IsNullOrEmpty(item.Type) &&
                !item.Type.Equals("game", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var similarity = NameSimilarity(displayName, item.Name);
            _logger.LogDebug(
                "Steam candidate for '{Display}': '{Title}' (type={Type}, similarity={Similarity:F2})",
                displayName, item.Name, item.Type ?? "?", similarity);

            if (similarity >= MatchThreshold)
                return (true, item.Name);
        }

        return (false, null);
    }

    private static string Normalize(string s) =>
        new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>
    /// 0..1 similarity between two titles via Levenshtein distance on their
    /// normalized (lowercase, alphanumeric-only) forms.
    ///
    /// IMPORTANT: this deliberately does NOT treat "one string contains the
    /// other" as a strong signal on its own. An earlier version did (scoring
    /// it 0.9 regardless of the overall length difference), and that was a
    /// real bug: a short, generic display name like "claude" is a substring
    /// of the real Steam title "Claude Monet - The Water Lily Obsession",
    /// which caused an unrelated desktop app to be auto-flagged as a game.
    /// Plain edit-distance-over-max-length naturally scores length-mismatched
    /// containment low, which is the behavior we actually want.
    /// </summary>
    private static double NameSimilarity(string a, string b)
    {
        var x = Normalize(a);
        var y = Normalize(b);
        if (x.Length == 0 || y.Length == 0) return 0;
        if (x == y) return 1;

        var distance = Levenshtein(x, y);
        var maxLen = Math.Max(x.Length, y.Length);
        return 1.0 - (double)distance / maxLen;
    }

    private static int Levenshtein(string a, string b)
    {
        var dp = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) dp[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) dp[0, j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                dp[i, j] = Math.Min(Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1), dp[i - 1, j - 1] + cost);
            }
        }

        return dp[a.Length, b.Length];
    }

    // ---- disk cache of already-checked process names ----

    private class CacheEntry
    {
        [JsonPropertyName("isGame")]
        public bool IsGame { get; set; }

        [JsonPropertyName("matchedTitle")]
        public string? MatchedTitle { get; set; }

        [JsonPropertyName("checkedUtc")]
        public DateTime CheckedUtc { get; set; }
    }

    private void LoadCache()
    {
        lock (_cacheLock)
        {
            try
            {
                if (File.Exists(_cachePath))
                {
                    var json = File.ReadAllText(_cachePath);
                    _cache = JsonSerializer.Deserialize<Dictionary<string, CacheEntry>>(json) ?? new();
                }
            }
            catch
            {
                _cache = new();
            }
        }
    }

    private void SaveCache()
    {
        lock (_cacheLock)
        {
            try
            {
                var json = JsonSerializer.Serialize(_cache, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_cachePath, json);
            }
            catch
            {
                // best effort
            }
        }
    }

    private CacheEntry? GetCached(string processName)
    {
        lock (_cacheLock)
        {
            // Both outcomes are now permanent (see class doc comment), so any
            // cache hit, positive or negative, means "already decided."
            return _cache.TryGetValue(processName, out var entry) ? entry : null;
        }
    }

    private void SetCached(string processName, bool isGame, string? matchedTitle)
    {
        lock (_cacheLock)
        {
            _cache[processName] = new CacheEntry
            {
                IsGame = isGame,
                MatchedTitle = matchedTitle,
                CheckedUtc = DateTime.UtcNow
            };
        }
        SaveCache();
    }

    private class SteamSearchResponse
    {
        [JsonPropertyName("total")]
        public int Total { get; set; }

        [JsonPropertyName("items")]
        public List<SteamItem>? Items { get; set; }
    }

    private class SteamItem
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("type")]
        public string? Type { get; set; }
    }
}

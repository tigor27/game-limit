using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameTimeLimiter;

public class GameConfig
{
    [JsonPropertyName("dailyLimitMinutes")]
    public int DailyLimitMinutes { get; set; } = 360;

    [JsonPropertyName("pollIntervalSeconds")]
    public int PollIntervalSeconds { get; set; } = 10;

    [JsonPropertyName("processNames")]
    public List<string> ProcessNames { get; set; } = new();

    [JsonPropertyName("autoDetectEnabled")]
    public bool AutoDetectEnabled { get; set; } = true;

    [JsonPropertyName("autoDetectIntervalSeconds")]
    public int AutoDetectIntervalSeconds { get; set; } = 120;

    /// <summary>
    /// How often (in minutes) the service logs a full snapshot of every
    /// currently running process: its running time and whether it's
    /// classified as a tracked game or not.
    /// </summary>
    [JsonPropertyName("processReportIntervalMinutes")]
    public int ProcessReportIntervalMinutes { get; set; } = 30;

    /// <summary>
    /// Process names that should never be auto-checked/added, even if they
    /// have a visible window. Keeps common everyday apps from ever being
    /// sent to the lookup or mis-flagged. Users can add to this list too.
    /// </summary>
    [JsonPropertyName("excludedProcessNames")]
    public List<string> ExcludedProcessNames { get; set; } = new();

    /// <summary>
    /// Process names that should NEVER be terminated by the service, even
    /// if they're in processNames and the daily limit has been hit. This is
    /// for launcher/platform processes (Steam, by default) where you might
    /// still want their running time counted toward the daily limit (since
    /// they're in processNames), but don't want the launcher itself killed
    /// - only the actual games running under it.
    /// </summary>
    [JsonPropertyName("neverKillProcessNames")]
    public List<string> NeverKillProcessNames { get; set; } = new();

    public static string ConfigPath =>
        Path.Combine(AppContext.BaseDirectory, "games.json");

    private static readonly object FileLock = new();

    public static GameConfig Load()
    {
        lock (FileLock)
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var json = File.ReadAllText(ConfigPath);
                    var cfg = JsonSerializer.Deserialize<GameConfig>(json);
                    if (cfg != null && cfg.ProcessNames.Count > 0)
                        return cfg;
                }
            }
            catch
            {
                // fall through to defaults if the file is missing/corrupt
            }

            return Default();
        }
    }

    private static GameConfig Default() => new()
    {
        DailyLimitMinutes = 360,
        PollIntervalSeconds = 10,
        AutoDetectEnabled = true,
        AutoDetectIntervalSeconds = 120,
        ProcessReportIntervalMinutes = 30,
        ProcessNames = new List<string> { "steam", "epicgameslauncher" },
        ExcludedProcessNames = DefaultExclusions.List.ToList(),
        NeverKillProcessNames = new List<string> { "steam" }
    };

    /// <summary>
    /// Adds a newly detected game's process name to games.json on disk,
    /// preserving every other setting and any manual edits the user made
    /// to other fields. Returns false if it was already present.
    /// </summary>
    public static bool TryAddDetectedGame(string processName, string? matchedTitle)
    {
        var normalized = processName.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalized)) return false;

        lock (FileLock)
        {
            var current = File.Exists(ConfigPath)
                ? (JsonSerializer.Deserialize<GameConfig>(File.ReadAllText(ConfigPath)) ?? Default())
                : Default();

            if (current.ProcessNames.Any(p => p.Equals(normalized, StringComparison.OrdinalIgnoreCase)))
                return false; // already tracked

            current.ProcessNames.Add(normalized);

            var json = JsonSerializer.Serialize(current, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(ConfigPath, json);
            return true;
        }
    }

    /// <summary>
    /// Adds a process name to games.json's excludedProcessNames on disk once
    /// the detector has confirmed it's not a game, so it is never looked up
    /// again. Preserves every other setting. Returns false if it was already
    /// present (in the file's list or the hardcoded defaults).
    /// </summary>
    public static bool TryAddExcludedProcess(string processName)
    {
        var normalized = processName.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalized)) return false;

        lock (FileLock)
        {
            var current = File.Exists(ConfigPath)
                ? (JsonSerializer.Deserialize<GameConfig>(File.ReadAllText(ConfigPath)) ?? Default())
                : Default();

            var alreadyExcluded =
                current.ExcludedProcessNames.Any(p => p.Equals(normalized, StringComparison.OrdinalIgnoreCase)) ||
                DefaultExclusions.List.Any(p => p.Equals(normalized, StringComparison.OrdinalIgnoreCase));

            if (alreadyExcluded) return false;

            current.ExcludedProcessNames.Add(normalized);

            var json = JsonSerializer.Serialize(current, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(ConfigPath, json);
            return true;
        }
    }
}

/// <summary>
/// A conservative default skip-list of common non-game software so the
/// auto-detector doesn't waste lookups (or risk a bad match) on everyday
/// apps. Users can extend "excludedProcessNames" in games.json.
/// </summary>
public static class DefaultExclusions
{
    public static readonly string[] List =
    {
        "explorer", "dwm", "taskmgr", "searchapp", "searchui", "shellexperiencehost",
        "chrome", "msedge", "firefox", "brave", "opera", "iexplore",
        "discord", "slack", "teams", "zoom", "skype", "outlook", "thunderbird",
        "winword", "excel", "powerpnt", "onenote", "code", "devenv", "rider64",
        "idea64", "pycharm64", "notepad", "notepad++", "sublime_text",
        "spotify", "vlc", "wmplayer", "obs64", "obs32", "obs",
        "acrobat", "acrord32", "photoshop", "illustrator", "premiere",
        "cmd", "powershell", "pwsh", "windowsterminal", "conhost",
        "dropbox", "onedrive", "googledrivesync", "nvidia share", "nvcontainer",
        "steamservice", "steamwebhelper", // Steam's own helper/service processes, not games
        // AI assistants / dev tools, called out explicitly: these are
        // exactly the kind of app a short, generic display name (which the
        // Steam-matching heuristic can misjudge) is most likely to produce
        // false positives for. See GameDetector's NameSimilarity comments.
        "claude", "chatgpt", "cursor", "warp", "insomnia", "postman",
        "notion", "figma", "docker desktop"
    };
}

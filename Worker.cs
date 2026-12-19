using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GameTimeLimiter;

public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private readonly UsageStore _usageStore = new();
    private readonly GameDetector _detector;

    public Worker(ILogger<Worker> logger)
    {
        _logger = logger;
        _detector = new GameDetector(logger);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("GameTimeLimiter service starting.");

        // Auto-detection runs on its own slower cadence in the background so
        // a Steam API call never blocks or delays the time-tracking loop below.
        _ = Task.Run(() => RunDetectionLoopAsync(stoppingToken), stoppingToken);

        // Periodic full process report (default every 30 min), also on its
        // own independent cadence.
        _ = Task.Run(() => RunProcessReportLoopAsync(stoppingToken), stoppingToken);

        var config = GameConfig.Load();
        var pollInterval = TimeSpan.FromSeconds(Math.Max(5, config.PollIntervalSeconds));
        var lastTick = DateTime.Now;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Reload config each loop so edits to games.json / limits take effect
                // without needing a service restart.
                config = GameConfig.Load();

                var now = DateTime.Now;
                var elapsedMinutes = (now - lastTick).TotalMinutes;
                lastTick = now;

                // Guard against a gap much larger than a normal poll interval -
                // this happens when the machine slept/hibernated between polls
                // (the tracked game's process often survives a sleep, so the
                // next poll would otherwise credit the entire sleep duration
                // as played time), or if the system clock jumped forward or
                // backward. Cap it to one poll interval's worth either way, so
                // a multi-hour sleep can't silently fill up the daily limit.
                var pollIntervalMinutes = pollInterval.TotalMinutes;
                if (elapsedMinutes < 0)
                {
                    _logger.LogWarning(
                        "System clock appears to have moved backward ({Elapsed:F1} min) - not counting this interval.",
                        elapsedMinutes);
                    elapsedMinutes = 0;
                }
                else if (elapsedMinutes > pollIntervalMinutes * 3)
                {
                    _logger.LogWarning(
                        "Detected a {Elapsed:F1} minute gap since the last check (likely sleep/hibernate or a clock change) - only counting {Capped:F1} minute(s) for this interval.",
                        elapsedMinutes, pollIntervalMinutes);
                    elapsedMinutes = pollIntervalMinutes;
                }

                var usage = _usageStore.Load(); // auto-resets if the date rolled over

                var runningGames = FindRunningGameProcesses(config.ProcessNames);

                if (usage.BlockedForToday)
                {
                    // Limit already hit today: kill anything matching the list on sight
                    // (except anything protected in neverKillProcessNames).
                    if (runningGames.Count > 0)
                    {
                        var toKill = FilterProtectedProcesses(runningGames, config, "daily limit already reached");
                        if (toKill.Count > 0) KillProcesses(toKill, "daily limit already reached");
                    }
                }
                else if (runningGames.Count > 0)
                {
                    // At least one tracked game is running -> accrue time.
                    usage.MinutesUsedToday += elapsedMinutes;

                    if (usage.MinutesUsedToday >= config.DailyLimitMinutes)
                    {
                        usage.MinutesUsedToday = config.DailyLimitMinutes;
                        usage.BlockedForToday = true;
                        _usageStore.Save(usage);
                        var toKill = FilterProtectedProcesses(runningGames, config, "daily limit reached");
                        if (toKill.Count > 0) KillProcesses(toKill, "daily limit reached");
                    }
                    else
                    {
                        _usageStore.Save(usage);
                    }
                }

                _logger.LogInformation(
                    "Usage: {Used:F1}/{Limit} min, blocked={Blocked}, running={Count}",
                    usage.MinutesUsedToday, config.DailyLimitMinutes, usage.BlockedForToday, runningGames.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during monitoring loop.");
            }

            await Task.Delay(pollInterval, stoppingToken).ContinueWith(_ => { });
        }
    }

    private async Task RunDetectionLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var config = GameConfig.Load();
            var interval = TimeSpan.FromSeconds(Math.Max(30, config.AutoDetectIntervalSeconds));

            if (config.AutoDetectEnabled)
            {
                try
                {
                    await _detector.RunDetectionPassAsync(config, stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Game auto-detection pass failed.");
                }
            }

            await Task.Delay(interval, stoppingToken).ContinueWith(_ => { });
        }
    }

    private async Task RunProcessReportLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var config = GameConfig.Load();
            var interval = TimeSpan.FromMinutes(Math.Max(1, config.ProcessReportIntervalMinutes));

            try
            {
                LogProcessReport(config);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to build periodic process report.");
            }

            await Task.Delay(interval, stoppingToken).ContinueWith(_ => { });
        }
    }

    /// <summary>
    /// Logs a single snapshot listing every currently running process (by
    /// name), how long it's been running (via Process.StartTime - the
    /// process's own actual uptime, not a counter this service maintains),
    /// and whether it's classified as a tracked "game" - i.e. whether its
    /// name is in config.ProcessNames, the same classification the
    /// time-tracking loop itself uses to decide what counts toward the
    /// daily limit. Multiple instances of the same process name (e.g.
    /// several browser helper processes) are collapsed into one row,
    /// reporting the longest-running instance's uptime and the count.
    /// </summary>
    private void LogProcessReport(GameConfig config)
    {
        var tracked = new HashSet<string>(config.ProcessNames.Select(n => n.Trim().ToLowerInvariant()));
        var now = DateTime.Now;

        var rows = new Dictionary<string, (DateTime EarliestStart, int InstanceCount)>();

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                var name = proc.ProcessName.ToLowerInvariant();
                DateTime startTime;
                try
                {
                    startTime = proc.StartTime;
                }
                catch
                {
                    // Access denied (common for protected/system processes,
                    // or ones owned by a different user session) - can't
                    // measure its running time, so leave it out of the report.
                    continue;
                }

                if (rows.TryGetValue(name, out var existing))
                {
                    rows[name] = (startTime < existing.EarliestStart ? startTime : existing.EarliestStart,
                        existing.InstanceCount + 1);
                }
                else
                {
                    rows[name] = (startTime, 1);
                }
            }
            catch
            {
                // process exited mid-enumeration or is otherwise inaccessible
            }
            finally
            {
                proc.Dispose();
            }
        }

        var lines = new List<string>
        {
            $"=== Process report ({now:yyyy-MM-dd HH:mm:ss}) - {rows.Count} unique process name(s) ===",
            $"{"PROCESS",-30} {"RUNNING TIME",-15} {"INSTANCES",-10} CLASSIFICATION"
        };

        foreach (var (name, info) in rows.OrderByDescending(r => now - r.Value.EarliestStart))
        {
            var runningTime = FormatDuration(now - info.EarliestStart);
            var classification = tracked.Contains(name) ? "GAME (tracked)" : "not a game";
            var instances = info.InstanceCount > 1 ? $"x{info.InstanceCount}" : "";
            lines.Add($"{name,-30} {runningTime,-15} {instances,-10} {classification}");
        }

        lines.Add("=== End process report ===");

        _logger.LogInformation(string.Join(Environment.NewLine, lines));
    }

    private static string FormatDuration(TimeSpan ts)
    {
        if (ts.TotalDays >= 1) return $"{(int)ts.TotalDays}d {ts.Hours}h {ts.Minutes}m";
        if (ts.TotalHours >= 1) return $"{(int)ts.TotalHours}h {ts.Minutes}m";
        return $"{(int)ts.TotalMinutes}m";
    }

    private List<Process> FindRunningGameProcesses(List<string> configuredNames)
    {
        var matches = new List<Process>();
        var nameSet = new HashSet<string>(configuredNames.Select(n => n.Trim().ToLowerInvariant()));

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (nameSet.Contains(proc.ProcessName.ToLowerInvariant()))
                {
                    matches.Add(proc);
                }
                else
                {
                    proc.Dispose();
                }
            }
            catch
            {
                // Some processes (system/protected) throw on access; skip them.
            }
        }

        return matches;
    }

    /// <summary>
    /// Removes any process whose name is in config.NeverKillProcessNames
    /// from the kill list (e.g. Steam itself, by default) - these are left
    /// running untouched even when they're tracked in processNames and the
    /// daily limit has been hit. Explicitly disposes the ones it filters
    /// out, since they won't pass through KillProcesses' own disposal.
    /// </summary>
    private List<Process> FilterProtectedProcesses(List<Process> processes, GameConfig config, string reason)
    {
        var neverKill = new HashSet<string>(config.NeverKillProcessNames.Select(n => n.Trim().ToLowerInvariant()));
        if (neverKill.Count == 0) return processes;

        var toKill = new List<Process>();
        foreach (var proc in processes)
        {
            string name;
            try
            {
                name = proc.ProcessName.ToLowerInvariant();
            }
            catch
            {
                toKill.Add(proc); // couldn't read its name; let KillProcesses handle/log it as before
                continue;
            }

            if (neverKill.Contains(name))
            {
                _logger.LogInformation(
                    "Skipping '{Process}' - protected in neverKillProcessNames, will not be terminated ({Reason}).",
                    name, reason);
                proc.Dispose();
                continue;
            }

            toKill.Add(proc);
        }

        return toKill;
    }

    private void KillProcesses(List<Process> processes, string reason)
    {
        foreach (var proc in processes)
        {
            try
            {
                _logger.LogInformation("Stopping {Name} (pid {Pid}): {Reason}", proc.ProcessName, proc.Id, reason);
                proc.Kill(entireProcessTree: true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to stop process {Name}", proc.ProcessName);
            }
            finally
            {
                proc.Dispose();
            }
        }
    }
}

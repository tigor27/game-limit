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
                    // Limit already hit today: kill anything matching the list on sight.
                    if (runningGames.Count > 0)
                    {
                        KillProcesses(runningGames, "daily limit already reached");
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
                        KillProcesses(runningGames, "daily limit reached");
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

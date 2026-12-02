using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameTimeLimiter;

public class UsageData
{
    [JsonPropertyName("date")]
    public string Date { get; set; } = DateTime.Now.ToString("yyyy-MM-dd");

    [JsonPropertyName("minutesUsedToday")]
    public double MinutesUsedToday { get; set; } = 0;

    [JsonPropertyName("blockedForToday")]
    public bool BlockedForToday { get; set; } = false;
}

/// <summary>
/// Reads/writes the daily usage counter to a JSON file under ProgramData,
/// which is writable by SYSTEM (the account the service runs as) and
/// survives reboots, so the limit can't be reset just by restarting the PC.
/// </summary>
public class UsageStore
{
    private readonly string _path;
    private readonly object _lock = new();

    public UsageStore()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "GameTimeLimiter");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "usage.json");
    }

    public UsageData Load()
    {
        lock (_lock)
        {
            var today = DateTime.Now.ToString("yyyy-MM-dd");

            if (File.Exists(_path))
            {
                try
                {
                    var json = File.ReadAllText(_path);
                    var data = JsonSerializer.Deserialize<UsageData>(json);
                    if (data != null)
                    {
                        if (data.Date != today)
                        {
                            // New day: reset the counter automatically.
                            data = new UsageData { Date = today, MinutesUsedToday = 0, BlockedForToday = false };
                            Save(data);
                        }
                        return data;
                    }
                }
                catch
                {
                    // corrupt file -> fall through to a fresh one
                }
            }

            var fresh = new UsageData { Date = today, MinutesUsedToday = 0, BlockedForToday = false };
            Save(fresh);
            return fresh;
        }
    }

    public void Save(UsageData data)
    {
        lock (_lock)
        {
            var json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_path, json);
        }
    }
}

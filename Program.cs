using System;
using System.IO;
using GameTimeLimiter;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);

// Registers this process as a proper Windows Service (no console window,
// no tray icon — runs entirely in the background under the Services console).
builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "GameTimeLimiterSvc";
});

builder.Services.AddHostedService<Worker>();

// Route all logging to a log file instead of the console/Event Log spam,
// since a service has no console to write to anyway.
builder.Logging.ClearProviders();
builder.Logging.AddProvider(new FileLoggerProvider(
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "GameTimeLimiter", "service.log")));

// Debug-level logs include a line for every process the detector examines
// (useful to confirm it's actually scanning/checking things) — without
// this, the default minimum level (Information) would silently drop them.
builder.Logging.SetMinimumLevel(LogLevel.Debug);

var host = builder.Build();
host.Run();

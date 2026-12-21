using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OrbBot.Worker;
using Serilog;

// The worker runs one trading day and exits. Task Scheduler starts it at 09:00 (see the README).
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
builder.Configuration
    .AddJsonFile(Path.Combine("config", "appsettings.json"), optional: true, reloadOnChange: false)
    .AddUserSecrets(typeof(OrbWorker).Assembly, optional: true)
    .AddEnvironmentVariables()
    .AddCommandLine(args);

// Structured logs to the console and a rolling file. The code logs no secrets; the sinks add nothing.
Serilog.Core.Logger logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .WriteTo.Console()
    .WriteTo.File(Path.Combine("logs", "orbbot-worker-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30)
    .CreateLogger();
builder.Logging.ClearProviders();
builder.Logging.AddSerilog(logger, dispose: true);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHostedService<OrbWorker>();

using IHost host = builder.Build();
await host.RunAsync();
return Environment.ExitCode;

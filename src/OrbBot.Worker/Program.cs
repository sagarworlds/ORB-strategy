using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// Phase 0 skeleton: the live orchestrator arrives in Phase 3. Until then the host starts,
// says so, and exits, so nobody mistakes a running process for a working bot.
var builder = Host.CreateApplicationBuilder(args);
using var host = builder.Build();
var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("OrbBot.Worker");
logger.LogWarning("ORB bot worker is a Phase 0 skeleton: live mode is not implemented yet.");

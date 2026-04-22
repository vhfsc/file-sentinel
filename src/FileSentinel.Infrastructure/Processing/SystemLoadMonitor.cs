using FileSentinel.Application.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FileSentinel.Application.Configuration;

namespace FileSentinel.Infrastructure.Processing;

public class SystemLoadMonitor : ISystemLoadMonitor
{
    private readonly ServiceOptions _options;
    private readonly ILogger<SystemLoadMonitor> _logger;

    public bool ForceProcessing { get; set; }

    public SystemLoadMonitor(IOptions<ServiceOptions> options, ILogger<SystemLoadMonitor> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public Task<bool> IsSystemBusyAsync(CancellationToken ct = default)
    {
        if (ForceProcessing || !_options.PauseOnHighLoad)
            return Task.FromResult(false);

        // Basic CPU check — more sophisticated monitoring can be added later
        // For now, just return false (not busy) — real GPU monitoring requires platform-specific code
        return Task.FromResult(false);
    }
}

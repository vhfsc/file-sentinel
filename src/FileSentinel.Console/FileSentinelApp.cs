using Terminal.Gui;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using FileSentinel.Console.Views;
using FileSentinel.Infrastructure.Processing;

namespace FileSentinel.Console;

public class FileSentinelApp
{
    private readonly IHost _host;
    private readonly bool _isFirstRun;

    public FileSentinelApp(IHost host, bool isFirstRun)
    {
        _host = host;
        _isFirstRun = isFirstRun;
    }

    public void Run()
    {
        Terminal.Gui.Application.Init();

        try
        {
            // Start host services (watcher, etc.)
            _host.StartAsync().GetAwaiter().GetResult();

            if (_isFirstRun)
            {
                var wizard = new SetupWizard(_host.Services);
                Terminal.Gui.Application.Run(wizard);

                // Re-init for main window (Application.Run disposes top-level views)
                Terminal.Gui.Application.Shutdown();
                Terminal.Gui.Application.Init();
            }

            var mainWindow = new MainWindow(_host.Services);
            Terminal.Gui.Application.Run(mainWindow);
        }
        finally
        {
            _host.StopAsync().GetAwaiter().GetResult();
            Terminal.Gui.Application.Shutdown();
        }
    }
}

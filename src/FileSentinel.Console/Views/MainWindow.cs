using Terminal.Gui;
using Microsoft.Extensions.DependencyInjection;

namespace FileSentinel.Console.Views;

public class MainWindow : Window
{
    private readonly IServiceProvider _services;
    private readonly TabView _tabView;

    public MainWindow(IServiceProvider services)
    {
        _services = services;

        Title = "File Sentinel - AI-Powered File Organization (Ctrl+Q to Quit)";

        // Tab view for main content
        _tabView = new TabView
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(1)
        };

        _tabView.AddTab(new TabView.Tab("Dashboard", CreateDashboardView()), true);
        _tabView.AddTab(new TabView.Tab("Chat", CreateChatView()), false);
        _tabView.AddTab(new TabView.Tab("Files", CreateFileBrowserView()), false);
        _tabView.AddTab(new TabView.Tab("Tags", CreateTagExplorerView()), false);
        _tabView.AddTab(new TabView.Tab("Metrics", CreateMetricsView()), false);
        _tabView.AddTab(new TabView.Tab("Settings", CreateSettingsView()), false);

        // Auto-refresh when switching tabs
        _tabView.SelectedTabChanged += (sender, args) =>
        {
            if (args.NewTab?.View is IRefreshable refreshable)
                refreshable.Refresh();
        };

        var statusBar = new StatusBar(new StatusItem[]
        {
            new(Key.CtrlMask | Key.Q, "~^Q~ Quit", () => { Terminal.Gui.Application.RequestStop(); }),
            new(Key.F1, "~F1~ Help", ShowHelp),
            new(Key.F5, "~F5~ Refresh", RefreshCurrentTab),
        });

        Add(_tabView, statusBar);

        // Handle Ctrl+Q at the window level as well for reliability
        KeyPress += (e) =>
        {
            if (e.KeyEvent.Key == (Key.CtrlMask | Key.Q))
            {
                Terminal.Gui.Application.RequestStop();
                e.Handled = true;
            }
        };
    }

    private View CreateDashboardView() => new DashboardView(_services);
    private View CreateChatView() => new ChatView(_services);
    private View CreateFileBrowserView() => new FileBrowserView(_services);
    private View CreateTagExplorerView() => new TagExplorerView(_services);
    private View CreateMetricsView() => new MetricsView(_services);
    private View CreateSettingsView() => new SettingsView(_services);

    private void ShowHelp()
    {
        var helpText =
            "╔══════════════════════════════════════════════════════════╗\n" +
            "║               FILE SENTINEL — KEYBOARD SHORTCUTS        ║\n" +
            "╠══════════════════════════════════════════════════════════╣\n" +
            "║                                                         ║\n" +
            "║  GLOBAL                                                 ║\n" +
            "║  Ctrl+Q ............ Quit application                   ║\n" +
            "║  F1 ............... Show this help                      ║\n" +
            "║  F5 ............... Refresh current tab                 ║\n" +
            "║  Ctrl+Tab ......... Next tab                            ║\n" +
            "║  Ctrl+Shift+Tab ... Previous tab                       ║\n" +
            "║                                                         ║\n" +
            "║  CHAT TAB                                               ║\n" +
            "║  Enter ............ Send message                        ║\n" +
            "║  @file:name ....... Target a specific file              ║\n" +
            "║                                                         ║\n" +
            "║  FILES TAB                                              ║\n" +
            "║  Enter ............ Search / View file details          ║\n" +
            "║  Export btn ....... Export results to CSV/JSON           ║\n" +
            "║                                                         ║\n" +
            "║  SETTINGS TAB                                           ║\n" +
            "║  Enter ............ Save changes                        ║\n" +
            "║                                                         ║\n" +
            "║  METRICS TAB                                            ║\n" +
            "║  F5 ............... Refresh pipeline metrics             ║\n" +
            "║                                                         ║\n" +
            "║  FILE DETAIL DIALOG                                     ║\n" +
            "║  Esc .............. Close dialog                        ║\n" +
            "║  Reprocess btn .... Re-run pipeline on file             ║\n" +
            "║  Correct btn ...... Fix classification type             ║\n" +
            "║                                                         ║\n" +
            "╚══════════════════════════════════════════════════════════╝";

        MessageBox.Query("Help", helpText, "OK");
    }

    private void RefreshCurrentTab()
    {
        if (_tabView.SelectedTab?.View is IRefreshable refreshable)
            refreshable.Refresh();
    }
}

public interface IRefreshable
{
    void Refresh();
}

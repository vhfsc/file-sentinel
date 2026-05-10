# File Sentinel — TUI Design (Terminal.Gui)

**Date:** 2026-04-12  
**References:** Terminal.Gui v2, IGOR TUI (universal-mcp-integration-layer)

---

## 1. Overview

The console application uses **Terminal.Gui v2** for a rich terminal UI that works on Windows, Linux, and macOS. The TUI provides:
- First-time setup wizard
- Dashboard with processing status 
- RAG chat interface
- File browser with tag exploration
- Settings management

Current interaction model:
- The first-run wizard now captures watch folder, keep/move behavior, subfolder processing, and processed/failed folder names before the app is considered configured.
- Finishing setup saves configuration but does **not** start watching automatically in interactive mode.
- The Settings view owns explicit `Start Watching` and `Stop Watching` actions, and watcher fields must be saved before a new start uses them.

---

## 2. Main Layout

```
┌─── File Sentinel ──────────────────────────────────────────────────────────┐
│ [Dashboard] [Chat] [Files] [Tags] [Settings]                    [Quit]    │
├────────────────────────────────────────────────────────────────────────────┤
│                                                                            │
│  ┌─ Processing Queue ──────────────────────┐  ┌─ Statistics ────────────┐ │
│  │ ▶ invoice_april.pdf    Extracting... ░░░│  │ Files Processed: 247    │ │
│  │ ◷ receipt_0412.jpg     Queued           │  │ Pending:          3     │ │
│  │ ✓ recipe_pasta.txt     Completed 2m ago │  │ Failed:           1     │ │
│  │ ✗ corrupt.pdf          Failed           │  │                         │ │
│  │                                         │  │ Tags:                   │ │
│  │                                         │  │  invoices    (89)       │ │
│  │                                         │  │  receipts    (62)       │ │
│  │                                         │  │  recipes     (41)       │ │
│  │                                         │  │  photos      (55)       │ │
│  └─────────────────────────────────────────┘  └─────────────────────────┘ │
│                                                                            │
│  ┌─ Recent Activity ───────────────────────────────────────────────────┐   │
│  │ 14:23  ✓ water_bill_april.pdf → invoices (confidence: 94%)         │   │
│  │ 14:21  ✓ grocery_receipt.jpg  → receipts (confidence: 88%)         │   │
│  │ 14:18  ✗ scan_003.pdf         → Failed: PDF extraction error       │   │
│  │ 14:15  ✓ carbonara_recipe.txt → recipes  (confidence: 97%)         │   │
│  └────────────────────────────────────────────────────────────────────┘    │
│                                                                            │
│ Status: Watching /home/user/inbox │ LLM: Ollama (qwen3:4b) │ GPU: 42%    │
└────────────────────────────────────────────────────────────────────────────┘
```

---

## 3. Chat View

```
┌─── File Sentinel ──────────────────────────────────────────────────────────┐
│ [Dashboard] [Chat] [Files] [Tags] [Settings]                    [Quit]    │
├────────────────────────────────────────────────────────────────────────────┤
│                                                                            │
│  ┌─ Chat ──────────────────────────────────────────────────────────────┐  │
│  │                                                                      │  │
│  │  You: How much did I pay in water bills this month?                  │  │
│  │                                                                      │  │
│  │  Assistant: Based on your processed invoices, you paid $45.20 in    │  │
│  │  water bills this month:                                             │  │
│  │                                                                      │  │
│  │  • April 3: City Water Company - $45.20 (Invoice #INV-2026-1234)   │  │
│  │                                                                      │  │
│  │  Sources: water_bill_april.pdf [invoices]                           │  │
│  │  ─────────────────────────────────────────────                       │  │
│  │                                                                      │  │
│  │  You: #receipts @thisweek over $50                                  │  │
│  │                                                                      │  │
│  │  Assistant: Found 2 receipts over $50 this week:                    │  │
│  │                                                                      │  │
│  │  • April 10: Whole Foods Market - $87.43                            │  │
│  │  • April 8:  Target - $63.21                                        │  │
│  │                                                                      │  │
│  │  Total: $150.64                                                      │  │
│  │  Sources: grocery_receipt.jpg, target_receipt.jpg [receipts]         │  │
│  │                                                                      │  │
│  └──────────────────────────────────────────────────────────────────────┘  │
│                                                                            │
│  ┌─ Shortcuts ─────────────────────────────────────┐                      │
│  │ #invoices #receipts #recipes #photos @today     │                      │
│  │ @thisweek @thismonth  /help /stats /reprocess   │                      │
│  └─────────────────────────────────────────────────┘                      │
│  ┌──────────────────────────────────────────────────────────┐  [Send]     │
│  │ > Type your question...                                  │             │
│  └──────────────────────────────────────────────────────────┘             │
│                                                                            │
│ Status: Idle │ LLM: Ollama (qwen3:4b) │ Files: 247 │ GPU: 0%             │
└────────────────────────────────────────────────────────────────────────────┘
```

---

## 4. File Detail View

```
┌─── File Detail ────────────────────────────────────────────────────────────┐
│                                                              [Back] [Edit]│
├────────────────────────────────────────────────────────────────────────────┤
│                                                                            │
│  File: water_bill_april.pdf                                                │
│  Type: Invoice │ Tag: invoices │ Confidence: 94%                          │
│  Processed: 2026-04-12 14:23 │ Duration: 12.4s                           │
│                                                                            │
│  ┌─ Summary ───────────────────────────────────────────────────────────┐  │
│  │ Water utility bill from City Water Company for March 2026 usage.    │  │
│  │ Total amount: $45.20. Account: ACC-789456. Due by April 30, 2026.  │  │
│  └─────────────────────────────────────────────────────────────────────┘  │
│                                                                            │
│  ┌─ Structured Data ──────────────────────────────────────────────────┐   │
│  │ {                                                                    │  │
│  │   "vendor": "City Water Company",                                   │  │
│  │   "invoiceNumber": "INV-2026-1234",                                 │  │
│  │   "invoiceDate": "2026-04-01",                                      │  │
│  │   "totalAmount": 45.20,                                             │  │
│  │   "lineItems": [                                                     │  │
│  │     { "description": "Water usage - March", "unitPrice": 38.50 },  │  │
│  │     { "description": "Service fee", "unitPrice": 6.70 }            │  │
│  │   ]                                                                  │  │
│  │ }                                                                    │  │
│  └─────────────────────────────────────────────────────────────────────┘  │
│                                                                            │
│  ┌─ Full Extraction ──────────────────────────────────────────────────┐   │
│  │ [PDF Document: 1 pages]                                             │  │
│  │ [Title: Water Bill Statement]                                       │  │
│  │                                                                      │  │
│  │ --- Page 1 ---                                                       │  │
│  │ CITY WATER COMPANY                                                   │  │
│  │ Statement Date: April 1, 2026                                        │  │
│  │ Account: ACC-789456                                                  │  │
│  │ ...                                                                  │  │
│  └──────────────────────────────────────────────────────────────────────┘ │
│                                                                            │
│  Tags: [invoices] [water] [city-water-company] [+Add]                     │
│                                                                            │
│ [Save Changes] [Reprocess] [Edit Skill] [Close]                           │
└────────────────────────────────────────────────────────────────────────────┘
```

Current implementation notes:
- Changing `Document Type` records a correction. If the corrected type already maps to an existing skill, explicit reprocess reuses that skill mapping instead of creating a new automatic skill version.
- `Edit Skill` offers guided and advanced modes. Both expose structured-vision mode and an approximate token/context budget so long skills are easier to reason about before saving.
- Skill saves sanitize YAML frontmatter back to the supported contract (`name`, `description`, `documentTypes`, optional `version`), and load/save failures are surfaced as dialogs instead of crashing the TUI.

---

## 5. Wizard View (First-Time Setup)

Current implementation notes:
- The wizard runs in **4 steps**: watch folder, file handling, LLM configuration, review.
- `KeepFilesInPlace` defaults to `true` so the first saved configuration is non-destructive.
- The review step clearly states that watching remains stopped until the user starts it from Settings.

```csharp
// Console/Views/WizardView.cs
namespace FileSentinel.Console.Views;

using Terminal.Gui;

public class WizardView : Window
{
    private readonly ILlmProviderFactory _providerFactory;
    private readonly LlmOptions _llmOptions = new();
    private readonly WatcherOptions _watcherOptions = new();
    private int _currentStep = 0;

    public event EventHandler<WizardCompletedEventArgs>? WizardCompleted;

    public WizardView(ILlmProviderFactory providerFactory)
    {
        _providerFactory = providerFactory;
        Title = "File Sentinel Setup";
        
        ShowStep(0);
    }

    private void ShowStep(int step)
    {
        RemoveAll();
        _currentStep = step;

        switch (step)
        {
            case 0: ShowProviderStep(); break;
            case 1: ShowModelConfigStep(); break;
            case 2: ShowFolderStep(); break;
            case 3: ShowDocumentTypesStep(); break;
            case 4: ShowSummaryStep(); break;
        }
    }

    private void ShowProviderStep()
    {
        var label = new Label("Step 1 of 4: Select LLM Provider") { X = 1, Y = 1 };
        Add(label);

        var radioGroup = new RadioGroup(new[] 
        {
            "OpenAI Compatible API (Cloud or local API endpoint)",
            "Ollama (Local inference server - recommended)",
            "LlamaSharp (Fully embedded - no dependencies)"
        }) { X = 3, Y = 3 };
        Add(radioGroup);

        // Dynamic fields based on selection
        var detailsFrame = new FrameView("Provider Settings") 
        { 
            X = 3, Y = 8, Width = Dim.Fill(3), Height = 10 
        };
        Add(detailsFrame);

        radioGroup.SelectedItemChanged += (_, args) =>
        {
            detailsFrame.RemoveAll();
            switch (args.SelectedItem)
            {
                case 0: // OpenAI
                    AddOpenAiFields(detailsFrame);
                    break;
                case 1: // Ollama
                    AddOllamaFields(detailsFrame);
                    break;
                case 2: // LlamaSharp
                    AddLlamaSharpFields(detailsFrame);
                    break;
            }
        };

        var testBtn = new Button("Test Connection") { X = 3, Y = 19 };
        testBtn.Accept += async (_, _) =>
        {
            var result = await _providerFactory.TestConnectionAsync(_llmOptions);
            MessageBox.Query("Connection Test", 
                result.IsSuccess ? $"✓ {result.Value}" : $"✗ {result.Errors.First().Message}",
                "OK");
        };
        Add(testBtn);

        var nextBtn = new Button("Next >") { X = Pos.Right(testBtn) + 2, Y = 19 };
        nextBtn.Accept += (_, _) => ShowStep(1);
        Add(nextBtn);
    }

    private void ShowModelConfigStep()
    {
        var label = new Label("Step 2 of 4: Model Configuration") { X = 1, Y = 1 };
        Add(label);

        var separateCheck = new CheckBox("Use separate vision and text models") { X = 3, Y = 3 };
        Add(separateCheck);

        var visionLabel = new Label("Vision Model:") { X = 3, Y = 5 };
        var visionField = new TextField(_llmOptions.VisionModel ?? "qwen3-vl:2b-instruct") 
        { 
            X = 20, Y = 5, Width = 40 
        };
        
        var textLabel = new Label("Text Model:") { X = 3, Y = 7 };
        var textField = new TextField(_llmOptions.TextModel) 
        { 
            X = 20, Y = 7, Width = 40 
        };

        var embedLabel = new Label("Embed Model:") { X = 3, Y = 9 };
        var embedField = new TextField(_llmOptions.EmbeddingModel) 
        { 
            X = 20, Y = 9, Width = 40 
        };

        Add(visionLabel, visionField, textLabel, textField, embedLabel, embedField);

        // Model list (if Ollama or LlamaSharp)
        var modelListFrame = new FrameView("Available Models") 
        { 
            X = 3, Y = 11, Width = Dim.Fill(3), Height = 8 
        };
        var modelList = new ListView() { Width = Dim.Fill(), Height = Dim.Fill() };
        modelListFrame.Add(modelList);
        Add(modelListFrame);

        // Load models async
        _ = LoadModelsAsync(modelList);

        var backBtn = new Button("< Back") { X = 3, Y = 20 };
        backBtn.Accept += (_, _) => ShowStep(0);
        var nextBtn = new Button("Next >") { X = 14, Y = 20 };
        nextBtn.Accept += (_, _) =>
        {
            _llmOptions.UseSeparateModels = separateCheck.CheckedState == CheckState.Checked;
            _llmOptions.VisionModel = visionField.Text?.ToString();
            _llmOptions.TextModel = textField.Text?.ToString() ?? _llmOptions.TextModel;
            _llmOptions.EmbeddingModel = embedField.Text?.ToString() ?? _llmOptions.EmbeddingModel;
            ShowStep(2);
        };
        Add(backBtn, nextBtn);
    }

    private void ShowFolderStep()
    {
        var label = new Label("Step 3 of 4: Folder Configuration") { X = 1, Y = 1 };
        Add(label);

        var sourceLabel = new Label("Watch Folder:") { X = 3, Y = 3 };
        var sourceField = new TextField("") { X = 20, Y = 3, Width = 40 };
        var sourceBrowse = new Button("Browse") { X = 62, Y = 3 };
        sourceBrowse.Accept += (_, _) =>
        {
            var dialog = new OpenDialog("Select Watch Folder", "") { CanChooseDirectories = true };
            Application.Run(dialog);
            if (!dialog.Canceled && dialog.FilePaths.Count > 0)
                sourceField.Text = dialog.FilePaths.First();
        };

        var processedLabel = new Label("Processed To:") { X = 3, Y = 5 };
        var processedField = new TextField("") { X = 20, Y = 5, Width = 40 };
        
        var failedLabel = new Label("Failed To:") { X = 3, Y = 7 };
        var failedField = new TextField("") { X = 20, Y = 7, Width = 40 };

        Add(sourceLabel, sourceField, sourceBrowse);
        Add(processedLabel, processedField, failedLabel, failedField);

        var backBtn = new Button("< Back") { X = 3, Y = 10 };
        backBtn.Accept += (_, _) => ShowStep(1);
        var nextBtn = new Button("Next >") { X = 14, Y = 10 };
        nextBtn.Accept += (_, _) =>
        {
            _watcherOptions.SourceFolder = sourceField.Text?.ToString() ?? "";
            _watcherOptions.ProcessedFolder = processedField.Text?.ToString() ?? "";
            _watcherOptions.FailedFolder = failedField.Text?.ToString() ?? "";
            ShowStep(3);
        };
        Add(backBtn, nextBtn);
    }

    private void ShowDocumentTypesStep()
    {
        var label = new Label("Step 4 of 4: Expected Document Types (optional)") { X = 1, Y = 1 };
        Add(label);

        var hint = new Label("Select the types of files you expect. " +
            "Unknown types will be auto-suggested by the AI.") { X = 3, Y = 3 };
        Add(hint);

        var types = new[] { "Invoice", "Receipt", "Recipe", "Whitepaper", "Photo", "Letter", "Report" };
        for (int i = 0; i < types.Length; i++)
        {
            var checkbox = new CheckBox(types[i]) { X = 3, Y = 5 + i };
            checkbox.CheckedState = CheckState.Checked;
            Add(checkbox);
        }

        var customLabel = new Label("Custom type:") { X = 3, Y = 5 + types.Length + 1 };
        var customField = new TextField("") { X = 18, Y = 5 + types.Length + 1, Width = 30 };
        Add(customLabel, customField);

        var backBtn = new Button("< Back") { X = 3, Y = 5 + types.Length + 3 };
        backBtn.Accept += (_, _) => ShowStep(2);
        var finishBtn = new Button("Save & Start >") { X = 14, Y = 5 + types.Length + 3 };
        finishBtn.Accept += (_, _) =>
        {
            WizardCompleted?.Invoke(this, new WizardCompletedEventArgs(_llmOptions, _watcherOptions));
        };
        Add(backBtn, finishBtn);
    }

    private async Task LoadModelsAsync(ListView modelList)
    {
        var result = await _providerFactory.ListModelsAsync(_llmOptions);
        if (result.IsSuccess)
        {
            var items = result.Value
                .Select(m => $"{m.Name} {(m.SupportsVision ? "[Vision]" : "")} " +
                    $"{(m.IsDownloaded ? "✓" : "↓")}")
                .ToList();
            Application.MainLoop?.Invoke(() => modelList.SetSource(items));
        }
    }

    private void AddOpenAiFields(View container)
    {
        container.Add(new Label("API URL:") { X = 1, Y = 0 });
        container.Add(new TextField("https://api.openai.com") { X = 12, Y = 0, Width = 40 });
        container.Add(new Label("API Key:") { X = 1, Y = 2 });
        container.Add(new TextField("") { X = 12, Y = 2, Width = 40, Secret = true });
        container.Add(new Label("Model:") { X = 1, Y = 4 });
        container.Add(new TextField("gpt-4o-mini") { X = 12, Y = 4, Width = 40 });
    }

    private void AddOllamaFields(View container)
    {
        container.Add(new Label("Ollama URL:") { X = 1, Y = 0 });
        container.Add(new TextField("http://localhost:11434") { X = 14, Y = 0, Width = 40 });
        container.Add(new Label("Ensure Ollama is running: 'ollama serve'") { X = 1, Y = 2 });
    }

    private void AddLlamaSharpFields(View container)
    {
        container.Add(new Label("Model Dir:") { X = 1, Y = 0 });
        container.Add(new TextField("./models") { X = 14, Y = 0, Width = 40 });
        container.Add(new Label("GPU Layers:") { X = 1, Y = 2 });
        container.Add(new TextField("-1") { X = 14, Y = 2, Width = 10 });
        container.Add(new Label("(-1 = all on GPU, 0 = CPU only)") { X = 26, Y = 2 });
    }
}

public class WizardCompletedEventArgs : EventArgs
{
    public LlmOptions LlmOptions { get; }
    public WatcherOptions WatcherOptions { get; }
    
    public WizardCompletedEventArgs(LlmOptions llm, WatcherOptions watcher)
    {
        LlmOptions = llm;
        WatcherOptions = watcher;
    }
}
```

---

## 6. Main Window Layout

```csharp
// Console/Views/MainWindow.cs  
namespace FileSentinel.Console.Views;

using Terminal.Gui;

public class MainWindow : Window
{
    private readonly TabView _tabView;
    private readonly DashboardView _dashboard;
    private readonly ChatView _chat;
    private readonly FileBrowserView _fileBrowser;
    private readonly TagExplorerView _tagExplorer;
    private readonly SettingsView _settings;
    private readonly StatusBar _statusBar;

    public MainWindow(
        DashboardView dashboard,
        ChatView chat,
        FileBrowserView fileBrowser,
        TagExplorerView tagExplorer,
        SettingsView settings)
    {
        _dashboard = dashboard;
        _chat = chat;
        _fileBrowser = fileBrowser;
        _tagExplorer = tagExplorer;
        _settings = settings;
        
        Title = "File Sentinel";
        
        _tabView = new TabView()
        {
            X = 0, Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(1) // Leave room for status bar
        };

        _tabView.AddTab(new TabView.Tab("Dashboard", _dashboard), false);
        _tabView.AddTab(new TabView.Tab("Chat", _chat), false);
        _tabView.AddTab(new TabView.Tab("Files", _fileBrowser), false);
        _tabView.AddTab(new TabView.Tab("Tags", _tagExplorer), false);
        _tabView.AddTab(new TabView.Tab("Settings", _settings), false);

        Add(_tabView);

        // Status bar at bottom
        _statusBar = new StatusBar(new StatusItem[]
        {
            new(Key.F1, "~F1~ Help", () => ShowHelp()),
            new(Key.F5, "~F5~ Refresh", () => RefreshCurrentTab()),
            new(Key.CtrlMask | Key.Q, "~^Q~ Quit", () => RequestStop()),
        });
        Add(_statusBar);
    }

    private void ShowHelp()
    {
        MessageBox.Query("File Sentinel Help", """
            Shortcuts:
            #invoices, #receipts, #recipes  — Filter by tag
            @today, @thisweek, @thismonth   — Time filters
            /help                           — Show this help
            /stats                          — Show statistics
            /reprocess <file>               — Reprocess a file
            F5                              — Refresh current view
            Ctrl+Q                          — Quit
            """, "OK");
    }

    private void RefreshCurrentTab()
    {
        // Trigger refresh on the active tab
        if (_tabView.SelectedTab?.View == _dashboard) _dashboard.Refresh();
        else if (_tabView.SelectedTab?.View == _fileBrowser) _fileBrowser.Refresh();
        else if (_tabView.SelectedTab?.View == _tagExplorer) _tagExplorer.Refresh();
    }

    public void UpdateStatus(string watchFolder, string llmProvider, string modelName, int gpuPercent)
    {
        // Update status bar text
        // This would be called from background monitoring
    }
}
```

---

## 7. Terminal.Gui Package Reference

```xml
<!-- FileSentinel.Console.csproj -->
<ItemGroup>
    <PackageReference Include="Terminal.Gui" Version="2.*" />
</ItemGroup>
```

### Alternative Consideration: Spectre.Console

If Terminal.Gui proves too complex for the wizard flows, consider **Spectre.Console** for simpler interactive prompts:

```csharp
// Spectre.Console wizard alternative
var provider = AnsiConsole.Prompt(
    new SelectionPrompt<string>()
        .Title("Select LLM Provider:")
        .AddChoices("OpenAI Compatible", "Ollama (Local)", "LlamaSharp (Embedded)"));

var url = AnsiConsole.Ask<string>("Ollama URL:", "http://localhost:11434");
```

**Decision**: Use Terminal.Gui for the main application (dashboard, chat, file browser) but Spectre.Console can be used for the wizard if the Terminal.Gui Wizard class proves insufficient. Both packages can coexist.

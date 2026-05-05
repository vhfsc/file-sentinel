using Terminal.Gui;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using FileSentinel.Application.Configuration;
using FileSentinel.Application.Interfaces;
using FileSentinel.Application.Queries;
using FileSentinel.Domain;
using FileSentinel.Infrastructure;
using FileSentinel.Infrastructure.Data;
using FileSentinel.Infrastructure.Processing;
using FileSentinel.Infrastructure.Skills;
using Microsoft.EntityFrameworkCore;

namespace FileSentinel.Console.Views;

public class SettingsView : View, IRefreshable
{
    private readonly IServiceProvider _services;

    // Track selected provider for dynamic field visibility
    private LlmProviderType _selectedProvider;
    private string _chatPromptAddendum;

    // Provider-specific field containers
    private readonly View _ollamaFields;
    private readonly View _openAiFields;
    private readonly View _llamaSharpFields;

    // Common model fields
    private readonly TextField _textModelField;
    private readonly TextField _visionModelField;
    private readonly TextField _embeddingField;

    // Ollama fields
    private readonly TextField _ollamaUrlField;

    // OpenAI fields
    private readonly TextField _openAiUrlField;
    private readonly TextField _openAiApiKeyField;

    // LlamaSharp fields
    private readonly TextField _modelDirField;
    private readonly TextField _modelFileField;
    private readonly TextField _embModelFileField;
    private readonly TextField _gpuLayersField;
    private readonly TextField _contextSizeField;

    public SettingsView(IServiceProvider services)
    {
        _services = services;
        Width = Dim.Fill();
        Height = Dim.Fill();

        // Scrollable container so settings are accessible on small terminals
        var scrollView = new ScrollView
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(2), // leave room for the Save button at the bottom
            ShowVerticalScrollIndicator = true,
            ShowHorizontalScrollIndicator = false
        };

        // Use IOptionsMonitor to get latest config values (important after wizard saves config)
        var llmOptions = _services.GetService<IOptionsMonitor<LlmOptions>>()?.CurrentValue ?? new LlmOptions();
        var watcherOptions = _services.GetService<IOptionsMonitor<WatcherOptions>>()?.CurrentValue ?? new WatcherOptions();
        var processingOptions = _services.GetService<IOptionsMonitor<ProcessingOptions>>()?.CurrentValue ?? new ProcessingOptions();
        var ragOptions = _services.GetService<IOptionsMonitor<RagOptions>>()?.CurrentValue ?? new RagOptions();

        var savedWatcherOptions = AppSettingsFile.ReadSection<WatcherOptions>(WatcherOptions.Section);
        if (string.IsNullOrEmpty(watcherOptions.SourceFolder) && savedWatcherOptions is not null)
            watcherOptions = savedWatcherOptions;
        _chatPromptAddendum = ragOptions.SystemPromptAddendum ?? "";
        _selectedProvider = llmOptions.Provider;

        // LLM Settings
        var llmFrame = new FrameView("LLM Configuration")
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = 17
        };

        // Provider RadioGroup (matches setup wizard)
        var providerLabel = new Label("Provider:") { X = 1, Y = 0 };
        var providerRadio = new RadioGroup(new NStack.ustring[] { "Ollama" }) //, "OpenAi", "LlamaSharp"
        {
            X = 20,
            Y = 0,
            SelectedItem = (int)_selectedProvider
        };

        // Common model fields
        var textModelLabel = new Label("Text Model:") { X = 1, Y = 2 };
        _textModelField = new TextField(llmOptions.TextModel) { X = 20, Y = 2, Width = 30 };

        var visionModelLabel = new Label("Vision Model:") { X = 1, Y = 3 };
        _visionModelField = new TextField(llmOptions.VisionModel ?? "") { X = 20, Y = 3, Width = 30 };

        var embeddingLabel = new Label("Embed Model:") { X = 1, Y = 4 };
        _embeddingField = new TextField(llmOptions.EmbeddingModel) { X = 20, Y = 4, Width = 30 };

        // --- Ollama-specific fields ---
        _ollamaFields = new View { X = 0, Y = 5, Width = Dim.Fill(), Height = 2, Visible = _selectedProvider == LlmProviderType.Ollama };
        var ollamaUrlLabel = new Label("Ollama URL:") { X = 1, Y = 0 };
        _ollamaUrlField = new TextField(llmOptions.OllamaUrl) { X = 20, Y = 0, Width = 40 };
        _ollamaFields.Add(ollamaUrlLabel, _ollamaUrlField);

        // --- OpenAI-specific fields ---
        _openAiFields = new View { X = 0, Y = 5, Width = Dim.Fill(), Height = 3, Visible = _selectedProvider == LlmProviderType.OpenAi };
        var openAiUrlLabel = new Label("OpenAI URL:") { X = 1, Y = 0 };
        _openAiUrlField = new TextField(llmOptions.OpenAiUrl ?? "https://api.openai.com/v1") { X = 20, Y = 0, Width = 40 };
        var openAiKeyLabel = new Label("API Key:") { X = 1, Y = 1 };
        _openAiApiKeyField = new TextField(llmOptions.OpenAiApiKey ?? "") { X = 20, Y = 1, Width = 40, Secret = true };
        _openAiFields.Add(openAiUrlLabel, _openAiUrlField, openAiKeyLabel, _openAiApiKeyField);

        // --- LlamaSharp-specific fields ---
        _llamaSharpFields = new View { X = 0, Y = 5, Width = Dim.Fill(), Height = 6, Visible = _selectedProvider == LlmProviderType.LlamaSharp };
        var modelDirLabel = new Label("Model Dir:") { X = 1, Y = 0 };
        _modelDirField = new TextField(llmOptions.ModelDirectory) { X = 20, Y = 0, Width = 40 };
        var modelFileLabel = new Label("Model File:") { X = 1, Y = 1 };
        _modelFileField = new TextField(llmOptions.ModelFileName) { X = 20, Y = 1, Width = 40 };
        var embModelFileLabel = new Label("Embed Model:") { X = 1, Y = 2 };
        _embModelFileField = new TextField(llmOptions.EmbeddingModelFileName ?? "") { X = 20, Y = 2, Width = 40 };
        var gpuLayersLabel = new Label("GPU Layers:") { X = 1, Y = 3 };
        _gpuLayersField = new TextField(llmOptions.GpuLayerCount.ToString()) { X = 20, Y = 3, Width = 10 };
        var ctxSizeLabel = new Label("Context Size:") { X = 1, Y = 4 };
        _contextSizeField = new TextField(llmOptions.ContextSize.ToString()) { X = 20, Y = 4, Width = 10 };
        _llamaSharpFields.Add(modelDirLabel, _modelDirField, modelFileLabel, _modelFileField,
            embModelFileLabel, _embModelFileField, gpuLayersLabel, _gpuLayersField, ctxSizeLabel, _contextSizeField);

        // Switch provider-specific fields on RadioGroup change
        providerRadio.SelectedItemChanged += (e) =>
        {
            _selectedProvider = (LlmProviderType)providerRadio.SelectedItem;
            _ollamaFields.Visible = _selectedProvider == LlmProviderType.Ollama;
            _openAiFields.Visible = _selectedProvider == LlmProviderType.OpenAi;
            _llamaSharpFields.Visible = _selectedProvider == LlmProviderType.LlamaSharp;
        };

        // Test & List buttons
        var testBtn = new Button("Test Connection") { X = 1, Y = 12 };
        var testResult = new Label("") { X = 22, Y = 12, Width = 40 };

        testBtn.Clicked += () =>
        {
            testResult.Text = "Testing...";
            var testUrl = _selectedProvider == LlmProviderType.OpenAi
                ? (_openAiUrlField.Text?.ToString() ?? "https://api.openai.com/v1")
                : (_ollamaUrlField.Text?.ToString() ?? "http://localhost:11434");
            var testModel = _textModelField.Text?.ToString() ?? "qwen3:4b-instruct";
            Task.Run(async () =>
            {
                var factory = _services.GetRequiredService<ILlmProviderFactory>();
                var result = await factory.TestConnectionAsync(testUrl, testModel);
                Terminal.Gui.Application.MainLoop.Invoke(() =>
                {
                    testResult.Text = result.IsSuccess
                        ? $"OK: {result.Value}"
                        : $"FAIL: {result.Errors.First().Message}";
                });
            });
        };

        var listModelsBtn = new Button("List Models") { X = 40, Y = 12 };
        listModelsBtn.Clicked += () =>
        {
            var testUrl = _selectedProvider == LlmProviderType.OpenAi
                ? (_openAiUrlField.Text?.ToString() ?? "https://api.openai.com/v1")
                : (_ollamaUrlField.Text?.ToString() ?? "http://localhost:11434");
            Task.Run(async () =>
            {
                var factory = _services.GetRequiredService<ILlmProviderFactory>();
                var result = await factory.ListModelsAsync(testUrl);
                Terminal.Gui.Application.MainLoop.Invoke(() =>
                {
                    if (result.IsSuccess)
                        MessageBox.Query("Available Models", string.Join("\n", result.Value), "OK");
                    else
                        MessageBox.ErrorQuery("Error", result.Errors.First().Message, "OK");
                });
            });
        };

        var chatPromptBtn = new Button("Edit Chat Prompt") { X = 1, Y = 14 };
        var chatPromptStatus = new Label(string.IsNullOrWhiteSpace(_chatPromptAddendum)
            ? "Using built-in prompt"
            : "Custom chat instructions loaded")
        {
            X = 22,
            Y = 14,
            Width = 50
        };

        chatPromptBtn.Clicked += () =>
        {
            var dialog = new Dialog("Chat Prompt")
            {
                Width = Dim.Fill(4),
                Height = Dim.Fill(4)
            };

            var helpLabel = new Label(
                "Add extra instructions for the chat assistant.\nLeave empty to use only the built-in prompt.\nChanges take effect immediately (no restart needed).")
            {
                X = 1,
                Y = 0,
                Width = Dim.Fill(1),
                Height = 3
            };

            var editor = new TextView
            {
                X = 1,
                Y = 4,
                Width = Dim.Fill(1),
                Height = Dim.Fill(2),
                Text = _chatPromptAddendum,
                WordWrap = false
            };

            var savePromptBtn = new Button("Save Prompt");
            savePromptBtn.Clicked += () =>
            {
                _chatPromptAddendum = editor.Text?.ToString() ?? "";

                // Update live RagOptions so prompt takes effect immediately (no restart)
                var liveRagOptions = _services.GetService<IOptionsMonitor<RagOptions>>()?.CurrentValue;
                if (liveRagOptions != null)
                    liveRagOptions.SystemPromptAddendum = _chatPromptAddendum;

                chatPromptStatus.Text = string.IsNullOrWhiteSpace(_chatPromptAddendum)
                    ? "Using built-in prompt"
                    : "Custom chat instructions loaded";
                Terminal.Gui.Application.RequestStop();
            };

            var clearPromptBtn = new Button("Clear");
            clearPromptBtn.Clicked += () => editor.Text = "";

            var cancelPromptBtn = new Button("Cancel");
            cancelPromptBtn.Clicked += () => Terminal.Gui.Application.RequestStop();

            dialog.Add(helpLabel, editor);
            dialog.AddButton(savePromptBtn);
            dialog.AddButton(clearPromptBtn);
            dialog.AddButton(cancelPromptBtn);
            Terminal.Gui.Application.Run(dialog);
        };

        llmFrame.Add(providerLabel, providerRadio, textModelLabel, _textModelField,
            visionModelLabel, _visionModelField, embeddingLabel, _embeddingField,
            _ollamaFields, _openAiFields, _llamaSharpFields,
            testBtn, testResult, listModelsBtn, chatPromptBtn, chatPromptStatus);

        // Watcher Settings
        var watcherFrame = new FrameView("File Watcher")
        {
            X = 0,
            Y = Pos.Bottom(llmFrame) + 1,
            Width = Dim.Fill(),
            Height = 13
        };

        var watchFolderLabel = new Label("Watch Folder:") { X = 1, Y = 0 };
        var watchFolderField = new TextField(watcherOptions.SourceFolder) { X = 20, Y = 0, Width = 40 };

        var browseFolderBtn = new Button("Browse...") { X = 61, Y = 0 };
        browseFolderBtn.Clicked += () =>
        {
            var dialog = new OpenDialog("Select Watch Folder", "Choose a folder to watch")
            {
                CanChooseDirectories = true,
                CanChooseFiles = false
            };
            Terminal.Gui.Application.Run(dialog);
            if (!dialog.Canceled && dialog.FilePath != null)
                watchFolderField.Text = dialog.FilePath.ToString();
        };

        var processedLabel = new Label("Processed To:") { X = 1, Y = 1, Visible = !watcherOptions.KeepFilesInPlace };
        var processedField = new TextField(watcherOptions.ProcessedFolder) { X = 20, Y = 1, Width = 50, Visible = !watcherOptions.KeepFilesInPlace };

        var failedLabel = new Label("Failed To:") { X = 1, Y = 2, Visible = !watcherOptions.KeepFilesInPlace };
        var failedField = new TextField(watcherOptions.FailedFolder) { X = 20, Y = 2, Width = 50, Visible = !watcherOptions.KeepFilesInPlace };

        var subdirsCheck = new CheckBox("Include Subdirectories", watcherOptions.IncludeSubdirectories)
        {
            X = 1, Y = 3
        };

        var keepInPlaceCheck = new CheckBox("Keep Files In Place (don't move after processing)", watcherOptions.KeepFilesInPlace)
        {
            X = 1, Y = 4
        };

        keepInPlaceCheck.Toggled += (prev) =>
        {
            var movingFiles = !keepInPlaceCheck.Checked;
            processedLabel.Visible = movingFiles;
            processedField.Visible = movingFiles;
            failedLabel.Visible = movingFiles;
            failedField.Visible = movingFiles;
        };

        var fileTypesLabel = new Label("Allowed Types:") { X = 1, Y = 5 };
        var fileTypesField = new TextField(
            watcherOptions.AllowedExtensions.Length > 0
                ? string.Join(", ", watcherOptions.AllowedExtensions)
                : "(all)")
        {
            X = 20, Y = 5, Width = 50
        };
        var fileTypesHint = new Label("e.g. .pdf, .jpg, .docx (empty=all)") { X = 1, Y = 6 };
        var savedWatcherState = CreateWatcherFormState(watcherOptions);

        var autoStartCheck = new CheckBox("Start watching automatically on app launch", watcherOptions.AutoStartOnLaunch)
        {
            X = 1,
            Y = 7
        };

        var startWatchBtn = new Button("Start Watching") { X = 1, Y = 8 };
        var stopWatchBtn = new Button("Stop Watching") { X = 22, Y = 8 };
        var watchStatus = new Label("") { X = 42, Y = 8 };
        var watcherService = _services.GetService<FileWatcherService>();
        watchStatus.Text = watcherService?.IsWatching == true ? "[*] Watching" : "[ ] Stopped";

        startWatchBtn.Clicked += () =>
        {
            if (CreateWatcherFormState(watchFolderField, processedField, failedField, subdirsCheck, keepInPlaceCheck, fileTypesField, autoStartCheck) != savedWatcherState)
            {
                MessageBox.ErrorQuery("Save Required", "Save watcher settings before starting watching.", "OK");
                return;
            }

            var watcher = _services.GetService<FileWatcherService>();
            watcher?.StartWatching();
            watchStatus.Text = watcher?.IsWatching == true ? "[*] Watching" : "[ ] Stopped";
        };

        stopWatchBtn.Clicked += () =>
        {
            var watcher = _services.GetService<FileWatcherService>();
            watcher?.StopWatching();
            watchStatus.Text = watcher?.IsWatching == true ? "[*] Watching" : "[ ] Stopped";
        };

        watcherFrame.Add(watchFolderLabel, watchFolderField, browseFolderBtn, processedLabel, processedField,
            failedLabel, failedField, subdirsCheck, keepInPlaceCheck, fileTypesLabel, fileTypesField, fileTypesHint,
            autoStartCheck, startWatchBtn, stopWatchBtn, watchStatus);

        // Skills management
        var skillsFrame = new FrameView("Skills")
        {
            X = 0,
            Y = Pos.Bottom(watcherFrame) + 1,
            Width = Dim.Fill(),
            Height = 10
        };

        var skillRegistry = _services.GetService<ISkillRegistry>();
        var allSkills = skillRegistry?.GetAllSkillNames() ?? [];
        var skillCheckboxes = new List<(CheckBox check, string name)>();

        var skillsScrollLabel = new Label("Enable/Disable Skills:") { X = 1, Y = 0 };
        var skillY = 1;
        foreach (var sName in allSkills)
        {
            var isEnabled = skillRegistry != null && !skillRegistry.IsSkillDisabled(sName);
            var info = skillRegistry?.GetSkillInfo(sName) ?? ("", (IReadOnlyList<string>)Array.Empty<string>());
            var docTypes = info.DocumentTypes.Count > 0 ? $" [{string.Join(", ", info.DocumentTypes)}]" : "";
            var cb = new CheckBox($"{sName}{docTypes}", isEnabled)
            {
                X = 1, Y = skillY
            };
            skillCheckboxes.Add((cb, sName));
            skillsFrame.Add(cb);
            skillY++;
        }

        var buttonsY = Math.Max(skillY + 1, 5);
        var learnBtn = new Button("Learn from Corrections") { X = 1, Y = buttonsY };
        var learnStatus = new Label("") { X = 30, Y = buttonsY, Width = 40 };

        learnBtn.Clicked += () =>
        {
            learnStatus.Text = "Learning...";
            Task.Run(async () =>
            {
                using var scope = _services.CreateScope();
                var learner = scope.ServiceProvider.GetRequiredService<ILearningService>();
                await learner.LearnFromCorrectionsAsync();
                Terminal.Gui.Application.MainLoop.Invoke(() =>
                {
                    learnStatus.Text = "Done! Skills updated.";
                });
            });
        };

        var viewSkillsBtn = new Button("Browse & Edit Skills") { X = 1, Y = buttonsY + 1 };
        viewSkillsBtn.Clicked += () =>
        {
            var names = skillRegistry?.GetAllSkillNames() ?? [];
            if (names.Count == 0)
            {
                MessageBox.Query("Skills", "No skills loaded.\nPlace .md skill files in the skills directory.", "OK");
                return;
            }

            ShowSkillBrowser(names.ToList());
        };

        // Adjust skills frame height dynamically to fit all checkboxes + buttons
        skillsFrame.Height = Math.Max(10, buttonsY + 4);
        skillsFrame.Add(skillsScrollLabel, learnBtn, learnStatus, viewSkillsBtn);

        // Database Management
        var dbFrame = new FrameView("Database Management")
        {
            X = 0,
            Y = Pos.Bottom(skillsFrame) + 1,
            Width = Dim.Fill(),
            Height = 7
        };

        var resetDbBtn = new Button("Reset Databases") { X = 1, Y = 0 };
        var dbStatus = new Label("") { X = 25, Y = 0, Width = 50 };

        resetDbBtn.Clicked += () =>
        {
            var confirm = MessageBox.ErrorQuery("Confirm Reset",
                "This will DELETE all processed file data and vector embeddings.\nThis action cannot be undone.\n\nContinue?",
                "Delete All", "Cancel");

            if (confirm == 0)
            {
                try
                {
                    using var scope = _services.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    db.Database.EnsureDeleted();
                    db.Database.Migrate();

                    var storageOpts = scope.ServiceProvider.GetService<IOptions<StorageOptions>>()?.Value;
                    var vectorPath = FileSentinel.Infrastructure.AppPathResolver.ResolveFromAppBase(
                        storageOpts?.VectorDatabasePath ?? "./data/vectors.db");
                    if (File.Exists(vectorPath))
                    {
                        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                        File.Delete(vectorPath);
                    }

                    dbStatus.Text = "Databases reset successfully.";
                }
                catch (Exception ex)
                {
                    dbStatus.Text = $"Error: {ex.Message}";
                }
            }
        };

        var exportBtn = new Button("Export Report") { X = 1, Y = 2 };
        var exportStatus = new Label("") { X = 22, Y = 2, Width = 50 };

        exportBtn.Clicked += () =>
        {
            exportStatus.Text = "Generating report...";
            Task.Run(async () =>
            {
                try
                {
                    using var scope = _services.CreateScope();
                    var repo = scope.ServiceProvider.GetRequiredService<IProcessedFileRepository>();
                    var stats = await repo.GetStatsAsync();
                    var files = await repo.GetRecentAsync(500);

                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine("# File Sentinel Report");
                    sb.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                    sb.AppendLine();
                    sb.AppendLine("## Summary");
                    sb.AppendLine($"- Total processed: {stats.TotalProcessed}");
                    sb.AppendLine($"- Processed today: {stats.ProcessedToday}");
                    sb.AppendLine($"- Failed: {stats.Failed}");
                    sb.AppendLine();
                    sb.AppendLine("## Document Types");
                    foreach (var (type, count) in stats.ByDocumentType)
                        sb.AppendLine($"- {type}: {count}");
                    sb.AppendLine();
                    sb.AppendLine("## Tags");
                    foreach (var (tag, count) in stats.TopTags)
                        sb.AppendLine($"- {tag}: {count} files");
                    sb.AppendLine();
                    sb.AppendLine("## Files");
                    sb.AppendLine();
                    foreach (var file in files.OrderBy(f => f.DocumentType).ThenBy(f => f.OriginalFileName))
                    {
                        var tags = file.Tags.Count > 0 ? string.Join(", ", file.Tags.Select(t => t.Name)) : "none";
                        sb.AppendLine($"### {file.OriginalFileName}");
                        sb.AppendLine($"- **Type:** {file.DocumentType}");
                        sb.AppendLine($"- **Tags:** {tags}");
                        sb.AppendLine($"- **Processed:** {file.ProcessedAt?.ToString("g") ?? "N/A"}");
                        if (!string.IsNullOrWhiteSpace(file.Summary))
                            sb.AppendLine($"- **Summary:** {file.Summary}");
                        sb.AppendLine();
                    }

                    var reportPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "FileSentinel-Report.md");
                    await File.WriteAllTextAsync(reportPath, sb.ToString());

                    Terminal.Gui.Application.MainLoop.Invoke(() =>
                    {
                        exportStatus.Text = $"Saved to Desktop";
                        MessageBox.Query("Report Exported", $"Report saved to:\n{reportPath}", "OK");
                    });
                }
                catch (Exception ex)
                {
                    Terminal.Gui.Application.MainLoop.Invoke(() =>
                    {
                        exportStatus.Text = $"Error: {ex.Message}";
                    });
                }
            });
        };

        dbFrame.Add(resetDbBtn, dbStatus, exportBtn, exportStatus);

        // Save button
        var saveBtn = new Button("Save Settings")
        {
            X = Pos.Center(),
            Y = Pos.AnchorEnd(1)
        };

        saveBtn.Clicked += () =>
        {
            try
            {
                var watchFolder = watchFolderField.Text?.ToString()?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(watchFolder) || !Directory.Exists(watchFolder))
                {
                    MessageBox.ErrorQuery("Error", "Select a valid watch folder before saving.", "OK");
                    return;
                }

                var processedFolder = processedField.Text?.ToString()?.Trim() ?? "_processed";
                var failedFolder = failedField.Text?.ToString()?.Trim() ?? "_failed";
                if (!keepInPlaceCheck.Checked && (string.IsNullOrWhiteSpace(processedFolder) || string.IsNullOrWhiteSpace(failedFolder)))
                {
                    MessageBox.ErrorQuery("Error", "Processed and failed folder names are required when files are moved.", "OK");
                    return;
                }

                var allowedExtensions = ParseExtensionsList(fileTypesField.Text?.ToString());
                var providerNames = new[] { "Ollama", "OpenAi", "LlamaSharp" };
                var providerName = providerNames[(int)_selectedProvider];

                AppSettingsFile.WriteSections(
                    (LlmOptions.Section, new
                    {
                        Provider = providerName,
                        OllamaUrl = _ollamaUrlField.Text?.ToString() ?? "http://localhost:11434",
                        TextModel = _textModelField.Text?.ToString() ?? "qwen3:4b-instruct",
                        VisionModel = _visionModelField.Text?.ToString() ?? "",
                        EmbeddingModel = _embeddingField.Text?.ToString() ?? "nomic-embed-text",
                        UseSeparateModels = true,
                        OpenAiUrl = _openAiUrlField.Text?.ToString() ?? "",
                        OpenAiApiKey = _openAiApiKeyField.Text?.ToString() ?? "",
                        ModelDirectory = _modelDirField.Text?.ToString() ?? "./models",
                        ModelFileName = _modelFileField.Text?.ToString() ?? "",
                        EmbeddingModelFileName = _embModelFileField.Text?.ToString() ?? "",
                        GpuLayerCount = int.TryParse(_gpuLayersField.Text?.ToString(), out var gpu) ? gpu : -1,
                        ContextSize = uint.TryParse(_contextSizeField.Text?.ToString(), out var ctx) ? ctx : 2048,
                        OllamaContextSize = 8192
                    }),
                    (WatcherOptions.Section, new
                    {
                        SourceFolder = watchFolder,
                        ProcessedFolder = processedFolder,
                        FailedFolder = failedFolder,
                        IgnorePatterns = watcherOptions.IgnorePatterns,
                        DebounceMilliseconds = watcherOptions.DebounceMilliseconds,
                        IncludeSubdirectories = subdirsCheck.Checked,
                        ExcludeFolders = watcherOptions.ExcludeFolders,
                        AllowedExtensions = allowedExtensions,
                        KeepFilesInPlace = keepInPlaceCheck.Checked,
                        AutoStartOnLaunch = autoStartCheck.Checked
                    }),
                    (ProcessingOptions.Section, new
                    {
                        MaxConcurrentFiles = processingOptions.MaxConcurrentFiles,
                        SkillsDirectory = processingOptions.SkillsDirectory,
                        MaxRetryCount = processingOptions.MaxRetryCount,
                        PollIntervalSeconds = processingOptions.PollIntervalSeconds,
                        MinClassificationConfidence = processingOptions.MinClassificationConfidence,
                        EnableHotReload = processingOptions.EnableHotReload,
                        EnableVisionQAExtraction = processingOptions.EnableVisionQAExtraction,
                        ExtractionTemperature = processingOptions.ExtractionTemperature,
                        VisionTemperature = processingOptions.VisionTemperature,
                        DisabledSkills = skillCheckboxes
                            .Where(sc => !sc.check.Checked)
                            .Select(sc => sc.name)
                            .ToArray()
                    }),
                    (RagOptions.Section, new
                    {
                        MaxRetrievedDocuments = ragOptions.MaxRetrievedDocuments,
                        MaxContextTokens = ragOptions.MaxContextTokens,
                        MinSimilarityScore = ragOptions.MinSimilarityScore,
                        SqlWeight = ragOptions.SqlWeight,
                        VectorWeight = ragOptions.VectorWeight,
                        ChatTemperature = ragOptions.ChatTemperature,
                        ConversationTargetLookbackTurns = ragOptions.ConversationTargetLookbackTurns,
                        SystemPromptAddendum = _chatPromptAddendum
                    }));

                savedWatcherState = CreateWatcherFormState(
                    watchFolderField,
                    processedField,
                    failedField,
                    subdirsCheck,
                    keepInPlaceCheck,
                    fileTypesField,
                    autoStartCheck);

                MessageBox.Query("Saved", "Settings saved. Watcher changes apply the next time you use Start Watching. Restart to apply LLM provider/model changes.", "OK");
            }
            catch (Exception ex)
            {
                MessageBox.ErrorQuery("Error", $"Failed to save: {ex.Message}", "OK");
            }
        };

        // Calculate total content height for scroll
        // llmFrame(17) + gap(1) + watcherFrame(13) + gap(1) + skillsFrame(dynamic) + gap(1) + dbFrame(7) + padding(2)
        var totalContentHeight = 17 + 1 + 13 + 1 + Math.Max(10, buttonsY + 4) + 1 + 7 + 2;
        scrollView.ContentSize = new Size(200, totalContentHeight);
        scrollView.Add(llmFrame, watcherFrame, skillsFrame, dbFrame);

        Add(scrollView, saveBtn);
    }

    public void Refresh() { }

    private readonly record struct WatcherFormState(
        string SourceFolder,
        string ProcessedFolder,
        string FailedFolder,
        bool IncludeSubdirectories,
        bool KeepFilesInPlace,
        string AllowedExtensionsKey,
        bool AutoStartOnLaunch);

    private static WatcherFormState CreateWatcherFormState(WatcherOptions options)
        => new(
            NormalizeWatcherText(options.SourceFolder),
            NormalizeWatcherText(options.ProcessedFolder),
            NormalizeWatcherText(options.FailedFolder),
            options.IncludeSubdirectories,
            options.KeepFilesInPlace,
            NormalizeExtensions(options.AllowedExtensions),
            options.AutoStartOnLaunch);

    private static WatcherFormState CreateWatcherFormState(
        TextField watchFolderField,
        TextField processedField,
        TextField failedField,
        CheckBox subdirsCheck,
        CheckBox keepInPlaceCheck,
        TextField fileTypesField,
        CheckBox autoStartCheck)
        => new(
            NormalizeWatcherText(watchFolderField.Text?.ToString()),
            NormalizeWatcherText(processedField.Text?.ToString()),
            NormalizeWatcherText(failedField.Text?.ToString()),
            subdirsCheck.Checked,
            keepInPlaceCheck.Checked,
            NormalizeExtensions(ParseExtensionsList(fileTypesField.Text?.ToString())),
            autoStartCheck.Checked);

    private static string NormalizeWatcherText(string? value)
        => value?.Trim() ?? string.Empty;

    private static string NormalizeExtensions(IEnumerable<string> values)
        => string.Join('|', values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim().ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase));

    private static string[] ParseExtensionsList(string? input)
    {
        if (string.IsNullOrWhiteSpace(input) || input == "(all)") return [];
        return input.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(e => e.StartsWith('.') ? e : $".{e}")
            .ToArray();
    }

    /// <summary>
    /// Shows a skill browser dialog with a list of loaded skills.
    /// Double-click or press Enter to open the skill in guided or advanced editor.
    /// </summary>
    private void ShowSkillBrowser(List<string> skillNames)
    {
        var dialog = new Dialog("Skill Browser")
        {
            Width = Dim.Fill(4),
            Height = Dim.Fill(4)
        };

        var helpLabel = new Label("Select a skill and press Enter or double-click to edit.")
        {
            X = 1, Y = 0
        };

        var listView = new ListView(skillNames)
        {
            X = 0, Y = 2,
            Width = Dim.Percent(40),
            Height = Dim.Fill(2)
        };

        // Preview panel on the right
        var previewFrame = new FrameView("Preview")
        {
            X = Pos.Right(listView) + 1, Y = 2,
            Width = Dim.Fill(), Height = Dim.Fill(2)
        };
        var previewStatsLabel = new Label("")
        {
            X = 0,
            Y = Pos.AnchorEnd(1),
            Width = Dim.Fill()
        };
        var previewView = new TextView
        {
            X = 0, Y = 0,
            Width = Dim.Fill(), Height = Dim.Fill(1),
            ReadOnly = true, WordWrap = false
        };
        previewFrame.Add(previewView, previewStatsLabel);

        // Load preview when selection changes
        listView.SelectedItemChanged += (e) =>
        {
            if (e.Item < 0 || e.Item >= skillNames.Count) return;
            var selectedSkill = skillNames[e.Item];

            Task.Run(async () =>
            {
                try
                {
                    using var scope = _services.CreateScope();
                    var registry = scope.ServiceProvider.GetRequiredService<ISkillRegistry>();
                    var content = await registry.GetSkillFileContentsAsync(selectedSkill);
                    Terminal.Gui.Application.MainLoop?.Invoke(() =>
                    {
                        previewView.Text = content ?? "(No content)";
                        previewStatsLabel.Text = SkillEditorVisionModeHelper.BuildTokenUsageText(content);
                    });
                }
                catch (Exception ex)
                {
                    Terminal.Gui.Application.MainLoop?.Invoke(() =>
                    {
                        previewView.Text = $"Failed to load skill preview: {ex.Message}";
                        previewStatsLabel.Text = SkillEditorVisionModeHelper.BuildTokenUsageText(null);
                    });
                }
            });
        };

        // Edit on double-click or Enter
        listView.OpenSelectedItem += (e) =>
        {
            if (listView.SelectedItem < 0 || listView.SelectedItem >= skillNames.Count) return;
            var selectedSkill = skillNames[listView.SelectedItem];

            var choice = MessageBox.Query("Edit Skill",
                $"How would you like to edit '{selectedSkill}'?\n\n" +
                "• Guided: Describe changes in natural language.\n" +
                "• Advanced: Edit the raw skill file directly.",
                "Guided", "Advanced", "Cancel");

            if (choice == 0)
                ShowGuidedSkillEditorFromSettings(selectedSkill);
            else if (choice == 1)
                ShowAdvancedSkillEditorFromSettings(selectedSkill);
        };

        var editBtn = new Button("Edit Selected");
        editBtn.Clicked += () =>
        {
            if (listView.SelectedItem < 0 || listView.SelectedItem >= skillNames.Count) return;
            var selected = skillNames[listView.SelectedItem];
            listView.OnOpenSelectedItem();
        };

        var closeBtn = new Button("Close");
        closeBtn.Clicked += () => Terminal.Gui.Application.RequestStop();

        dialog.Add(helpLabel, listView, previewFrame);
        dialog.AddButton(editBtn);
        dialog.AddButton(closeBtn);

        // Trigger initial preview load
        if (skillNames.Count > 0)
            listView.SelectedItem = 0;

        Terminal.Gui.Application.Run(dialog);
    }

    private void ShowGuidedSkillEditorFromSettings(string skillName)
    {
        if (!TryLoadSkillContentForEditor(skillName, out var currentSkillContent))
            return;

        var initialMode = SkillInstructionOptionsParser.ParseOptionsFromSkillFile(currentSkillContent).StructuredVisionMode;

        var dialog = new Dialog($"Guided Skill Editor — {skillName}")
        {
            Width = Dim.Fill(4),
            Height = Dim.Fill(4)
        };

        var helpLabel = new Label(
            "Describe what you want to change about this skill.\n" +
            "Examples:\n" +
            "  • \"Add a service_type field for electricity, water, gas\"\n" +
            "  • \"Extract the contract end date and renewal terms\"\n" +
            "  • \"Organize files by provider name and year\"\n" +
            "  • \"Set structured vision mode to off/prefer/force for table-like images\"")
        {
            X = 1, Y = 0
        };

        var modeLabel = new Label("Structured vision mode:") { X = 1, Y = 6 };
        var modeRadio = SkillEditorVisionModeHelper.CreateSelector(initialMode);
        modeRadio.X = 26;
        modeRadio.Y = 6;

        var modeHelpLabel = new Label("Off = disable | Prefer = try vision then fallback | Force = require vision path")
        {
            X = 1,
            Y = 9,
            Width = Dim.Fill(1)
        };

        var inputLabel = new Label("Your request:") { X = 1, Y = 11 };
        var inputView = new TextView
        {
            X = 1, Y = 12,
            Width = Dim.Fill(1), Height = 4,
            Text = ""
        };

        var previewLabel = new Label("") { X = 1, Y = 17, Width = Dim.Fill(1) };
        var previewView = new TextView
        {
            X = 1, Y = 18,
            Width = Dim.Fill(1), Height = Dim.Fill(2),
            Text = "(Click 'Generate' to preview changes)",
            ReadOnly = true, WordWrap = false
        };

        void UpdatePreviewLabel(string? previewText)
        {
            var textForEstimate = string.IsNullOrWhiteSpace(previewText)
                || previewText.StartsWith("(Click", StringComparison.Ordinal)
                || previewText.StartsWith("Generating", StringComparison.Ordinal)
                || previewText.StartsWith("Error:", StringComparison.Ordinal)
                    ? currentSkillContent
                    : previewText;

            previewLabel.Text = $"Preview of changes — {SkillEditorVisionModeHelper.BuildTokenUsageText(textForEstimate)}";
        }

        UpdatePreviewLabel(currentSkillContent);

        modeRadio.SelectedItemChanged += _ =>
        {
            var previewText = previewView.Text?.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(previewText)
                || previewText.StartsWith("(Click", StringComparison.Ordinal)
                || previewText.StartsWith("Generating", StringComparison.Ordinal)
                || previewText.StartsWith("Error:", StringComparison.Ordinal))
                return;

            previewView.Text = SkillEditorVisionModeHelper.ApplyModeToSkillContent(previewText, modeRadio);
            UpdatePreviewLabel(previewView.Text?.ToString());
        };

        var generateBtn = new Button("Generate Changes");
        generateBtn.Clicked += () =>
        {
            var request = inputView.Text?.ToString()?.Trim();
            if (string.IsNullOrEmpty(request))
            {
                MessageBox.ErrorQuery("Error", "Please describe what you want to change.", "OK");
                return;
            }

            previewView.Text = "Generating...";
            UpdatePreviewLabel(currentSkillContent);
            Task.Run(async () =>
            {
                try
                {
                    using var scope = _services.CreateScope();
                    var registry = scope.ServiceProvider.GetRequiredService<ISkillRegistry>();
                    var llm = scope.ServiceProvider.GetRequiredService<ILlmService>();
                    var currentSkill = await registry.GetSkillFileContentsAsync(skillName) ?? "(empty skill)";

                    var systemPrompt =
                        "You are a skill file editor for a document processing system. " +
                        "Skill files MUST follow this EXACT format:\n\n" +
                        "---\n" +
                        "name: skill-name-slug\n" +
                        "description: Single-line description of what this skill processes\n" +
                        "documentTypes:\n" +
                        "  - \"Document Type One\"\n" +
                        "  - \"Document Type Two\"\n" +
                        "---\n\n" +
                        "# Skill Title\n\n" +
                        "All instructions, required fields, optional fields, extraction rules, output format, and examples go here in Markdown.\n\n" +
                        "CRITICAL RULES:\n" +
                        "1. The YAML frontmatter (between the --- markers) must contain ONLY: name, description, documentTypes, and optional version. Nothing else.\n" +
                        "2. Do NOT add any other YAML keys to the frontmatter (no required, optional, extractionRules, outputFormat, examples, organizationHints, etc.).\n" +
                        "3. All extraction rules, field definitions, output format specs, and examples belong in the Markdown body after the closing ---.\n" +
                        "4. If the user wants to control the image structured-vision workflow, add or update a Markdown section named '## File Sentinel Options' in the BODY, not the YAML.\n" +
                        "   Inside it, use '- structured-vision: off', '- structured-vision: prefer', or '- structured-vision: force'.\n" +
                        "   'prefer' means try vision first then fall back to text; 'force' means require the vision workflow; 'off' disables it.\n" +
                        "   Keep any such options in the body only.\n" +
                        "5. 'name' must be a lowercase slug with hyphens (e.g. 'invoice-processor', 'declaration-processor').\n" +
                        "6. 'documentTypes' must be a YAML list of double-quoted strings.\n" +
                        "7. Preserve the existing skill name and document types unless the user explicitly asks to change them.\n" +
                        "8. Respond with ONLY the raw skill file content. No explanations, no markdown code fences, no <think> blocks.";

                    var userPrompt = $"Current skill '{skillName}':\n```\n{currentSkill}\n```\n\nUser request: {request}";
                    var result = await llm.GenerateAsync(systemPrompt, userPrompt, 0.3f);

                    Terminal.Gui.Application.MainLoop?.Invoke(() =>
                    {
                        if (result.IsSuccess)
                        {
                            var updated = result.Value.Trim();
                            // Strip <think>...</think> blocks produced by reasoning models
                            updated = System.Text.RegularExpressions.Regex.Replace(
                                updated, @"<think>[\s\S]*?</think>", "",
                                System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
                            // Strip markdown code fences if the model wrapped the output
                            if (updated.StartsWith("```"))
                            {
                                var fn = updated.IndexOf('\n');
                                var lf = updated.LastIndexOf("```");
                                if (fn >= 0 && lf > fn) updated = updated[(fn + 1)..lf].Trim();
                            }
                            updated = SkillEditorVisionModeHelper.ApplyModeToSkillContent(updated, modeRadio);
                            updated = SkillFileFrontmatterSanitizer.Sanitize(updated);
                            previewView.Text = updated;
                            previewView.ReadOnly = false;
                            UpdatePreviewLabel(updated);
                        }
                        else
                        {
                            previewView.Text = $"Error: {result.Errors.First().Message}";
                            UpdatePreviewLabel(currentSkillContent);
                        }
                    });
                }
                catch (Exception ex)
                {
                    Terminal.Gui.Application.MainLoop?.Invoke(() =>
                    {
                        previewView.Text = $"Error: {ex.Message}";
                        UpdatePreviewLabel(currentSkillContent);
                    });
                }
            });
        };

        var saveBtn = new Button("Save Skill");
        saveBtn.Clicked += () =>
        {
            var content = previewView.Text?.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(content) || content.StartsWith("(Click"))
            {
                MessageBox.ErrorQuery("Error", "Generate changes first.", "OK");
                return;
            }
            SaveSkillContent(skillName, SkillEditorVisionModeHelper.ApplyModeToSkillContent(content, modeRadio));
        };

        var cancelBtn = new Button("Cancel");
        cancelBtn.Clicked += () => Terminal.Gui.Application.RequestStop();

        dialog.Add(helpLabel, modeLabel, modeRadio, modeHelpLabel, inputLabel, inputView, previewLabel, previewView);
        dialog.AddButton(generateBtn);
        dialog.AddButton(saveBtn);
        dialog.AddButton(cancelBtn);
        inputView.SetFocus();
        Terminal.Gui.Application.Run(dialog);
    }

    private void ShowAdvancedSkillEditorFromSettings(string skillName)
    {
        Task.Run(async () =>
        {
            try
            {
                using var scope = _services.CreateScope();
                var registry = scope.ServiceProvider.GetRequiredService<ISkillRegistry>();
                var content = await registry.GetSkillFileContentsAsync(skillName) ?? "(empty skill)";

                Terminal.Gui.Application.MainLoop?.Invoke(() =>
                {
                    var initialMode = SkillInstructionOptionsParser.ParseOptionsFromSkillFile(content).StructuredVisionMode;

                    var dialog = new Dialog($"Edit Skill: {skillName}")
                    {
                        Width = Dim.Fill(4), Height = Dim.Fill(4)
                    };

                    var modeLabel = new Label("Structured vision mode:") { X = 1, Y = 0 };
                    var modeRadio = SkillEditorVisionModeHelper.CreateSelector(initialMode);
                    modeRadio.X = 26;
                    modeRadio.Y = 0;

                    var budgetLabel = new Label(SkillEditorVisionModeHelper.BuildTokenUsageText(content))
                    {
                        X = 1,
                        Y = 2,
                        Width = Dim.Fill(1)
                    };

                    var editor = new TextView
                    {
                        X = 0, Y = 4,
                        Width = Dim.Fill(), Height = Dim.Fill(2),
                        Text = content, WordWrap = false
                    };

                    modeRadio.SelectedItemChanged += _ =>
                    {
                        var currentText = editor.Text?.ToString();
                        if (string.IsNullOrWhiteSpace(currentText))
                            return;

                        editor.Text = SkillEditorVisionModeHelper.ApplyModeToSkillContent(currentText, modeRadio);
                        budgetLabel.Text = SkillEditorVisionModeHelper.BuildTokenUsageText(editor.Text?.ToString());
                    };

                    editor.TextChanged += () =>
                        budgetLabel.Text = SkillEditorVisionModeHelper.BuildTokenUsageText(editor.Text?.ToString());

                    var saveBtn = new Button("Save Skill");
                    saveBtn.Clicked += () =>
                    {
                        var newContent = editor.Text?.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(newContent))
                            SaveSkillContent(skillName, SkillEditorVisionModeHelper.ApplyModeToSkillContent(newContent, modeRadio));
                    };

                    var cancelBtn = new Button("Cancel");
                    cancelBtn.Clicked += () => Terminal.Gui.Application.RequestStop();

                    dialog.Add(modeLabel, modeRadio, budgetLabel, editor);
                    dialog.AddButton(saveBtn);
                    dialog.AddButton(cancelBtn);
                    Terminal.Gui.Application.Run(dialog);
                });
            }
            catch (Exception ex)
            {
                ShowSkillOperationError("load", skillName, ex.Message);
            }
        });
    }

    private bool TryLoadSkillContentForEditor(string skillName, out string content)
    {
        try
        {
            using var scope = _services.CreateScope();
            var registry = scope.ServiceProvider.GetRequiredService<ISkillRegistry>();
            content = registry.GetSkillFileContentsAsync(skillName).GetAwaiter().GetResult() ?? string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            content = string.Empty;
            ShowSkillOperationError("load", skillName, ex.Message);
            return false;
        }
    }

    private void ShowSkillOperationError(string action, string skillName, string message)
    {
        void ShowDialog()
            => MessageBox.ErrorQuery("Error", $"Failed to {action} skill '{skillName}': {message}", "OK");

        if (Terminal.Gui.Application.MainLoop is not null)
        {
            Terminal.Gui.Application.MainLoop.Invoke(ShowDialog);
            return;
        }

        ShowDialog();
    }

    private void SaveSkillContent(string skillName, string content)
    {
        Task.Run(async () =>
        {
            try
            {
                using var scope = _services.CreateScope();
                var registry = scope.ServiceProvider.GetRequiredService<ISkillRegistry>();
                await registry.SaveSkillAsync($"{skillName}.md", SkillFileFrontmatterSanitizer.Sanitize(content));

                Terminal.Gui.Application.MainLoop?.Invoke(() =>
                {
                    MessageBox.Query("Saved", $"Skill '{skillName}' updated successfully.", "OK");
                    Terminal.Gui.Application.RequestStop();
                });
            }
            catch (Exception ex)
            {
                Terminal.Gui.Application.MainLoop?.Invoke(() =>
                    MessageBox.ErrorQuery("Error", $"Failed to save: {ex.Message}", "OK"));
            }
        });
    }
}

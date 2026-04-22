using Terminal.Gui;
using FileSentinel.Application.Configuration;
using FileSentinel.Infrastructure;

namespace FileSentinel.Console.Views;

public class SetupWizard : Window
{
    private string _watchFolder = "";
    private bool _keepFilesInPlace = true;
    private bool _includeSubdirectories;
    private string _processedFolder = "_processed";
    private string _failedFolder = "_failed";
    private string _provider = "Ollama";
    private string _ollamaUrl = "http://localhost:11434";
    private string _textModel = "qwen3:4b-instruct";
    private string _visionModel = "qwen3-vl:2b-instruct";
    private string _embeddingModel = "nomic-embed-text";
    private bool _autoStartOnLaunch = false;

    public SetupWizard(IServiceProvider services)
    {
        _ = services;
        Title = "File Sentinel - Setup Wizard";
        Width = Dim.Fill();
        Height = Dim.Fill();

        ShowStep1();
    }

    private void ShowStep1()
    {
        RemoveAll();

        var header = new Label(
            "Welcome to File Sentinel!\n\n" +
            "Let's configure your file organization system.\n\n" +
            "Step 1/4: Choose a folder to watch for new files.")
        {
            X = Pos.Center(),
            Y = 2,
            Width = 60
        };

        var folderLabel = new Label("Watch Folder:") { X = 5, Y = 9 };
        var folderField = new TextField(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments))
        {
            X = 20,
            Y = 9,
            Width = 50
        };

        var browseBtn = new Button("Browse...") { X = 71, Y = 9 };
        browseBtn.Clicked += () =>
        {
            var dialog = new OpenDialog("Select Watch Folder", "Choose a folder to watch")
            {
                CanChooseDirectories = true,
                CanChooseFiles = false
            };
            Terminal.Gui.Application.Run(dialog);
            if (!dialog.Canceled && dialog.FilePath != null)
                folderField.Text = dialog.FilePath.ToString();
        };

        var nextBtn = new Button("Next >")
        {
            X = Pos.Center(),
            Y = 13
        };
        nextBtn.Clicked += () =>
        {
            _watchFolder = folderField.Text?.ToString() ?? "";
            if (string.IsNullOrEmpty(_watchFolder) || !Directory.Exists(_watchFolder))
            {
                MessageBox.ErrorQuery("Error", "Please select a valid folder.", "OK");
                return;
            }
            ShowStep2();
        };

        Add(header, folderLabel, folderField, browseBtn, nextBtn);
    }

    private void ShowStep2()
    {
        RemoveAll();

        var header = new Label(
            "Step 2/4: Choose file handling behavior\n\n" +
            "Pick whether files stay in place or are moved after processing.")
        {
            X = Pos.Center(),
            Y = 2,
            Width = 68
        };

        var keepInPlaceCheck = new CheckBox("Keep files in place after processing", _keepFilesInPlace)
        {
            X = 5,
            Y = 8
        };

        var subdirsCheck = new CheckBox("Process subfolders too", _includeSubdirectories)
        {
            X = 5,
            Y = 10
        };

        var processedLabel = new Label("Processed folder name:")
        {
            X = 5,
            Y = 13,
            Visible = !_keepFilesInPlace
        };
        var processedField = new TextField(_processedFolder)
        {
            X = 28,
            Y = 13,
            Width = 30,
            Visible = !_keepFilesInPlace
        };

        var failedLabel = new Label("Failed folder name:")
        {
            X = 5,
            Y = 15,
            Visible = !_keepFilesInPlace
        };
        var failedField = new TextField(_failedFolder)
        {
            X = 28,
            Y = 15,
            Width = 30,
            Visible = !_keepFilesInPlace
        };

        var noteLabel = new Label(
            "Watching will stay stopped after setup.\n" +
            "Use Start Watching in Settings when you are ready.")
        {
            X = 5,
            Y = 18,
            Width = 60
        };

        keepInPlaceCheck.Toggled += _ =>
        {
            var movingFiles = !keepInPlaceCheck.Checked;
            processedLabel.Visible = movingFiles;
            processedField.Visible = movingFiles;
            failedLabel.Visible = movingFiles;
            failedField.Visible = movingFiles;
        };

        var backBtn = new Button("< Back") { X = Pos.Center() - 10, Y = Pos.AnchorEnd(3) };
        backBtn.Clicked += () => ShowStep1();

        var nextBtn = new Button("Next >") { X = Pos.Center() + 2, Y = Pos.AnchorEnd(3) };
        nextBtn.Clicked += () =>
        {
            _keepFilesInPlace = keepInPlaceCheck.Checked;
            _includeSubdirectories = subdirsCheck.Checked;
            _processedFolder = processedField.Text?.ToString()?.Trim() ?? "_processed";
            _failedFolder = failedField.Text?.ToString()?.Trim() ?? "_failed";

            if (!_keepFilesInPlace && (string.IsNullOrWhiteSpace(_processedFolder) || string.IsNullOrWhiteSpace(_failedFolder)))
            {
                MessageBox.ErrorQuery("Error", "Processed and failed folder names are required when files are moved.", "OK");
                return;
            }

            ShowStep3();
        };

        Add(header, keepInPlaceCheck, subdirsCheck, processedLabel, processedField,
            failedLabel, failedField, noteLabel, backBtn, nextBtn);
    }

    private void ShowStep3()
    {
        RemoveAll();

        var header = new Label(
            "Step 3/4: Configure LLM Provider\n\n" +
            "File Sentinel uses AI models to understand your files.")
        {
            X = Pos.Center(),
            Y = 2,
            Width = 60
        };

        var y = 7;
        var providerLabel = new Label("Provider:") { X = 5, Y = y };
        var providerRadio = new RadioGroup(new NStack.ustring[] { "Ollama" }) //, "OpenAi"
        {
            X = 20,
            Y = y
        };

        var urlLabel = new Label("Ollama URL:") { X = 5, Y = y + 3 };
        var urlField = new TextField(_ollamaUrl) { X = 20, Y = y + 3, Width = 40 };

        var textLabel = new Label("Text Model:") { X = 5, Y = y + 5 };
        var textField = new TextField(_textModel) { X = 20, Y = y + 5, Width = 30 };

        var visionLabel = new Label("Vision Model:") { X = 5, Y = y + 6 };
        var visionField = new TextField(_visionModel) { X = 20, Y = y + 6, Width = 30 };

        var embLabel = new Label("Embed Model:") { X = 5, Y = y + 7 };
        var embField = new TextField(_embeddingModel) { X = 20, Y = y + 7, Width = 30 };

        var testBtn = new Button("Test Connection") { X = 5, Y = y + 9 };
        var testStatus = new Label("") { X = 25, Y = y + 9, Width = 40 };

        testBtn.Clicked += () =>
        {
            testStatus.Text = "Testing...";
            var testUrl = urlField.Text?.ToString() ?? _ollamaUrl;
            var testModel = textField.Text?.ToString() ?? _textModel;
            Task.Run(async () =>
            {
                try
                {
                    using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                    // Test basic connectivity
                    var tagResponse = await httpClient.GetAsync($"{testUrl.TrimEnd('/')}/api/tags");
                    tagResponse.EnsureSuccessStatusCode();

                    // Test model availability with a simple generate call
                    var payload = System.Text.Json.JsonSerializer.Serialize(new { model = testModel, prompt = "Say hello in one word.", stream = false });
                    var content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
                    var genResponse = await httpClient.PostAsync($"{testUrl.TrimEnd('/')}/api/generate", content);
                    genResponse.EnsureSuccessStatusCode();
                    var result = await genResponse.Content.ReadAsStringAsync();

                    Terminal.Gui.Application.MainLoop.Invoke(() =>
                    {
                        testStatus.Text = "OK: Connected!";
                    });
                }
                catch (Exception ex)
                {
                    Terminal.Gui.Application.MainLoop.Invoke(() =>
                    {
                        testStatus.Text = $"FAIL: {ex.Message}";
                    });
                }
            });
        };

        var backBtn = new Button("< Back") { X = Pos.Center() - 10, Y = Pos.AnchorEnd(3) };
        backBtn.Clicked += () => ShowStep2();

        var nextBtn = new Button("Next >") { X = Pos.Center() + 2, Y = Pos.AnchorEnd(3) };
        nextBtn.Clicked += () =>
        {
            var providers = new[] { "Ollama" };
            _provider = providers[providerRadio.SelectedItem];
            _ollamaUrl = urlField.Text?.ToString() ?? _ollamaUrl;
            _textModel = textField.Text?.ToString() ?? _textModel;
            _visionModel = visionField.Text?.ToString() ?? _visionModel;
            _embeddingModel = embField.Text?.ToString() ?? _embeddingModel;
            ShowStep4();
        };

        Add(header, providerLabel, providerRadio, urlLabel, urlField,
            textLabel, textField, visionLabel, visionField, embLabel, embField,
            testBtn, testStatus, backBtn, nextBtn);
    }

    private void ShowStep4()
    {
        RemoveAll();

        var processedSummary = _keepFilesInPlace
            ? "Files stay where they are"
            : Path.Combine(_watchFolder, _processedFolder);
        var failedSummary = _keepFilesInPlace
            ? "Files stay where they are"
            : Path.Combine(_watchFolder, _failedFolder);

        var watchingLine = _autoStartOnLaunch ? "Automatic on launch" : "Manual start required";

        var header = new Label(
            "Step 4/4: Review & Finish\n\n" +
            "Here's your configuration:")
        {
            X = Pos.Center(),
            Y = 2,
            Width = 60
        };

        var summary = new Label(
            $"Watch Folder:    {_watchFolder}\n" +
            $"Keep In Place:   {_keepFilesInPlace}\n" +
            $"Subfolders:      {_includeSubdirectories}\n" +
            $"LLM Provider:    {_provider}\n" +
            $"Ollama URL:      {_ollamaUrl}\n" +
            $"Text Model:      {_textModel}\n" +
            $"Vision Model:    {_visionModel}\n" +
            $"Embedding Model: {_embeddingModel}\n" +
            $"Database:        ./data/filesentinel.db\n" +
            $"Vector DB:       ./data/vectors.db\n" +
            $"Processed To:    {processedSummary}\n" +
            $"Failed To:       {failedSummary}\n" +
            $"Watching:        {watchingLine}")
        {
            X = 5,
            Y = 6,
            Width = Dim.Fill(5),
            Height = 13
        };

        var autoStartCheck = new CheckBox("Start watching automatically on launch", _autoStartOnLaunch)
        {
            X = 5,
            Y = 20
        };

        autoStartCheck.Toggled += _ =>
        {
            _autoStartOnLaunch = autoStartCheck.Checked;
            var watching = _autoStartOnLaunch ? "Automatic on launch" : "Manual start required";
            summary.Text =
                $"Watch Folder:    {_watchFolder}\n" +
                $"Keep In Place:   {_keepFilesInPlace}\n" +
                $"Subfolders:      {_includeSubdirectories}\n" +
                $"LLM Provider:    {_provider}\n" +
                $"Ollama URL:      {_ollamaUrl}\n" +
                $"Text Model:      {_textModel}\n" +
                $"Vision Model:    {_visionModel}\n" +
                $"Embedding Model: {_embeddingModel}\n" +
                $"Database:        ./data/filesentinel.db\n" +
                $"Vector DB:       ./data/vectors.db\n" +
                $"Processed To:    {processedSummary}\n" +
                $"Failed To:       {failedSummary}\n" +
                $"Watching:        {watching}";
        };

        var backBtn = new Button("< Back") { X = Pos.Center() - 15, Y = Pos.AnchorEnd(3) };
        backBtn.Clicked += () => ShowStep3();

        var finishBtn = new Button("Finish Setup") { X = Pos.Center(), Y = Pos.AnchorEnd(3) };
        finishBtn.Clicked += () =>
        {
            SaveConfiguration();
            Terminal.Gui.Application.RequestStop();
        };

        Add(header, summary, autoStartCheck, backBtn, finishBtn);
    }

    private void SaveConfiguration()
    {
        AppSettingsFile.WriteSections(
            (LlmOptions.Section, new
            {
                Provider = _provider,
                OllamaUrl = _ollamaUrl,
                TextModel = _textModel,
                VisionModel = _visionModel,
                EmbeddingModel = _embeddingModel,
                UseSeparateModels = true
            }),
            (WatcherOptions.Section, new
            {
                SourceFolder = _watchFolder,
                ProcessedFolder = _processedFolder,
                FailedFolder = _failedFolder,
                IgnorePatterns = new[] { ".*", "Thumbs.db", "desktop.ini" },
                DebounceMilliseconds = 2000,
                IncludeSubdirectories = _includeSubdirectories,
                ExcludeFolders = new[] { "_processed", "_failed" },
                AllowedExtensions = Array.Empty<string>(),
                KeepFilesInPlace = _keepFilesInPlace
                , AutoStartOnLaunch = _autoStartOnLaunch
            }),
            (StorageOptions.Section, new
            {
                DatabasePath = "./data/filesentinel.db",
                VectorDatabasePath = "./data/vectors.db"
            }),
            (ProcessingOptions.Section, new
            {
                MaxConcurrentFiles = 1,
                SkillsDirectory = "./skills",
                MaxRetryCount = 3,
                PollIntervalSeconds = 5,
                MinClassificationConfidence = 0.6,
                EnableHotReload = true
            }),
            (RagOptions.Section, new
            {
                MaxRetrievedDocuments = 10,
                MinSimilarityScore = 0.3
            }),
            (ServiceOptions.Section, new
            {
                PauseOnHighLoad = true
            }));
    }
}

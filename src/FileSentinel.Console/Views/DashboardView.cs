using Terminal.Gui;
using Microsoft.Extensions.DependencyInjection;
using FileSentinel.Application.Interfaces;
using FileSentinel.Application.Queries;
using FileSentinel.Application.Processing;
using FileSentinel.Domain;
using FileSentinel.Infrastructure.Processing;
using FileSentinel.Infrastructure.Skills;

namespace FileSentinel.Console.Views;

public class DashboardView : View, IRefreshable, IDisposable
{
    private readonly IServiceProvider _services;
    private readonly Label _statsLabel;
    private readonly ListView _recentList;
    private readonly Label _watcherStatusLabel;
    private readonly Label _processingLabel;
    private readonly Label _activityLabel;
    private readonly FileWatcherService? _watcher;
    private bool _disposed;
    private int _spinnerFrame;
    private static readonly string[] SpinnerFrames = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];
    private string _currentProcessingFile = "";
    private string _currentStep = "";

    public DashboardView(IServiceProvider services)
    {
        _services = services;
        Width = Dim.Fill();
        Height = Dim.Fill();

        var header = new Label("=== File Sentinel Dashboard ===")
        {
            X = Pos.Center(),
            Y = 0
        };

        // Stats frame
        var statsFrame = new FrameView("Statistics")
        {
            X = 0,
            Y = 2,
            Width = Dim.Percent(50),
            Height = 10
        };

        _statsLabel = new Label("Loading...")
        {
            X = 1,
            Y = 0,
            Width = Dim.Fill(1),
            Height = Dim.Fill()
        };
        statsFrame.Add(_statsLabel);

        // Watcher status + processing activity
        var watcherFrame = new FrameView("Watcher Status")
        {
            X = Pos.Percent(50),
            Y = 2,
            Width = Dim.Fill(),
            Height = 10
        };

        _watcherStatusLabel = new Label("Checking...")
        {
            X = 1,
            Y = 0,
            Width = Dim.Fill(1),
            Height = 3
        };

        _processingLabel = new Label("")
        {
            X = 1,
            Y = 3,
            Width = Dim.Fill(1),
            Height = 2,
            ColorScheme = Colors.Error
        };

        _activityLabel = new Label("")
        {
            X = 1,
            Y = 5,
            Width = Dim.Fill(1),
            Height = 2
        };

        watcherFrame.Add(_watcherStatusLabel, _processingLabel, _activityLabel);

        // Recent files
        var recentFrame = new FrameView("Recent Files (Enter to view)")
        {
            X = 0,
            Y = 12,
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };

        _recentList = new ListView
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };

        _recentList.OpenSelectedItem += OnFileSelected;
        recentFrame.Add(_recentList);

        Add(header, statsFrame, watcherFrame, recentFrame);

        // Subscribe to watcher events for real-time updates
        _watcher = _services.GetService<FileWatcherService>();
        if (_watcher is not null)
        {
            _watcher.OnFileDetected += OnFileDetected;
            _watcher.OnFileProcessed += OnFileProcessedHandler;
            _watcher.OnProcessingStateChanged += OnProcessingStateChanged;
        }

        Refresh();
    }

    private void OnFileDetected(string filePath)
    {
        Terminal.Gui.Application.MainLoop?.Invoke(() =>
        {
            _activityLabel.Text = $"New file: {Path.GetFileName(filePath)}";
        });
    }

    private void OnFileProcessedHandler(string filePath, bool success, string? error)
    {
        _currentProcessingFile = "";
        _currentStep = "";

        Terminal.Gui.Application.MainLoop?.Invoke(() =>
        {
            if (success)
                _processingLabel.Text = $"Done: {Path.GetFileName(filePath)}";
            else
                _processingLabel.Text = $"FAIL: {Path.GetFileName(filePath)} - {error}";

            _activityLabel.Text = "";

            // Auto-refresh stats and recent files list
            Refresh();
        });
    }

    private void OnProcessingStateChanged(FileProcessingState state)
    {
        _currentProcessingFile = Path.GetFileName(state.FilePath);
        _currentStep = state.Status.ToString();
        _spinnerFrame = (_spinnerFrame + 1) % SpinnerFrames.Length;

        Terminal.Gui.Application.MainLoop?.Invoke(() =>
        {
            var spinner = SpinnerFrames[_spinnerFrame];
            _processingLabel.Text = $"{spinner} Processing: {_currentProcessingFile}";
            _activityLabel.Text = $"  Step: {FormatStatus(state.Status)}";

            if (_watcher is not null)
            {
                _watcherStatusLabel.Text = _watcher.IsWatching
                    ? $"[*] Watching: {_watcher.CurrentWatchFolder}\nQueued: {_watcher.QueuedCount}"
                    : "[ ] Not watching";
            }
        });
    }

    private static string FormatStatus(FileSentinel.Domain.ProcessingStatus status) => status switch
    {
        Domain.ProcessingStatus.Detecting => "Detecting file type...",
        Domain.ProcessingStatus.TypeIdentified => "File type identified",
        Domain.ProcessingStatus.Extracting => "Extracting content...",
        Domain.ProcessingStatus.ContentExtracted => "Content extracted",
        Domain.ProcessingStatus.Classifying => "Classifying document...",
        Domain.ProcessingStatus.Classified => "Document classified",
        Domain.ProcessingStatus.ExtractingStructured => "Extracting structured data...",
        Domain.ProcessingStatus.StructuredExtracted => "Structured data ready",
        Domain.ProcessingStatus.Storing => "Saving to database...",
        Domain.ProcessingStatus.Completed => "Complete!",
        Domain.ProcessingStatus.Failed => "Failed",
        _ => status.ToString()
    };

    public void Refresh()
    {
        Task.Run(async () =>
        {
            try
            {
                using var scope = _services.CreateScope();
                var repo = scope.ServiceProvider.GetRequiredService<IProcessedFileRepository>();
                var stats = await repo.GetStatsAsync();

                Terminal.Gui.Application.MainLoop?.Invoke(() =>
                {
                    _statsLabel.Text =
                        $"Total Processed:  {stats.TotalProcessed}\n" +
                        $"Processed Today:  {stats.ProcessedToday}\n" +
                        $"Failed:           {stats.Failed}\n" +
                        $"In Queue:         {stats.InQueue}\n\n" +
                        $"Top Types: {string.Join(", ", stats.ByDocumentType.Select(kv => $"{kv.Key}:{kv.Value}"))}";
                });

                var recent = await repo.GetRecentAsync(20);
                Terminal.Gui.Application.MainLoop?.Invoke(() =>
                {
                    var items = recent.Select(f =>
                    {
                        var status = f.Status == Domain.ProcessingStatus.Completed ? "OK" : "!!";
                        var tags = string.Join(",", f.Tags.Select(t => t.Name).Take(3));
                        return $"[{status}] {f.DetectedAt:MM/dd HH:mm} | {f.DocumentType,-12} | {f.OriginalFileName} [{tags}]";
                    }).ToList();

                    if (items.Count == 0)
                        items.Add("No files processed yet. Drop files in the watch folder to start.");

                    _recentList.SetSource(items);
                });

                if (_watcher is not null)
                {
                    Terminal.Gui.Application.MainLoop?.Invoke(() =>
                    {
                        _watcherStatusLabel.Text = _watcher.IsWatching
                            ? $"[*] Watching: {_watcher.CurrentWatchFolder}\nQueued: {_watcher.QueuedCount}"
                            : "[ ] Not watching";
                    });
                }
            }
            catch (Exception ex)
            {
                Terminal.Gui.Application.MainLoop?.Invoke(() =>
                {
                    _statsLabel.Text = $"Error: {ex.Message}";
                });
            }
        });
    }

    private void OnFileSelected(ListViewItemEventArgs e)
    {
        Task.Run(async () =>
        {
            using var scope = _services.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IProcessedFileRepository>();
            var recent = await repo.GetRecentAsync(20);

            if (e.Item < recent.Count)
            {
                var file = recent[e.Item];
                Terminal.Gui.Application.MainLoop?.Invoke(() =>
                {
                    ShowFileDetail(file);
                });
            }
        });
    }

    private void ShowFileDetail(ProcessedFile file)
    {
        var detailView = new FileDetailView(_services, file);
        detailView.Show();
    }

    private void ReprocessFile(ProcessedFile file)
    {
        var sourcePath = file.StoredFilePath ?? file.OriginalFilePath;
        if (!File.Exists(sourcePath))
        {
            MessageBox.ErrorQuery("Error", $"File not found at:\n{sourcePath}\n\nThe original file may have been moved.", "OK");
            return;
        }

        var confirm = MessageBox.Query("Confirm Reprocess",
            $"Reprocess {file.OriginalFileName}?\n\nThis will delete the previous analysis and reprocess the file from scratch.",
            "Reprocess", "Cancel");

        if (confirm != 0) return;

        var watcher = _services.GetService<FileWatcherService>();
        if (watcher is null)
        {
            MessageBox.ErrorQuery("Error", "File watcher service not available.", "OK");
            return;
        }

        var preferredDocumentType = ReprocessDocumentTypeHelper.GetPreferredDocumentType(_services, file);
        watcher.EnqueueForReprocessing(sourcePath, preferredDocumentType);

        var queuedMessage = $"File queued for reprocessing:\n{file.OriginalFileName}";
        if (!string.IsNullOrWhiteSpace(preferredDocumentType))
            queuedMessage += $"\n\nReprocess will reuse the existing skill mapping for: {preferredDocumentType}";

        MessageBox.Query("Queued", queuedMessage, "OK");
    }

    private void ShowCorrectionDialog(ProcessedFile file)
    {
        var types = WellKnownDocumentTypes.All.ToList();

        var currentIndex = types.FindIndex(t => string.Equals(t, file.DocumentType, StringComparison.OrdinalIgnoreCase));
        if (currentIndex < 0) currentIndex = 0;

        var dialog = new Dialog("Correct Classification", 60, 16);

        var label = new Label($"Current: {file.DocumentType}  →  Select or enter correct type:")
        {
            X = 1, Y = 0
        };

        var typeList = new ListView(types)
        {
            X = 1, Y = 1,
            Width = Dim.Fill(1),
            Height = 6,
            SelectedItem = currentIndex
        };

        var customLabel = new Label("Or custom type:") { X = 1, Y = 8 };
        var customField = new TextField("") { X = 18, Y = 8, Width = 30 };

        var okBtn = new Button("Save");
        okBtn.Clicked += () =>
        {
            var customText = customField.Text?.ToString()?.Trim();
            string newType;

            if (!string.IsNullOrEmpty(customText))
            {
                // Custom type takes priority
                newType = customText;
            }
            else if (typeList.SelectedItem >= 0 && typeList.SelectedItem < types.Count)
            {
                newType = types[typeList.SelectedItem];
            }
            else return;

            if (!string.Equals(newType, file.DocumentType, StringComparison.OrdinalIgnoreCase))
            {
                Task.Run(async () =>
                {
                    using var scope = _services.CreateScope();
                    var repo = scope.ServiceProvider.GetRequiredService<IProcessedFileRepository>();
                    var skillRegistry = scope.ServiceProvider.GetService<ISkillRegistry>();
                    var canonicalType = SkillDocumentTypeResolver.ResolveCanonicalDocumentType(skillRegistry, newType) ?? newType;
                    await repo.CorrectClassificationAsync(file.Id, canonicalType,
                        $"User corrected from {file.DocumentType} to {canonicalType}");

                    Terminal.Gui.Application.MainLoop?.Invoke(() =>
                    {
                        MessageBox.Query("Correction Saved",
                            $"Classification updated:\n{file.DocumentType} → {canonicalType}\n\nSkill learning will use this correction.", "OK");
                        Refresh();
                    });
                });
            }
            Terminal.Gui.Application.RequestStop();
        };

        var cancelBtn = new Button("Cancel");
        cancelBtn.Clicked += () => Terminal.Gui.Application.RequestStop();

        dialog.Add(label, typeList, customLabel, customField);
        dialog.AddButton(okBtn);
        dialog.AddButton(cancelBtn);
        Terminal.Gui.Application.Run(dialog);
    }

    public new void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_watcher is not null)
        {
            _watcher.OnFileDetected -= OnFileDetected;
            _watcher.OnFileProcessed -= OnFileProcessedHandler;
            _watcher.OnProcessingStateChanged -= OnProcessingStateChanged;
        }
    }
}

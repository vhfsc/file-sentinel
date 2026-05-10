using Terminal.Gui;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using FileSentinel.Application.Queries;
using FileSentinel.Application.Interfaces;
using FileSentinel.Domain;
using FileSentinel.Infrastructure.Skills;
using FileSentinel.Infrastructure.Processing;

namespace FileSentinel.Console.Views;

public class FileBrowserView : View, IRefreshable
{
    private readonly IServiceProvider _services;
    private readonly ListView _fileList;
    private readonly TextField _searchField;
    private readonly Label _countLabel;
    private IReadOnlyList<ProcessedFile> _currentFiles = [];

    public FileBrowserView(IServiceProvider services)
    {
        _services = services;
        Width = Dim.Fill();
        Height = Dim.Fill();

        // Search bar
        var searchLabel = new Label("Search: ")
        {
            X = 0,
            Y = 0
        };

        _searchField = new TextField("")
        {
            X = 8,
            Y = 0,
            Width = Dim.Percent(50)
        };
        _searchField.KeyPress += (e) =>
        {
            if (e.KeyEvent.Key == Key.Enter)
            {
                PerformSearch();
                e.Handled = true;
            }
        };

        var searchBtn = new Button("Go")
        {
            X = Pos.Percent(52),
            Y = 0
        };
        searchBtn.Clicked += () => PerformSearch();

        _countLabel = new Label("")
        {
            X = Pos.Percent(60),
            Y = 0
        };

        var exportBtn = new Button("Export")
        {
            X = Pos.Percent(70),
            Y = 0
        };
        exportBtn.Clicked += ShowExportDialog;

        var createSkillBtn = new Button("Create Skill")
        {
            X = Pos.Percent(80),
            Y = 0
        };
        createSkillBtn.Clicked += ShowCreateSkillDialog;

        // File list
        var listFrame = new FrameView("Processed Files (Enter to view details)")
        {
            X = 0,
            Y = 1,
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };

        _fileList = new ListView
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };
        _fileList.OpenSelectedItem += OnFileSelected;
        listFrame.Add(_fileList);

        Add(searchLabel, _searchField, searchBtn, _countLabel, exportBtn, createSkillBtn, listFrame);
        Refresh();
    }

    public void Refresh() => LoadFiles(null);

    private void PerformSearch()
    {
        var query = _searchField.Text?.ToString()?.Trim();
        LoadFiles(query);
    }

    private void LoadFiles(string? searchQuery)
    {
        Task.Run(async () =>
        {
            using var scope = _services.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IProcessedFileRepository>();

            var files = string.IsNullOrEmpty(searchQuery)
                ? await repo.GetRecentAsync(100)
                : await repo.SearchAsync(searchQuery);

            Terminal.Gui.Application.MainLoop.Invoke(() =>
            {
                _currentFiles = files;
                var items = files.Select(f =>
                {
                    var dupFlag = f.IsDuplicate ? " [DUP]" : "";
                    var reviewFlag = f.NeedsReview ? " [!]" : "";
                    return $"{f.Status,-10} | {f.DocumentType,-10} | {f.OriginalFileName,-40} | {f.Tags.Count} tags | {f.FileSizeBytes / 1024.0:F0}KB{dupFlag}{reviewFlag}";
                }).ToList();

                _fileList.SetSource(items);
                _countLabel.Text = $" {files.Count} files";
            });
        });
    }

    private void OnFileSelected(ListViewItemEventArgs e)
    {
        if (e.Item >= _currentFiles.Count) return;
        var file = _currentFiles[e.Item];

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
            $"Reprocess {file.OriginalFileName}?\n\nThis will delete the previous analysis and reprocess from scratch.",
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
        Refresh();
    }

    private void ShowCorrectionDialog(ProcessedFile file)
    {
        var types = WellKnownDocumentTypes.All.ToList();
        var currentIndex = types.FindIndex(t => string.Equals(t, file.DocumentType, StringComparison.OrdinalIgnoreCase));
        if (currentIndex < 0) currentIndex = 0;

        var dialog = new Dialog("Correct Classification", 60, 16);
        var label = new Label($"Current: {file.DocumentType}  →  Select or enter correct type:") { X = 1, Y = 0 };
        var typeList = new ListView(types) { X = 1, Y = 1, Width = Dim.Fill(1), Height = 6, SelectedItem = currentIndex };

        var customLabel = new Label("Or custom type:") { X = 1, Y = 8 };
        var customField = new TextField("") { X = 18, Y = 8, Width = 30 };

        var okBtn = new Button("Save");
        okBtn.Clicked += () =>
        {
            var customText = customField.Text?.ToString()?.Trim();
            string newType;

            if (!string.IsNullOrEmpty(customText))
                newType = customText;
            else if (typeList.SelectedItem >= 0 && typeList.SelectedItem < types.Count)
                newType = types[typeList.SelectedItem];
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
                    Terminal.Gui.Application.MainLoop.Invoke(() =>
                    {
                        MessageBox.Query("Saved", $"{file.DocumentType} → {canonicalType}", "OK");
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

    private void ShowExportDialog()
    {
        if (_currentFiles.Count == 0)
        {
            MessageBox.ErrorQuery("Export", "No files to export. Load files first.", "OK");
            return;
        }

        var choice = MessageBox.Query("Export Files", $"Export {_currentFiles.Count} file(s) as:", "JSON", "CSV", "Cancel");
        if (choice == 2 || choice == -1) return;

        var save = new SaveDialog("Export", "Choose export location")
        {
            AllowedFileTypes = choice == 0
                ? new[] { ".json" }
                : new[] { ".csv" }
        };
        Terminal.Gui.Application.Run(save);

        var path = save.FilePath?.ToString();
        if (string.IsNullOrEmpty(path)) return;

        // Ensure extension
        if (choice == 0 && !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            path += ".json";
        else if (choice == 1 && !path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            path += ".csv";

        try
        {
            if (choice == 0)
                ExportJson(path);
            else
                ExportCsv(path);

            MessageBox.Query("Exported", $"Exported {_currentFiles.Count} file(s) to:\n{path}", "OK");
        }
        catch (Exception ex)
        {
            MessageBox.ErrorQuery("Export Error", ex.Message, "OK");
        }
    }

    private void ExportJson(string path)
    {
        var data = _currentFiles.Select(f => new
        {
            f.OriginalFileName,
            f.DocumentType,
            f.Summary,
            f.StructuredDataJson,
            f.ConfidenceDataJson,
            Tags = f.Tags.Select(t => t.Name).ToList(),
            f.ProcessedAt,
            f.FileSizeBytes,
            f.FileCategory
        });

        var json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }

    private void ExportCsv(string path)
    {
        using var writer = new StreamWriter(path);
        writer.WriteLine("FileName,DocumentType,Summary,Tags,ProcessedAt,SizeKB,Category");

        foreach (var f in _currentFiles)
        {
            var tags = string.Join("; ", f.Tags.Select(t => t.Name));
            var summary = EscapeCsv(f.Summary);
            writer.WriteLine($"{EscapeCsv(f.OriginalFileName)},{EscapeCsv(f.DocumentType)},{summary},{EscapeCsv(tags)},{f.ProcessedAt:yyyy-MM-dd HH:mm},{f.FileSizeBytes / 1024.0:F0},{f.FileCategory}");
        }
    }

    private static string EscapeCsv(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n'))
            return $"\"{value.Replace("\"", "\"\"")}\"";
        return value;
    }

    private void ShowCreateSkillDialog()
    {
        if (_currentFiles.Count == 0)
        {
            MessageBox.ErrorQuery("Create Skill", "No files loaded. Search for files of the same type first.", "OK");
            return;
        }

        // Get distinct document types from current files
        var types = _currentFiles.Select(f => f.DocumentType).Distinct().ToList();

        var dialog = new Dialog("Create Skill from Examples", 70, 14);
        var infoLabel = new Label($"Generate a processing skill from {_currentFiles.Count} loaded file(s).\nFiles should be of the same document type for best results.")
        {
            X = 1, Y = 0
        };

        var typeLabel = new Label("Document type:") { X = 1, Y = 3 };
        var typeField = new TextField(types.Count == 1 ? types[0] : "")
        {
            X = 17, Y = 3, Width = 40
        };

        var countLabel = new Label($"Using top {Math.Min(_currentFiles.Count, 5)} examples")
        {
            X = 1, Y = 5
        };

        var statusLabel = new Label("") { X = 1, Y = 7, Width = Dim.Fill(2) };

        var generateBtn = new Button("Generate");
        generateBtn.Clicked += () =>
        {
            var docType = typeField.Text?.ToString()?.Trim();
            if (string.IsNullOrEmpty(docType))
            {
                MessageBox.ErrorQuery("Error", "Enter a document type name.", "OK");
                return;
            }

            statusLabel.Text = "Generating skill with AI... please wait.";
            statusLabel.SetNeedsDisplay();

            Task.Run(async () =>
            {
                try
                {
                    using var scope = _services.CreateScope();
                    var learningService = scope.ServiceProvider.GetRequiredService<ILearningService>();
                    var skillRegistry = _services.GetRequiredService<ISkillRegistry>();

                    var examples = _currentFiles.Take(5).ToList();
                    var content = await learningService.GenerateSkillFromExamplesAsync(examples, docType);

                    Terminal.Gui.Application.MainLoop.Invoke(() =>
                    {
                        // Show preview dialog for user to review
                        ShowSkillPreview(docType, content, skillRegistry);
                        Terminal.Gui.Application.RequestStop();
                    });
                }
                catch (Exception ex)
                {
                    Terminal.Gui.Application.MainLoop.Invoke(() =>
                    {
                        statusLabel.Text = $"Error: {ex.Message}";
                    });
                }
            });
        };

        var cancelBtn = new Button("Cancel");
        cancelBtn.Clicked += () => Terminal.Gui.Application.RequestStop();

        dialog.Add(infoLabel, typeLabel, typeField, countLabel, statusLabel);
        dialog.AddButton(generateBtn);
        dialog.AddButton(cancelBtn);
        Terminal.Gui.Application.Run(dialog);
    }

    private void ShowSkillPreview(string docType, string content, ISkillRegistry skillRegistry)
    {
        var previewDialog = new Dialog("Review Generated Skill", 80, 30);
        var editor = new TextView
        {
            X = 0, Y = 0,
            Width = Dim.Fill(), Height = Dim.Fill(2),
            Text = content,
            ReadOnly = false,
            WordWrap = true
        };

        var saveBtn = new Button("Save Skill");
        saveBtn.Clicked += () =>
        {
            var finalContent = SkillFileFrontmatterSanitizer.Sanitize(editor.Text?.ToString() ?? content);
            var fileName = $"{docType.ToLowerInvariant().Replace(" ", "-")}-processor.md";

            Task.Run(async () =>
            {
                try
                {
                    await skillRegistry.SaveSkillAsync(fileName, finalContent);
                    Terminal.Gui.Application.MainLoop.Invoke(() =>
                    {
                        MessageBox.Query("Saved", $"Skill saved as {fileName}\nIt will be used for future {docType} documents.", "OK");
                        Terminal.Gui.Application.RequestStop();
                    });
                }
                catch (Exception ex)
                {
                    Terminal.Gui.Application.MainLoop.Invoke(() =>
                    {
                        MessageBox.ErrorQuery("Error", $"Failed to save skill '{fileName}': {ex.Message}", "OK");
                    });
                }
            });
        };

        var discardBtn = new Button("Discard");
        discardBtn.Clicked += () => Terminal.Gui.Application.RequestStop();

        previewDialog.Add(editor);
        previewDialog.AddButton(saveBtn);
        previewDialog.AddButton(discardBtn);
        Terminal.Gui.Application.Run(previewDialog);
    }
}

using Terminal.Gui;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using FluentResults;
using FileSentinel.Application.Interfaces;
using FileSentinel.Application.Queries;
using FileSentinel.Domain;
using FileSentinel.Infrastructure.Processing;
using FileSentinel.Infrastructure.Skills;
using App = Terminal.Gui.Application;

namespace FileSentinel.Console.Views;

/// <summary>
/// Full-screen file detail dialog that replaces the popup MessageBox.
/// Shows summary, structured data, full extraction, editable tags/type,
/// and triggers learning on changes.
/// </summary>
public class FileDetailView
{
    private readonly IServiceProvider _services;
    private readonly ProcessedFile _file;
    private readonly ILogger<FileDetailView> _logger;
    private readonly SemaphoreSlim _saveLock = new(1, 1);

    public FileDetailView(IServiceProvider services, ProcessedFile file)
    {
        _services = services;
        _file = file;
        _logger = services.GetRequiredService<ILogger<FileDetailView>>();
    }

    public async void Show()
    {
        var dialog = new Dialog("File Details — " + _file.OriginalFileName)
        {
            Width = Dim.Fill(2),
            Height = Dim.Fill(2)
        };

        // --- Left panel: metadata + editable fields ---
        var metaFrame = new FrameView("Metadata")
        {
            X = 0, Y = 0,
            Width = Dim.Percent(40),
            Height = Dim.Fill(3)
        };

        var metaY = 0;
        metaFrame.Add(new Label($"File: {_file.OriginalFileName}") { X = 1, Y = metaY++ });
        metaFrame.Add(new Label($"Category: {_file.FileCategory}") { X = 1, Y = metaY++ });
        metaFrame.Add(new Label($"Size: {_file.FileSizeBytes / 1024.0:F1} KB") { X = 1, Y = metaY++ });
        metaFrame.Add(new Label($"Confidence: {_file.ClassificationConfidence:P0}") { X = 1, Y = metaY++ });

        if (_file.NeedsReview || _file.ClassificationConfidence < 0.5)
            metaFrame.Add(new Label($"⚠ Low confidence — human review recommended") { X = 1, Y = metaY++ });

        if (!string.Equals(_file.DetectedDocumentType, WellKnownDocumentTypes.Unknown, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(_file.DetectedDocumentType, _file.DocumentType, StringComparison.OrdinalIgnoreCase))
            metaFrame.Add(new Label($"AI detected: {_file.DetectedDocumentType}") { X = 1, Y = metaY++ });

        metaFrame.Add(new Label($"Status: {_file.Status}") { X = 1, Y = metaY++ });
        metaFrame.Add(new Label($"Detected: {_file.DetectedAt:g}") { X = 1, Y = metaY++ });
        metaFrame.Add(new Label($"Processed: {_file.ProcessedAt:g}") { X = 1, Y = metaY++ });
        metaFrame.Add(new Label($"Duration: {_file.ProcessingDuration}") { X = 1, Y = metaY++ });
        metaFrame.Add(new Label($"Stored: {_file.StoredFilePath ?? "(not moved)"}") { X = 1, Y = metaY++ });
        metaY++;

        // Editable Document Type
        metaFrame.Add(new Label("Document Type:") { X = 1, Y = metaY });
        var typeField = new TextField(_file.DocumentType)
        {
            X = 16, Y = metaY++,
            Width = Dim.Fill(1)
        };
        metaFrame.Add(typeField);
        metaY++;

        // Editable Tags
        metaFrame.Add(new Label("Tags (comma-separated):") { X = 1, Y = metaY++ });
        var currentTags = _file.Tags.Count > 0
            ? string.Join(", ", _file.Tags.Select(t => t.Name))
            : "";
        var tagsField = new TextView
        {
            X = 1, Y = metaY,
            Width = Dim.Fill(1),
            Height = 3,
            Text = currentTags
        };
        metaFrame.Add(tagsField);
        metaY += 4;

        // Pressing Enter in the single-line Document Type field should move focus to Tags,
        // not bubble up to the dialog where it could jump to the Summary panel.
        typeField.KeyDown += (args) =>
        {
            if (args.KeyEvent.Key == Key.Enter)
            {
                tagsField.SetFocus();
                args.Handled = true;
            }
        };

        // Add tag button
        var addTagBtn = new Button("+ Add Tag")
        {
            X = 1, Y = metaY
        };
        addTagBtn.Clicked += () =>
        {
            var tagDialog = new Dialog("Add Tag", 50, 8);
            var tagInput = new TextField("") { X = 1, Y = 1, Width = Dim.Fill(1) };
            tagDialog.Add(new Label("New tag:") { X = 1, Y = 0 });
            tagDialog.Add(tagInput);
            var okBtn = new Button("Add");
            okBtn.Clicked += () =>
            {
                var newTag = tagInput.Text?.ToString()?.Trim();
                if (!string.IsNullOrEmpty(newTag))
                {
                    var existingTags = tagsField.Text?.ToString()?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(existingTags))
                        tagsField.Text = existingTags + ", " + newTag;
                    else
                        tagsField.Text = newTag;
                }
                App.RequestStop();
            };
            var cancelBtn = new Button("Cancel");
            cancelBtn.Clicked += () => App.RequestStop();
            tagDialog.AddButton(okBtn);
            tagDialog.AddButton(cancelBtn);
            App.Run(tagDialog);
        };
        metaFrame.Add(addTagBtn);

        // --- Right panel: content tabs ---
        var contentFrame = new FrameView("Content")
        {
            X = Pos.Right(metaFrame),
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(3)
        };

        var contentTabs = new TabView
        {
            X = 0, Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };

        // Summary tab
        var summaryView = new TextView
        {
            X = 0, Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            Text = _file.Summary ?? "(No summary available)",
            ReadOnly = false,
            WordWrap = true
        };
        contentTabs.AddTab(new TabView.Tab("Summary", summaryView), true);

        // Structured Data tab
        var jsonText = _file.StructuredDataJson;
        if (!string.IsNullOrEmpty(jsonText) && jsonText != "{}")
        {
            try
            {
                // Pretty-print the JSON
                var doc = System.Text.Json.JsonDocument.Parse(jsonText);
                jsonText = System.Text.Json.JsonSerializer.Serialize(doc.RootElement,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            }
            catch { /* keep as-is */ }
        }
        else
        {
            jsonText = "(No structured data extracted)";
        }

        var jsonView = new TextView
        {
            X = 0, Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            Text = jsonText,
            ReadOnly = false,
            WordWrap = false
        };
        contentTabs.AddTab(new TabView.Tab("JSON Data", jsonView), false);

        // Full Extraction tab
        var extractionText = !string.IsNullOrWhiteSpace(_file.FullExtraction)
            ? _file.FullExtraction
            : "(No extracted text available. Reprocess the file to generate extraction.)";
        var extractionView = new TextView
        {
            X = 0, Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            Text = extractionText,
            ReadOnly = true,
            WordWrap = true
        };
        contentTabs.AddTab(new TabView.Tab("Extraction", extractionView), false);

        // Related Documents tab
        var relatedText = "(No related documents found)";
        if (!string.IsNullOrEmpty(_file.RelatedDocumentsJson) && _file.RelatedDocumentsJson != "[]")
        {
            try
            {
                var doc = System.Text.Json.JsonDocument.Parse(_file.RelatedDocumentsJson);
                relatedText = System.Text.Json.JsonSerializer.Serialize(doc.RootElement,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            }
            catch { relatedText = _file.RelatedDocumentsJson; }
        }
        if (_file.IsDuplicate)
        {
            relatedText = $"⚠ DUPLICATE — {_file.DuplicateSimilarity:P1} similar to {_file.DuplicateOfId}\n\n{relatedText}";
        }
        var relatedView = new TextView
        {
            X = 0, Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            Text = relatedText,
            ReadOnly = true,
            WordWrap = true
        };
        contentTabs.AddTab(new TabView.Tab("Related", relatedView), false);

        contentFrame.Add(contentTabs);

        // --- Bottom action buttons ---

        var saveBtn = new Button("Save Changes")
        {
            X = 1, Y = Pos.AnchorEnd(2)
        };
        saveBtn.Clicked += async () => await SaveChanges(typeField, tagsField, summaryView, jsonView);

        var reprocessBtn = new Button("Reprocess")
        {
            X = Pos.Right(saveBtn) + 2, Y = Pos.AnchorEnd(2)
        };
        reprocessBtn.Clicked += () =>
        {
            ReprocessFile();
        };

        var skillBtn = new Button("Edit Skill")
        {
            X = Pos.Right(reprocessBtn) + 2, Y = Pos.AnchorEnd(2)
        };
        skillBtn.Clicked += () =>
        {
            var choice = MessageBox.Query("Skill Editing", 
                "How would you like to modify the skill?\n\n" +
                "• Guided: Describe what you want in natural language, and the AI will update the skill.\n" +
                "• Advanced: Edit the raw skill file directly.",
                "Guided", "Advanced", "Cancel");
            
            if (choice == 0)
                ShowGuidedSkillEditor();
            else if (choice == 1)
                ShowSkillEditor();
        };

        var closeBtn = new Button("Close")
        {
            X = Pos.AnchorEnd(10), Y = Pos.AnchorEnd(2)
        };
        closeBtn.Clicked += () =>
        {
            App.RequestStop();
        };

        dialog.Add(metaFrame, contentFrame, saveBtn, reprocessBtn, skillBtn, closeBtn);
        App.Run(dialog);
    }

    private async Task SaveChanges(TextField typeField, TextView tagsField, TextView summaryView, TextView jsonView)
    {
        // Prevent concurrent saves (double-click, Enter + click, etc.)
        if (!_saveLock.Wait(0))
            return;

      
            try
            {
                using var scope = _services.CreateScope();
                var repo = scope.ServiceProvider.GetRequiredService<IProcessedFileRepository>();
                var skillRegistry = scope.ServiceProvider.GetService<ISkillRegistry>();

                var rawNewType = typeField.Text?.ToString()?.Trim() ?? _file.DocumentType;
                var newType = SkillDocumentTypeResolver.ResolveCanonicalDocumentType(skillRegistry, rawNewType) ?? rawNewType;
                var newSummary = summaryView.Text?.ToString()?.Trim() ?? _file.Summary;
                var newJson = jsonView.Text?.ToString()?.Trim();
                var newTagsText = tagsField.Text?.ToString()?.Trim() ?? "";

                // Parse tags
                var newTags = newTagsText
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(t => new FileTag { Name = t.ToLowerInvariant() })
                    .ToList();

                var hasMappedSkill = !string.IsNullOrWhiteSpace(newType)
                    && skillRegistry?.GetSkillNameForDocumentType(newType) is not null;

                // Check if type changed — record as correction for learning
                var typeChanged = !string.Equals(newType, _file.DocumentType, StringComparison.OrdinalIgnoreCase);

                // Update the file record
                _file.DocumentType = newType;
                _file.Summary = newSummary;
                _file.Tags = newTags;

                // Validate and update JSON
                if (!string.IsNullOrEmpty(newJson) && newJson != "(No structured data extracted)")
                {
                    try
                    {
                        System.Text.Json.JsonDocument.Parse(newJson);
                        _file.StructuredDataJson = newJson;
                    }
                    catch { /* keep old JSON if new one is invalid */ }
                }

                var updateResult = await repo.UpdateAsync(_file);
                if (updateResult.IsFailed)
                {
                    ShowSaveResult(updateResult, successMessage: null);
                    return;
                }

                // Record correction for learning if type changed
                if (typeChanged)
                {
                    await repo.CorrectClassificationAsync(_file.Id, newType, "Manual correction from detail view");
                }

                // Trigger learning from the updated structured data
                var learningService = scope.ServiceProvider.GetService<ILearningService>();
                if (learningService is not null && !string.IsNullOrEmpty(_file.StructuredDataJson) && _file.StructuredDataJson != "{}")
                {
                    await learningService.LearnFromSuccessfulProcessingAsync(newType, _file.StructuredDataJson);
                }

                // If type changed, also trigger learning from corrections
                if (typeChanged && learningService is not null && !hasMappedSkill)
                {
                    await learningService.LearnFromCorrectionsAsync();
                }

                var refreshed = await repo.GetByIdAsync(_file.Id);
                if (refreshed is not null)
                    CopyFileState(refreshed);

                var successMessage = typeChanged
                    ? hasMappedSkill
                        ? $"Changes saved. Reprocess will reuse the existing '{newType}' skill mapping."
                        : "Changes saved. This document type does not have a mapped skill yet."
                    : "Changes saved.";

                ShowSaveResult(Result.Ok(), successMessage,
                    offerSkillCreation: typeChanged && !hasMappedSkill, newType: newType);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "FileDetailView.SaveChanges failed for file {FileId} ({FileName})", _file.Id, _file.OriginalFileName);
                ShowSaveResult(Result.Fail($"Failed to save changes: {ex.Message}"), successMessage: null);
            }
            finally
            {
                _saveLock.Release();
            }
       
    }

    private void ShowSaveResult(Result result, string? successMessage,
        bool offerSkillCreation = false, string? newType = null)
    {
        App.MainLoop?.Invoke(() =>
        {
            if (result.IsSuccess)
            {
                MessageBox.Query("Saved", successMessage ?? "Changes saved.", "OK");

                if (offerSkillCreation && !string.IsNullOrEmpty(newType))
                {
                    var choice = MessageBox.Query("Create Skill for New Type",
                        $"No skill exists for document type '{newType}'.\n\n" +
                        "Would you like to create one now so future files of this type are processed with tailored extraction rules?",
                        "Guided (AI)", "Advanced (Edit)", "Skip");

                    if (choice == 0)
                        ShowGuidedSkillEditor();
                    else if (choice == 1)
                        ShowSkillEditor();
                }
                return;
            }

            MessageBox.ErrorQuery("Save Error", result.Errors.First().Message, "OK");
        });
    }

    private void CopyFileState(ProcessedFile refreshed)
    {
        _file.DocumentType = refreshed.DocumentType;
        _file.Summary = refreshed.Summary;
        _file.StructuredDataJson = refreshed.StructuredDataJson;
        _file.StoredFilePath = refreshed.StoredFilePath;
        _file.RelatedDocumentsJson = refreshed.RelatedDocumentsJson;
        _file.CorrectionCount = refreshed.CorrectionCount;
        _file.CorrectionNotes = refreshed.CorrectionNotes;
        _file.PrimaryTag = refreshed.PrimaryTag;
        _file.ClassificationConfidence = refreshed.ClassificationConfidence;
        _file.DetectedDocumentType = refreshed.DetectedDocumentType;
        _file.NeedsReview = refreshed.NeedsReview;
        _file.Tags = refreshed.Tags
            .Select(tag => new FileTag
            {
                Id = tag.Id,
                Name = tag.Name,
                ProcessedFileId = tag.ProcessedFileId,
                Source = tag.Source
            })
            .ToList();
    }

    private void ReprocessFile()
    {
        var sourcePath = _file.StoredFilePath ?? _file.OriginalFilePath;
        if (!File.Exists(sourcePath))
        {
            MessageBox.ErrorQuery("Error", $"File not found at:\n{sourcePath}", "OK");
            return;
        }

        var confirm = MessageBox.Query("Confirm Reprocess",
            $"Reprocess {_file.OriginalFileName}?\n\nThis will delete the previous analysis and reprocess from scratch.",
            "Reprocess", "Cancel");

        if (confirm != 0) return;

        var watcher = _services.GetService<FileWatcherService>();
        if (watcher is null)
        {
            MessageBox.ErrorQuery("Error", "File watcher service not available.", "OK");
            return;
        }

        var preferredDocumentType = ReprocessDocumentTypeHelper.GetPreferredDocumentType(_services, _file);
        watcher.EnqueueForReprocessing(sourcePath, preferredDocumentType);

        var queuedMessage = $"File queued for reprocessing:\n{_file.OriginalFileName}";
        if (!string.IsNullOrWhiteSpace(preferredDocumentType))
        {
            queuedMessage += $"\n\nReprocess will reuse the existing skill mapping for: {preferredDocumentType}";
        }

        MessageBox.Query("Queued", queuedMessage, "OK");
        App.RequestStop();
    }

    private void ShowGuidedSkillEditor()
    {
        var skillName = ResolveSkillName();
        if (!TryLoadSkillContentForEditor(skillName, out var loadedSkillContent))
            return;

        var currentSkillContent = loadedSkillContent ?? CreateSkillTemplate(skillName);
        var initialMode = SkillInstructionOptionsParser.ParseOptionsFromSkillFile(currentSkillContent).StructuredVisionMode;

        var dialog = new Dialog($"Guided Skill Editor — {skillName}")
        {
            Width = Dim.Fill(4),
            Height = Dim.Fill(4)
        };

        var helpLabel = new Label(
            "Describe what you want to change about how this document type is processed.\n" +
            "Examples:\n" +
            "  • \"Add a service_type field to distinguish electricity, water, gas bills\"\n" +
            "  • \"Organize files by provider name and year\"\n" +
            "  • \"Extract the contract end date and renewal terms\"\n" +
            "  • \"Add customer NIF/tax ID as a required field\"")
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
            Width = Dim.Fill(1),
            Height = 4,
            Text = ""
        };

        var previewLabel = new Label("") { X = 1, Y = 17, Width = Dim.Fill(1) };
        var previewView = new TextView
        {
            X = 1, Y = 18,
            Width = Dim.Fill(1),
            Height = Dim.Fill(2),
            Text = "(Changes will appear here after you click 'Generate')",
            ReadOnly = true,
            WordWrap = false
        };

        void UpdatePreviewLabel(string? previewText)
        {
            var textForEstimate = string.IsNullOrWhiteSpace(previewText)
                || previewText.StartsWith("(Changes will", StringComparison.Ordinal)
                || previewText.StartsWith("Generating", StringComparison.Ordinal)
                || previewText.StartsWith("Error", StringComparison.Ordinal)
                    ? currentSkillContent
                    : previewText;

            previewLabel.Text = $"Preview of changes — {SkillEditorVisionModeHelper.BuildTokenUsageText(textForEstimate)}";
        }

        UpdatePreviewLabel(currentSkillContent);

        modeRadio.SelectedItemChanged += _ =>
        {
            var previewText = previewView.Text?.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(previewText)
                || previewText.StartsWith("(Changes will", StringComparison.Ordinal)
                || previewText.StartsWith("Generating", StringComparison.Ordinal)
                || previewText.StartsWith("Error", StringComparison.Ordinal))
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

            previewView.Text = "Generating skill changes...";
            UpdatePreviewLabel(currentSkillContent);

            Task.Run(async () =>
            {
                try
                {
                    using var scope = _services.CreateScope();
                    var skillRegistry = scope.ServiceProvider.GetRequiredService<ISkillRegistry>();
                    var llm = scope.ServiceProvider.GetRequiredService<ILlmService>();

                    var currentFull = await skillRegistry.GetSkillFileContentsAsync(skillName) ?? CreateSkillTemplate(skillName);

                    // Use the LLM as a skill editing agent
                    var systemPrompt =
                        "You are a skill file editor for a document processing system. " +
                        "You will receive a current skill definition (in markdown with YAML frontmatter) and a user request. " +
                        "Modify the skill to incorporate the user's request. " +
                        "RULES:\n" +
                        "- Preserve the YAML frontmatter (between --- markers) with name, description, documentTypes, and optional version.\n" +
                        "- Do NOT add any extra YAML keys beyond name, description, documentTypes, and optional version.\n" +
                        "- Keep existing fields unless the user explicitly asks to remove them.\n" +
                        "- If the user wants to control image structured extraction, add or update a '## File Sentinel Options' section in the BODY, not the YAML.\n" +
                        "- Add new fields under the appropriate section (Required or Optional).\n" +
                        "- Use **field_name** format for field definitions.\n" +
                        "- Add Organization Hints if the user mentions file organization or folder structure.\n" +
                        "- Respond with ONLY the complete updated skill file content. No explanations.\n";

                    var userPrompt =
                        $"Current skill file for '{skillName}':\n```\n{currentFull}\n```\n\n" +
                        $"User request: {request}\n\n" +
                        "Return the complete updated skill file:";

                    var result = await llm.GenerateAsync(systemPrompt, userPrompt, 0.3f);

                    App.MainLoop?.Invoke(() =>
                    {
                        if (result.IsSuccess)
                        {
                            var updatedSkill = result.Value.Trim();
                            // Strip markdown code fences if present
                            if (updatedSkill.StartsWith("```"))
                            {
                                var firstNewline = updatedSkill.IndexOf('\n');
                                var lastFence = updatedSkill.LastIndexOf("```");
                                if (firstNewline >= 0 && lastFence > firstNewline)
                                    updatedSkill = updatedSkill[(firstNewline + 1)..lastFence].Trim();
                            }
                            updatedSkill = SkillEditorVisionModeHelper.ApplyModeToSkillContent(updatedSkill, modeRadio);
                            updatedSkill = SkillFileFrontmatterSanitizer.Sanitize(updatedSkill);
                            previewView.Text = updatedSkill;
                            previewView.ReadOnly = false; // Allow user to fine-tune
                            UpdatePreviewLabel(updatedSkill);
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
                    App.MainLoop?.Invoke(() =>
                    {
                        previewView.Text = $"Error generating changes: {ex.Message}";
                        UpdatePreviewLabel(currentSkillContent);
                    });
                }
            });
        };

        var saveBtn = new Button("Save Skill");
        saveBtn.Clicked += () =>
        {
            var content = previewView.Text?.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(content) || content.StartsWith("(Changes will"))
            {
                MessageBox.ErrorQuery("Error", "Generate changes first before saving.", "OK");
                return;
            }
            content = SkillFileFrontmatterSanitizer.Sanitize(
                SkillEditorVisionModeHelper.ApplyModeToSkillContent(content, modeRadio));

            Task.Run(async () =>
            {
                try
                {
                    using var scope = _services.CreateScope();
                    var skillRegistry = scope.ServiceProvider.GetRequiredService<ISkillRegistry>();
                    await skillRegistry.SaveSkillAsync($"{skillName}.md", content);

                    App.MainLoop?.Invoke(() =>
                    {
                        MessageBox.Query("Saved", $"Skill '{skillName}' updated successfully.\nFuture '{_file.DocumentType}' files will use the new skill.", "OK");
                        App.RequestStop();
                    });
                }
                catch (Exception ex)
                {
                    App.MainLoop?.Invoke(() =>
                    {
                        MessageBox.ErrorQuery("Error", $"Failed to save: {ex.Message}", "OK");
                    });
                }
            });
        };

        var cancelBtn = new Button("Cancel");
        cancelBtn.Clicked += () => App.RequestStop();

        dialog.Add(helpLabel, modeLabel, modeRadio, modeHelpLabel, inputLabel, inputView, previewLabel, previewView);
        dialog.AddButton(generateBtn);
        dialog.AddButton(saveBtn);
        dialog.AddButton(cancelBtn);
        inputView.SetFocus();
        App.Run(dialog);
    }

    private string ResolveSkillName()
    {
        return _file.DocumentType?.ToLowerInvariant() switch
        {
            "bill" => "bill-processor",
            "invoice" => "invoice-processor",
            "resume" or "cv" => "resume-processor",
            "contract" => "contract-processor",
            "recipe" => "recipe-extractor",
            "report" => "report-processor",
            "financial" => "financial-processor",
            "medical" => "medical-processor",
            "technical" => "technical-processor",
            _ => $"{_file.DocumentType?.ToLowerInvariant()}-processor"
        };
    }

    private string CreateSkillTemplate(string skillName)
    {
        return
            "---\n" +
            $"name: {skillName}\n" +
            $"description: Processor for {_file.DocumentType} documents\n" +
            $"documentTypes:\n  - {_file.DocumentType}\n" +
            "---\n\n" +
            $"# {_file.DocumentType} Processor\n\n" +
            "## Required Fields\n" +
            "- **entity_name**: The name of the issuing entity\n" +
            "- **date**: Document date (ISO 8601)\n\n" +
            "## Optional Fields\n" +
            "- **total_amount**: Total value if applicable\n\n" +
            "## Output Format\n" +
            "Return a JSON object with the above fields. Use null for fields not found.\n";
    }

    private void ShowSkillEditor()
    {
        var skillName = ResolveSkillName();

        Task.Run(async () =>
        {
            try
            {
                string? skillContent;
                using var scope = _services.CreateScope();
                var skillRegistry = scope.ServiceProvider.GetRequiredService<ISkillRegistry>();

                skillContent = await skillRegistry.GetSkillFileContentsAsync(skillName);
                if (string.IsNullOrEmpty(skillContent))
                {
                    skillContent = CreateSkillTemplate(skillName);
                }

                App.MainLoop?.Invoke(() =>
                {
                    var initialMode = SkillInstructionOptionsParser.ParseOptionsFromSkillFile(skillContent).StructuredVisionMode;

                    var skillDialog = new Dialog($"Edit Skill: {skillName}")
                    {
                        Width = Dim.Fill(4),
                        Height = Dim.Fill(4)
                    };

                    var helpLabel = new Label(
                        "Edit the skill below to control how this document type is processed.\n" +
                        "Organization Rules control folder structure. Required Fields control JSON extraction.")
                    {
                        X = 1, Y = 0
                    };

                    var modeLabel = new Label("Structured vision mode:") { X = 1, Y = 2 };
                    var modeRadio = SkillEditorVisionModeHelper.CreateSelector(initialMode);
                    modeRadio.X = 26;
                    modeRadio.Y = 2;

                    var budgetLabel = new Label(SkillEditorVisionModeHelper.BuildTokenUsageText(skillContent))
                    {
                        X = 1,
                        Y = 4,
                        Width = Dim.Fill(1)
                    };

                    var editor = new TextView
                    {
                        X = 0, Y = 6,
                        Width = Dim.Fill(),
                        Height = Dim.Fill(2),
                        Text = skillContent,
                        WordWrap = false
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

                    var saveSkillBtn = new Button("Save Skill");
                    saveSkillBtn.Clicked += () =>
                    {
                        var content = editor.Text?.ToString();
                        if (string.IsNullOrWhiteSpace(content)) return;

                        var updatedContent = SkillFileFrontmatterSanitizer.Sanitize(
                            SkillEditorVisionModeHelper.ApplyModeToSkillContent(content, modeRadio));

                        Task.Run(async () =>
                        {
                            try
                            {
                                using var saveScope = _services.CreateScope();
                                var skillRegistry = saveScope.ServiceProvider.GetRequiredService<ISkillRegistry>();
                                await skillRegistry.SaveSkillAsync($"{skillName}.md", updatedContent);
                                App.MainLoop?.Invoke(() =>
                                {
                                    MessageBox.Query("Skill Saved",
                                        $"Skill '{skillName}' saved successfully.\n\nThe skill will be used for future processing of '{_file.DocumentType}' documents.",
                                        "OK");
                                    App.RequestStop();
                                });
                            }
                            catch (Exception ex)
                            {
                                App.MainLoop?.Invoke(() =>
                                {
                                    MessageBox.ErrorQuery("Error", $"Failed to save skill:\n{ex.Message}", "OK");
                                });
                            }
                        });
                    };

                    var cancelSkillBtn = new Button("Cancel");
                    cancelSkillBtn.Clicked += () => App.RequestStop();

                    skillDialog.Add(helpLabel, modeLabel, modeRadio, budgetLabel, editor);
                    skillDialog.AddButton(saveSkillBtn);
                    skillDialog.AddButton(cancelSkillBtn);
                    App.Run(skillDialog);
                });
            }
            catch (Exception ex)
            {
                ShowSkillOperationError("load", skillName, ex);
            }
        });
    }

    private bool TryLoadSkillContentForEditor(string skillName, out string? content)
    {
        try
        {
            using var scope = _services.CreateScope();
            var skillRegistry = scope.ServiceProvider.GetRequiredService<ISkillRegistry>();
            content = skillRegistry.GetSkillFileContentsAsync(skillName).GetAwaiter().GetResult();
            return true;
        }
        catch (Exception ex)
        {
            content = null;
            ShowSkillOperationError("load", skillName, ex);
            return false;
        }
    }

    private void ShowSkillOperationError(string action, string skillName, Exception ex)
    {
        _logger.LogError(ex, "Failed to {Action} skill {SkillName}", action, skillName);

        void ShowDialog()
            => MessageBox.ErrorQuery("Error", $"Failed to {action} skill '{skillName}': {ex.Message}", "OK");

        if (App.MainLoop is not null)
        {
            App.MainLoop.Invoke(ShowDialog);
            return;
        }

        ShowDialog();
    }
}

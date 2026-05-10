using System.Diagnostics;
using Terminal.Gui;
using Microsoft.Extensions.DependencyInjection;
using FileSentinel.Application.Queries;
using FileSentinel.Infrastructure.Rag;

namespace FileSentinel.Console.Views;

public class ChatView : View, IRefreshable
{
    private readonly IServiceProvider _services;
    private readonly TextView _chatDisplay;
    private readonly TextField _inputField;
    private readonly Label _focusLabel;
    private readonly Label _statusLabel;
    private readonly List<(string Role, string Text)> _conversationHistory = [];
    private readonly List<string> _frozenFiles = [];
    private readonly List<string> _frozenTags = [];
    private readonly List<string> _recentContextFiles = [];
    private readonly List<string> _latestSourceFiles = [];

    // Autocomplete cache
    private List<string> _fileNames = [];
    private List<string> _tagNames = [];

    public ChatView(IServiceProvider services)
    {
        _services = services;
        Width = Dim.Fill();
        Height = Dim.Fill();

        var chatFrame = new FrameView("Chat with your Files (RAG)")
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(4)
        };

        _chatDisplay = new TextView
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            ReadOnly = true,
            WordWrap = true,
            ColorScheme = Colors.Dialog
        };

        AppendToDisplay("Welcome to File Sentinel Chat! Ask questions about your processed files.");
        AppendToDisplay("Examples: \"How many invoices do I have?\" or \"Summarize the latest receipt\"");
        AppendToDisplay("Tip: Use @file:filename to target a specific file, #tag to filter by tag");
        AppendToDisplay("     Explicit targets stay frozen for the current chat until you clear the focus");
        AppendToDisplay("     Press Tab or Ctrl+Space to autocomplete file/tag names");
        AppendToDisplay("     \"sum the values of all #electricity bills\" or \"@file:edp_bill.pdf what is the total?\"");
        AppendToDisplay(new string('─', 70));

        chatFrame.Add(_chatDisplay);

        // Input area
        var inputLabel = new Label("Ask: ")
        {
            X = 0,
            Y = Pos.AnchorEnd(2)
        };

        _inputField = new TextField("")
        {
            X = 5,
            Y = Pos.AnchorEnd(2),
            Width = Dim.Fill(12)
        };

        var sendButton = new Button("Send")
        {
            X = Pos.AnchorEnd(10),
            Y = Pos.AnchorEnd(2)
        };
        sendButton.Clicked += () => SendMessage();

        var newChatButton = new Button("New Chat")
        {
            X = Pos.AnchorEnd(10),
            Y = 0
        };
        newChatButton.Clicked += () => ClearConversation();

        var clearFocusButton = new Button("Clear Focus")
        {
            X = Pos.AnchorEnd(24),
            Y = 0
        };
        clearFocusButton.Clicked += () => ClearFocus();

        var openSourceButton = new Button("Open Source")
        {
            X = Pos.AnchorEnd(39),
            Y = 0
        };
        openSourceButton.Clicked += () => OpenLatestSource();

        _focusLabel = new Label("")
        {
            X = 0,
            Y = Pos.AnchorEnd(3),
            Width = Dim.Fill(),
            TextAlignment = TextAlignment.Left
        };
        UpdateFocusLabel();

        _statusLabel = new Label("")
        {
            X = 0,
            Y = Pos.AnchorEnd(1),
            Width = Dim.Fill()
        };

        Add(chatFrame, inputLabel, _inputField, sendButton, newChatButton, clearFocusButton, openSourceButton, _focusLabel, _statusLabel);

        // Handle Enter key and autocomplete triggers
        _inputField.KeyPress += (e) =>
        {
            if (e.KeyEvent.Key == Key.Enter)
            {
                SendMessage();
                e.Handled = true;
                return;
            }

            // Ctrl+Space: explicit autocomplete trigger (standard shortcut)
            if (e.KeyEvent.Key == (Key.Space | Key.CtrlMask))
            {
                var text = _inputField.Text?.ToString() ?? "";
                var cursorPos = _inputField.CursorPosition;
                var trigger = DetectAutocompleteTrigger(text, cursorPos);

                if (trigger.HasValue)
                {
                    e.Handled = true;
                    ShowAutocompleteSuggestions(trigger.Value.Type, trigger.Value.Prefix, trigger.Value.StartPos);
                }
                else
                {
                    // No @file: or # context — show available directives hint
                    _statusLabel.Text = "Tip: @file:<name> to target a file | #<tag> to filter by tag | Tab to autocomplete";
                }
                return;
            }

            // Tab: autocomplete if inside a trigger, else ignore
            if (e.KeyEvent.Key == Key.Tab)
            {
                var text = _inputField.Text?.ToString() ?? "";
                var cursorPos = _inputField.CursorPosition;
                var trigger = DetectAutocompleteTrigger(text, cursorPos);

                if (trigger.HasValue)
                {
                    e.Handled = true;
                    ShowAutocompleteSuggestions(trigger.Value.Type, trigger.Value.Prefix, trigger.Value.StartPos);
                }
                return;
            }
        };

        // Live hint: show matching count as user types @file: or #
        _inputField.TextChanged += (e) =>
        {
            var text = _inputField.Text?.ToString() ?? "";
            var cursorPos = _inputField.CursorPosition;
            var trigger = DetectAutocompleteTrigger(text, cursorPos);

            if (trigger.HasValue)
            {
                var suggestions = trigger.Value.Type == "file"
                    ? _fileNames.Where(f => string.IsNullOrEmpty(trigger.Value.Prefix) || f.Contains(trigger.Value.Prefix, StringComparison.OrdinalIgnoreCase)).ToList()
                    : _tagNames.Where(t => string.IsNullOrEmpty(trigger.Value.Prefix) || t.StartsWith(trigger.Value.Prefix, StringComparison.OrdinalIgnoreCase)).ToList();

                var label = trigger.Value.Type == "file" ? "files" : "tags";
                _statusLabel.Text = suggestions.Count > 0
                    ? $"{suggestions.Count} matching {label} — press Tab or Ctrl+Space to select"
                    : $"No matching {label}";
            }
            else if (text.EndsWith("@") || text.EndsWith("#"))
            {
                _statusLabel.Text = text.EndsWith("@")
                    ? "Type file:<name> then Tab to autocomplete"
                    : "Type tag name then Tab to autocomplete";
            }
            else
            {
                _statusLabel.Text = "";
            }
        };

        // Load autocomplete cache in background
        LoadAutocompleteCacheAsync();
    }

    private (string Type, string Prefix, int StartPos)? DetectAutocompleteTrigger(string text, int cursorPos)
    {
        if (cursorPos <= 0 || string.IsNullOrEmpty(text)) return null;

        // Look backwards from cursor for @file: or # trigger
        var beforeCursor = text[..Math.Min(cursorPos, text.Length)];

        // Check for @file:partial
        var fileIdx = beforeCursor.LastIndexOf("@file:", StringComparison.OrdinalIgnoreCase);
        if (fileIdx >= 0)
        {
            var prefix = beforeCursor[(fileIdx + 6)..].Trim().Trim('"');
            return ("file", prefix, fileIdx);
        }

        // Check for #partial (tag)
        var hashIdx = beforeCursor.LastIndexOf('#');
        if (hashIdx >= 0)
        {
            // Make sure # is at start or preceded by space
            if (hashIdx == 0 || beforeCursor[hashIdx - 1] == ' ')
            {
                var prefix = beforeCursor[(hashIdx + 1)..].Trim();
                return ("tag", prefix, hashIdx);
            }
        }

        return null;
    }

    private void ShowAutocompleteSuggestions(string type, string prefix, int startPos)
    {
        var suggestions = type == "file"
            ? _fileNames.Where(f => string.IsNullOrEmpty(prefix) || f.Contains(prefix, StringComparison.OrdinalIgnoreCase)).Take(15).ToList()
            : _tagNames.Where(t => string.IsNullOrEmpty(prefix) || t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Take(15).ToList();

        if (suggestions.Count == 0)
        {
            _statusLabel.Text = type == "file" ? "No matching files found" : "No matching tags found";
            return;
        }

        // If only one match, auto-complete it directly
        if (suggestions.Count == 1)
        {
            InsertSuggestion(type, suggestions[0], startPos);
            return;
        }

        // Show a selection dialog
        var dialog = new Dialog($"Select {(type == "file" ? "File" : "Tag")}", 60, Math.Min(suggestions.Count + 4, 20));
        var listView = new ListView(suggestions)
        {
            X = 0, Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(1)
        };

        listView.OpenSelectedItem += (e) =>
        {
            var selected = suggestions[listView.SelectedItem];
            Terminal.Gui.Application.RequestStop();
            InsertSuggestion(type, selected, startPos);
        };

        var cancelBtn = new Button("Cancel");
        cancelBtn.Clicked += () => Terminal.Gui.Application.RequestStop();
        dialog.AddButton(cancelBtn);
        dialog.Add(listView);
        listView.SetFocus();
        Terminal.Gui.Application.Run(dialog);
    }

    private void InsertSuggestion(string type, string suggestion, int startPos)
    {
        var text = _inputField.Text?.ToString() ?? "";
        var fileSuggestion = suggestion.Contains(' ') ? $"\"{suggestion}\"" : suggestion;
        var replacement = type == "file" ? $"@file:{fileSuggestion} " : $"#{suggestion} ";

        // Replace from startPos to end of current token
        var beforeTrigger = text[..startPos];
        // Find end of current token (next space or end)
        var afterTriggerStart = startPos;
        var endOfToken = text.IndexOf(' ', afterTriggerStart + (type == "file" ? 6 : 1));
        var afterToken = endOfToken >= 0 ? text[endOfToken..] : "";

        _inputField.Text = beforeTrigger + replacement + afterToken.TrimStart();
        _inputField.CursorPosition = (beforeTrigger + replacement).Length;
        _statusLabel.Text = $"Selected: {suggestion}";
    }

    private void LoadAutocompleteCacheAsync()
    {
        Task.Run(async () =>
        {
            try
            {
                using var scope = _services.CreateScope();
                var repo = scope.ServiceProvider.GetRequiredService<IProcessedFileRepository>();
                var recent = await repo.GetRecentAsync(100);
                var allTags = await repo.GetAllTagNamesAsync();

                _fileNames = recent.Select(f => f.OriginalFileName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f).ToList();
                _tagNames = allTags.ToList();
            }
            catch { /* cache load failure is non-fatal */ }
        });
    }

    private void AppendToDisplay(string text)
    {
        var current = _chatDisplay.Text?.ToString() ?? "";
        if (current.Length > 0)
            current += "\n";
        current += text;
        _chatDisplay.Text = current;
        ScrollToBottom();
    }

    private void ScrollToBottom()
    {
        if (string.IsNullOrEmpty(_chatDisplay.Text?.ToString()))
            return;

        _chatDisplay.MoveEnd();
        _chatDisplay.ScrollTo(_chatDisplay.CurrentRow, false);
        _chatDisplay.SetNeedsDisplay();
    }

    private void SendMessage()
    {
        var query = _inputField.Text?.ToString()?.Trim();
        if (string.IsNullOrEmpty(query)) return;

        _conversationHistory.Add(("user", query));
        AppendToDisplay($"You: {query}");
        _inputField.Text = "";
        _statusLabel.Text = "Thinking...";

        // Parse directives for visual feedback
        var (_, targetFiles, targetTags) = RagQueryHandler.ParseQueryDirectives(query);
        if (targetFiles.Count > 0 || targetTags.Count > 0)
        {
            FreezeTargets(targetFiles, targetTags);
            AppendToDisplay($"    [Targeting {ChatFocusState.FormatTargetSummary(targetFiles, targetTags)}]");
        }
        else if (_frozenFiles.Count > 0 || _frozenTags.Count > 0)
        {
            AppendToDisplay($"    [Using frozen focus: {ChatFocusState.FormatTargetSummary(_frozenFiles, _frozenTags)}]");
        }

        var effectiveQuery = ChatFocusState.BuildEffectiveQuery(query, targetFiles, targetTags, _frozenFiles, _frozenTags);

        Task.Run(async () =>
        {
            try
            {
                using var scope = _services.CreateScope();
                var rag = scope.ServiceProvider.GetRequiredService<RagQueryHandler>();

                // Pass conversation history for multi-turn context
                var result = await rag.QueryAsync(effectiveQuery, _conversationHistory);

                Terminal.Gui.Application.MainLoop.Invoke(() =>
                {
                    if (result.IsSuccess)
                    {
                        var response = result.Value;
                        _conversationHistory.Add(("assistant", response.Answer));
                        SetLatestSourceFiles(response.Sources, response.SourceFiles);

                        if (_frozenFiles.Count == 0 && _frozenTags.Count == 0)
                            SetRecentContextFiles(response.SourceFiles);

                        AppendToDisplay($"AI: {response.Answer}");

                        // Source traceability
                        if (response.Sources is { Count: > 0 })
                        {
                            var sourceLines = response.Sources.Take(5)
                                .Select((s, index) => s.Field != null
                                    ? $"[{index + 1}] {s.FileName} ({s.DataSource}.{s.Field})"
                                    : $"[{index + 1}] {s.FileName} ({s.DataSource})")
                                .ToList();
                            AppendToDisplay($"    Sources: {string.Join(", ", sourceLines)} | Open Source to open one");
                        }
                        else if (response.SourceFiles is { Count: > 0 })
                        {
                            var visibleSources = response.SourceFiles.Take(4).ToList();
                            var suffix = response.SourceFiles.Count > visibleSources.Count ? ", ..." : "";
                            var numberedSources = visibleSources.Select((source, index) => $"[{index + 1}] {source}").ToList();
                            AppendToDisplay($"    Sources: {string.Join(", ", numberedSources)}{suffix} | Open Source to open one");
                        }
                        AppendToDisplay($"    [Confidence: {response.Confidence} | {response.SourceCount} sources | {response.QueryType}]");
                    }
                    else
                    {
                        _latestSourceFiles.Clear();
                        AppendToDisplay($"Error: {result.Errors.First().Message}");
                    }

                    AppendToDisplay(new string('─', 70));
                    ScrollToBottom();
                    UpdateFocusLabel();
                    _statusLabel.Text = "";
                });
            }
            catch (Exception ex)
            {
                Terminal.Gui.Application.MainLoop.Invoke(() =>
                {
                    AppendToDisplay($"Error: {ex.Message}");
                    _statusLabel.Text = "";
                });
            }
        });
    }

    private void ClearConversation()
    {
        _conversationHistory.Clear();
        _chatDisplay.Text = "";
        _frozenFiles.Clear();
        _frozenTags.Clear();
        _recentContextFiles.Clear();
        _latestSourceFiles.Clear();
        AppendToDisplay("New conversation started. Ask anything about your files!");
        AppendToDisplay(new string('─', 70));
        UpdateFocusLabel();
        _inputField.SetFocus();
    }

    private void ClearFocus()
    {
        _frozenFiles.Clear();
        _frozenTags.Clear();
        _recentContextFiles.Clear();
        UpdateFocusLabel();
        _statusLabel.Text = "Frozen focus cleared. The next message will use generic retrieval.";
    }

    private void FreezeTargets(IEnumerable<string> files, IEnumerable<string> tags)
    {
        _frozenFiles.Clear();
        _frozenFiles.AddRange(files.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase));

        _frozenTags.Clear();
        _frozenTags.AddRange(tags.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.OrdinalIgnoreCase));

        _recentContextFiles.Clear();
        UpdateFocusLabel();
    }

    private void SetRecentContextFiles(IReadOnlyList<string>? files)
    {
        _recentContextFiles.Clear();
        if (files is null)
        {
            UpdateFocusLabel();
            return;
        }

        _recentContextFiles.AddRange(files
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(5));
        UpdateFocusLabel();
    }

    private void SetLatestSourceFiles(IReadOnlyList<SourceDetail>? sources, IReadOnlyList<string>? sourceFiles)
    {
        _latestSourceFiles.Clear();

        if (sources is { Count: > 0 })
        {
            _latestSourceFiles.AddRange(sources
                .Select(source => source.FileName)
                .Where(file => !string.IsNullOrWhiteSpace(file))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(10));
        }

        if (_latestSourceFiles.Count > 0 || sourceFiles is null)
            return;

        _latestSourceFiles.AddRange(sourceFiles
            .Where(file => !string.IsNullOrWhiteSpace(file))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(10));
    }

    private void OpenLatestSource()
    {
        if (_latestSourceFiles.Count == 0)
        {
            _statusLabel.Text = "No source files available from the latest answer.";
            return;
        }

        var dialog = new Dialog("Open Source", 70, Math.Min(_latestSourceFiles.Count + 6, 20));
        var listView = new ListView(_latestSourceFiles)
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(1)
        };

        listView.OpenSelectedItem += _ =>
        {
            var selected = _latestSourceFiles[listView.SelectedItem];
            Terminal.Gui.Application.RequestStop();
            OpenSourceFileAsync(selected);
        };

        var cancelBtn = new Button("Cancel");
        cancelBtn.Clicked += () => Terminal.Gui.Application.RequestStop();
        dialog.AddButton(cancelBtn);
        dialog.Add(listView);
        listView.SetFocus();
        Terminal.Gui.Application.Run(dialog);
    }

    private void OpenSourceFileAsync(string sourceFileName)
    {
        _statusLabel.Text = $"Opening {sourceFileName}...";

        Task.Run(async () =>
        {
            try
            {
                using var scope = _services.CreateScope();
                var repo = scope.ServiceProvider.GetRequiredService<IProcessedFileRepository>();
                var matches = await repo.FindByFileNameAsync(sourceFileName);
                var file = matches.FirstOrDefault();

                var path = file?.StoredFilePath;
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    path = file?.OriginalFilePath;

                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    Terminal.Gui.Application.MainLoop.Invoke(() =>
                        _statusLabel.Text = $"Source file not found on disk: {sourceFileName}");
                    return;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });

                Terminal.Gui.Application.MainLoop.Invoke(() =>
                    _statusLabel.Text = $"Opened source: {sourceFileName}");
            }
            catch (Exception ex)
            {
                Terminal.Gui.Application.MainLoop.Invoke(() =>
                    _statusLabel.Text = $"Failed to open source: {ex.Message}");
            }
        });
    }

    private void UpdateFocusLabel()
        => _focusLabel.Text = ChatFocusState.GetFocusLabel(_frozenFiles, _frozenTags, _recentContextFiles);

    public void Refresh()
    {
        _inputField.SetFocus();
        LoadAutocompleteCacheAsync();
    }
}

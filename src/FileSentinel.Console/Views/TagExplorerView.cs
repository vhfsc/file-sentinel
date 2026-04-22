using Terminal.Gui;
using Microsoft.Extensions.DependencyInjection;
using FileSentinel.Application.Queries;
using FileSentinel.Domain;

namespace FileSentinel.Console.Views;

public class TagExplorerView : View, IRefreshable
{
    private readonly IServiceProvider _services;
    private readonly ListView _tagList;
    private readonly ListView _fileList;
    private readonly Label _detailLabel;
    private List<string> _tagNames = [];
    private IReadOnlyList<ProcessedFile> _currentFiles = [];

    public TagExplorerView(IServiceProvider services)
    {
        _services = services;
        Width = Dim.Fill();
        Height = Dim.Fill();

        // Tags pane
        var tagsFrame = new FrameView("Tags")
        {
            X = 0,
            Y = 0,
            Width = Dim.Percent(30),
            Height = Dim.Fill()
        };

        _tagList = new ListView
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };
        _tagList.SelectedItemChanged += OnTagSelected;
        tagsFrame.Add(_tagList);

        // Files pane
        var filesFrame = new FrameView("Files with Selected Tag")
        {
            X = Pos.Percent(30),
            Y = 0,
            Width = Dim.Percent(40),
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
        filesFrame.Add(_fileList);

        // Detail pane
        var detailFrame = new FrameView("Details")
        {
            X = Pos.Percent(70),
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };

        _detailLabel = new Label("Select a tag to browse files")
        {
            X = 1,
            Y = 1,
            Width = Dim.Fill(1),
            Height = Dim.Fill()
        };
        detailFrame.Add(_detailLabel);

        Add(tagsFrame, filesFrame, detailFrame);
        Refresh();
    }

    public void Refresh()
    {
        Task.Run(async () =>
        {
            using var scope = _services.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IProcessedFileRepository>();
            var stats = await repo.GetStatsAsync();
            var allTags = await repo.GetAllTagNamesAsync();

            Terminal.Gui.Application.MainLoop.Invoke(() =>
            {
                _tagNames = allTags.ToList();
                var tagCounts = stats.TopTags;
                var items = _tagNames.Select(t =>
                    tagCounts.TryGetValue(t, out var count) ? $"{t} ({count})" : t).ToList();
                if (items.Count == 0) items.Add("No tags yet");
                _tagList.SetSource(items);
            });
        });
    }

    private void OnTagSelected(ListViewItemEventArgs e)
    {
        if (e.Item >= _tagNames.Count) return;

        var selectedTag = _tagNames[e.Item];

        Task.Run(async () =>
        {
            using var scope = _services.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IProcessedFileRepository>();
            var files = await repo.GetByTagAsync(selectedTag);

            Terminal.Gui.Application.MainLoop.Invoke(() =>
            {
                _currentFiles = files;
                var items = files.Select(f =>
                    $"{f.DocumentType,-10} | {f.OriginalFileName}").ToList();
                _fileList.SetSource(items);

                _detailLabel.Text =
                    $"Tag: {selectedTag}\n" +
                    $"Files: {files.Count}\n\n" +
                    $"Document types:\n" +
                    string.Join("\n", files.GroupBy(f => f.DocumentType)
                        .Select(g => $"  {g.Key}: {g.Count()}"));
            });
        });
    }

    private void OnFileSelected(ListViewItemEventArgs e)
    {
        if (e.Item >= _currentFiles.Count) return;
        var file = _currentFiles[e.Item];

        var tags = file.Tags.Count > 0
            ? string.Join(", ", file.Tags.Select(t => t.Name))
            : "none";

        var detail =
            $"File: {file.OriginalFileName}\n" +
            $"Type: {file.DocumentType}\n" +
            $"Category: {file.FileCategory}\n" +
            $"Status: {file.Status}\n" +
            $"Tags: {tags}\n" +
            $"Processed: {file.ProcessedAt?.ToString("g") ?? "N/A"}\n\n" +
            $"Summary:\n{file.Summary ?? "No summary available"}";

        MessageBox.Query("File Details", detail, "OK");
    }
}

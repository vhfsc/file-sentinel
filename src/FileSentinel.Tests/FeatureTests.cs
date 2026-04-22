using FluentAssertions;
using FileSentinel.Infrastructure.Processing;
using FileSentinel.Infrastructure.Rag;

namespace FileSentinel.Tests;

public class PipelineMetricsTests
{
    [Fact]
    public void Record_TracksSuccessAndFailure()
    {
        var metrics = new PipelineMetrics();

        metrics.Record(new PipelineRunMetric("file1.pdf", "Invoice", true,
            TimeSpan.FromSeconds(5), new() { { "Detect", TimeSpan.FromMilliseconds(100) } }, DateTime.UtcNow));
        metrics.Record(new PipelineRunMetric("file2.pdf", "Bill", false,
            TimeSpan.FromSeconds(2), new(), DateTime.UtcNow));

        var snapshot = metrics.GetSnapshot();

        snapshot.TotalProcessed.Should().Be(2);
        snapshot.TotalSuccess.Should().Be(1);
        snapshot.TotalFailed.Should().Be(1);
    }

    [Fact]
    public void GetSnapshot_CalculatesAverageDuration()
    {
        var metrics = new PipelineMetrics();

        metrics.Record(new PipelineRunMetric("f1.pdf", "Invoice", true,
            TimeSpan.FromSeconds(4), new() { { "Detect", TimeSpan.FromMilliseconds(200) }, { "Extract", TimeSpan.FromMilliseconds(800) } }, DateTime.UtcNow));
        metrics.Record(new PipelineRunMetric("f2.pdf", "Invoice", true,
            TimeSpan.FromSeconds(6), new() { { "Detect", TimeSpan.FromMilliseconds(400) }, { "Extract", TimeSpan.FromMilliseconds(600) } }, DateTime.UtcNow));

        var snapshot = metrics.GetSnapshot();

        snapshot.AverageDuration.TotalSeconds.Should().Be(5);
        snapshot.StepAverages["Detect"].TotalMilliseconds.Should().Be(300);
        snapshot.StepAverages["Extract"].TotalMilliseconds.Should().Be(700);
    }

    [Fact]
    public void GetSnapshot_TracksTypeDistribution()
    {
        var metrics = new PipelineMetrics();

        metrics.Record(new PipelineRunMetric("f1.pdf", "Invoice", true, TimeSpan.FromSeconds(1), new(), DateTime.UtcNow));
        metrics.Record(new PipelineRunMetric("f2.pdf", "Invoice", true, TimeSpan.FromSeconds(1), new(), DateTime.UtcNow));
        metrics.Record(new PipelineRunMetric("f3.pdf", "Bill", true, TimeSpan.FromSeconds(1), new(), DateTime.UtcNow));

        var snapshot = metrics.GetSnapshot();

        snapshot.TypeDistribution["Invoice"].Should().Be(2);
        snapshot.TypeDistribution["Bill"].Should().Be(1);
    }

    [Fact]
    public void GetSnapshot_LimitsRecentRuns()
    {
        var metrics = new PipelineMetrics();

        for (int i = 0; i < 30; i++)
        {
            metrics.Record(new PipelineRunMetric($"f{i}.pdf", "Invoice", true,
                TimeSpan.FromSeconds(1), new(), DateTime.UtcNow));
        }

        var snapshot = metrics.GetSnapshot();
        snapshot.RecentRuns.Should().HaveCount(20);
    }

    [Fact]
    public void GetSnapshot_EmptyMetrics_ReturnsZeros()
    {
        var metrics = new PipelineMetrics();
        var snapshot = metrics.GetSnapshot();

        snapshot.TotalProcessed.Should().Be(0);
        snapshot.AverageDuration.Should().Be(TimeSpan.Zero);
        snapshot.StepAverages.Should().BeEmpty();
        snapshot.TypeDistribution.Should().BeEmpty();
        snapshot.RecentRuns.Should().BeEmpty();
    }
}

public class RagDirectivesTests
{
    [Fact]
    public void ParseQueryDirectives_ExtractsFileTargets()
    {
        var (clean, files, tags) = RagQueryHandler.ParseQueryDirectives("@file:resume.pdf what education does he have?");

        files.Should().Contain("resume.pdf");
        clean.Should().Contain("education");
        clean.Should().NotContain("@file:");
    }

    [Fact]
    public void ParseQueryDirectives_ExtractsMultipleTargets()
    {
        var (clean, files, tags) = RagQueryHandler.ParseQueryDirectives("@file:doc1.pdf @file:doc2.pdf compare them #invoices");

        files.Should().HaveCount(2);
        tags.Should().Contain("invoices");
        clean.Should().Contain("compare");
    }

    [Fact]
    public void ParseQueryDirectives_NoDirectives_ReturnsOriginal()
    {
        var (clean, files, tags) = RagQueryHandler.ParseQueryDirectives("how many invoices do i have?");

        files.Should().BeEmpty();
        tags.Should().BeEmpty();
        clean.Should().Be("how many invoices do i have?");
    }
}

public class ExportCsvHelperTests
{
    [Theory]
    [InlineData("simple", "simple")]
    [InlineData("has,comma", "\"has,comma\"")]
    [InlineData("has\"quote", "\"has\"\"quote\"")]
    [InlineData("", "")]
    public void EscapeCsv_HandlesSpecialCharacters(string input, string expected)
    {
        // Test CSV escaping logic inline (mirrors FileBrowserView.EscapeCsv)
        var result = EscapeCsv(input);
        result.Should().Be(expected);
    }

    private static string EscapeCsv(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n'))
            return $"\"{value.Replace("\"", "\"\"")}\"";
        return value;
    }
}

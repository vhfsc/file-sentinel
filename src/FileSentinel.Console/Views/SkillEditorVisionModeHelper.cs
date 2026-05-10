using FileSentinel.Application.Configuration;
using FileSentinel.Domain;
using FileSentinel.Infrastructure;
using FileSentinel.Infrastructure.Skills;
using NStack;
using Terminal.Gui;

namespace FileSentinel.Console.Views;

internal static class SkillEditorVisionModeHelper
{
    private static readonly ustring[] ModeLabels = ["Off", "Prefer", "Force"];

    public static RadioGroup CreateSelector(StructuredVisionMode initialMode)
        => new(ModeLabels)
        {
            SelectedItem = (int)initialMode
        };

    public static StructuredVisionMode GetSelectedMode(RadioGroup selector)
    {
        var selectedIndex = selector.SelectedItem;
        if (selectedIndex < 0 || selectedIndex >= ModeLabels.Length)
            return StructuredVisionMode.Off;

        return (StructuredVisionMode)selectedIndex;
    }

    public static string ApplyModeToSkillContent(string skillContent, RadioGroup selector)
    {
        var currentOptions = SkillInstructionOptionsParser.ParseOptionsFromSkillFile(skillContent);
        var updatedOptions = currentOptions with
        {
            StructuredVisionMode = GetSelectedMode(selector)
        };

        return SkillInstructionOptionsParser.ApplyOptionsToSkillFile(skillContent, updatedOptions);
    }

    public static int EstimateTokenCount(string? skillContent)
    {
        if (string.IsNullOrWhiteSpace(skillContent))
            return 0;

        var normalized = skillContent.Replace("\r\n", "\n");
        return Math.Max(1, (int)Math.Ceiling(normalized.Length / 4.0));
    }

    public static string BuildTokenUsageText(string? skillContent)
    {
        var tokenCount = EstimateTokenCount(skillContent);
        var llmOptions = AppSettingsFile.ReadSection<LlmOptions>(LlmOptions.Section) ?? new LlmOptions();

        var contextWindow = llmOptions.Provider == LlmProviderType.LlamaSharp
            ? (int)llmOptions.ContextSize
            : llmOptions.OllamaContextSize > 0
                ? llmOptions.OllamaContextSize
                : (int)llmOptions.ContextSize;

        if (contextWindow <= 0)
            return $"Approx skill size: {tokenCount} tokens";

        var usagePercent = (int)Math.Round(tokenCount * 100.0 / contextWindow, MidpointRounding.AwayFromZero);
        var budgetStatus = usagePercent switch
        {
            >= 90 => "over budget risk",
            >= 75 => "high budget use",
            >= 50 => "medium budget use",
            _ => "budget ok"
        };

        return $"Approx skill size: {tokenCount} tokens of {contextWindow} ctx ({usagePercent}%, {budgetStatus})";
    }
}
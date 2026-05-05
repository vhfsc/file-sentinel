using FileSentinel.Application.Interfaces;
using FileSentinel.Domain;
using FileSentinel.Infrastructure.Skills;
using Microsoft.Extensions.DependencyInjection;

namespace FileSentinel.Console.Views;

internal static class ReprocessDocumentTypeHelper
{
    public static string? GetPreferredDocumentType(IServiceProvider services, ProcessedFile file)
    {
        var currentType = file.DocumentType?.Trim();
        if (string.IsNullOrWhiteSpace(currentType))
            return null;

        var differsFromDetected = !string.IsNullOrWhiteSpace(file.DetectedDocumentType)
            && !string.Equals(currentType, file.DetectedDocumentType, StringComparison.OrdinalIgnoreCase);
        var hasManualCorrection = file.CorrectionCount > 0 || differsFromDetected;
        if (!hasManualCorrection)
            return null;

        using var scope = services.CreateScope();
        var skillRegistry = scope.ServiceProvider.GetService<ISkillRegistry>();
        var canonicalType = SkillDocumentTypeResolver.ResolveCanonicalDocumentType(skillRegistry, currentType) ?? currentType;
        return skillRegistry?.GetSkillNameForDocumentType(canonicalType) is null
            ? null
            : canonicalType;
    }
}
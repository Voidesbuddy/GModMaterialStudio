using GmodMaterialStudio.Core.Models;

namespace GmodMaterialStudio.Core.Export;

/// <summary>
/// Что и куда писать. Настройки генерации берутся из каждого элемента списка,
/// поэтому здесь только параметры самого экспорта.
/// </summary>
public sealed class ExportOptions
{
    /// <summary>
    /// Корень аддона на диске. Внутри появится <c>materials/...</c> по настройкам элемента.
    /// </summary>
    public required string AddonRoot { get; init; }

    /// <summary>Писать .vmt рядом с .vtf.</summary>
    public bool GenerateVmt { get; init; } = true;

    /// <summary>Перезаписывать существующие файлы. false — считать их пропущенными.</summary>
    public bool OverwriteExisting { get; init; } = true;

    /// <summary>Суффикс файла карты нормалей перед расширением.</summary>
    public string NormalSuffix { get; init; } = "_normal";

    /// <summary>Проверяет, что корень задан и является допустимым путём.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(AddonRoot))
        {
            return "Не задан каталог вывода.";
        }

        if (!Path.IsPathFullyQualified(AddonRoot))
        {
            return "Каталог вывода должен быть полным путём.";
        }

        if (AddonRoot.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return "Каталог вывода содержит недопустимые символы.";
        }

        if (string.IsNullOrWhiteSpace(NormalSuffix))
        {
            return "Суффикс карты нормалей не может быть пустым.";
        }

        return null;
    }
}

/// <summary>Один материал в пакете: исходный файл и его настройки.</summary>
/// <param name="SourcePath">Путь к исходному изображению.</param>
/// <param name="MaterialName">Имя материала без расширения. Оно же имя файлов.</param>
/// <param name="Settings">Настройки генерации для этого файла.</param>
public readonly record struct ExportItem(string SourcePath, string MaterialName, GenerationSettings Settings);

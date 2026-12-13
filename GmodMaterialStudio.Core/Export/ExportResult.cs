namespace GmodMaterialStudio.Core.Export;

/// <summary>
/// Что получилось с одним материалом. Ошибка не прерывает пакет: она попадает сюда,
/// а остальные файлы продолжают обрабатываться.
/// </summary>
/// <param name="SourcePath">Исходный файл.</param>
/// <param name="MaterialName">Имя материала.</param>
/// <param name="WrittenFiles">Пути записанных файлов относительно корня аддона.</param>
/// <param name="Skipped">Файл пропущен, потому что уже существует, а перезапись выключена.</param>
/// <param name="ErrorMessage">Текст ошибки или null, если всё прошло.</param>
public sealed record MaterialExportResult(
    string SourcePath,
    string MaterialName,
    IReadOnlyList<string> WrittenFiles,
    bool Skipped,
    string? ErrorMessage)
{
    public bool Success => ErrorMessage is null;

    public static MaterialExportResult Failed(string sourcePath, string materialName, string message) =>
        new(sourcePath, materialName, [], false, message);

    public static MaterialExportResult SkippedExisting(string sourcePath, string materialName) =>
        new(sourcePath, materialName, [], true, null);
}

/// <summary>Итог пакетного экспорта.</summary>
public sealed class ExportSummary
{
    public required IReadOnlyList<MaterialExportResult> Results { get; init; }

    /// <summary>Куда писали: нужен интерфейсу, чтобы предложить открыть папку.</summary>
    public required string AddonRoot { get; init; }

    public int SucceededCount => Results.Count(r => r.Success && !r.Skipped);

    public int FailedCount => Results.Count(r => !r.Success);

    public int SkippedCount => Results.Count(r => r.Skipped);

    public int TotalCount => Results.Count;

    /// <summary>Короткая строка для статуса в окне.</summary>
    public string Describe()
    {
        var text = $"Готово: записано {SucceededCount} из {TotalCount}";
        if (SkippedCount > 0)
        {
            text += $", пропущено {SkippedCount}";
        }

        if (FailedCount > 0)
        {
            text += $", ошибок {FailedCount}";
        }

        return text + ".";
    }
}

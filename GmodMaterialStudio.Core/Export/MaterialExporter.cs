using GmodMaterialStudio.Core.Models;
using GmodMaterialStudio.Core.Processing;
using GmodMaterialStudio.Core.Vmt;
using GmodMaterialStudio.Core.Vtf;
using SkiaSharp;

namespace GmodMaterialStudio.Core.Export;

/// <summary>
/// Пакетная запись материалов на диск: <c>.vtf</c> для albedo, <c>.vtf</c> для карты нормалей
/// и <c>.vmt</c>, который на них ссылается.
///
/// Ошибка на одном файле не прерывает пакет: она попадает в результат этого файла,
/// и обработка идёт дальше. Для пакета из сотни текстур это важнее, чем остановка на первой же.
/// </summary>
public static class MaterialExporter
{
    /// <summary>Записывает пакет. Прогресс сообщается и по файлам, и по стадиям внутри файла.</summary>
    public static async Task<ExportSummary> ExportAsync(
        IReadOnlyList<ExportItem> items,
        ExportOptions options,
        IProgress<ExportProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(options);

        var validation = options.Validate();
        if (validation is not null)
        {
            throw new ArgumentException(validation, nameof(options));
        }

        var results = new List<MaterialExportResult>(items.Count);

        for (var index = 0; index < items.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var item = items[index];
            var itemProgress = new ItemProgressReporter(progress, index, items.Count, item.MaterialName);

            // Тяжёлая часть (декодирование, Собель, сжатие) уходит в пул потоков,
            // иначе окно замирает на каждой текстуре.
            var result = await Task.Run(
                () => ExportOne(item, options, itemProgress, cancellationToken),
                cancellationToken).ConfigureAwait(false);

            results.Add(result);
            itemProgress.Completed(result);
        }

        progress?.Report(new ExportProgress(100, items.Count, items.Count, "Экспорт завершён"));

        return new ExportSummary { Results = results, AddonRoot = options.AddonRoot };
    }

    private static MaterialExportResult ExportOne(
        ExportItem item,
        ExportOptions options,
        ItemProgressReporter progress,
        CancellationToken cancellationToken)
    {
        var materialName = item.MaterialName;
        var written = new List<string>();

        try
        {
            var settings = item.Settings;

            var settingsError = MaterialGenerator.Validate(settings);
            if (settingsError is not null)
            {
                return MaterialExportResult.Failed(item.SourcePath, materialName, settingsError);
            }

            // Каталог для этого материала внутри аддона: <корень>/<materials/...>
            var relativeDirectory = settings.OutputDirectory
                .Replace('/', Path.DirectorySeparatorChar)
                .Trim(Path.DirectorySeparatorChar);

            var targetDirectory = Path.Combine(options.AddonRoot, relativeDirectory);
            Directory.CreateDirectory(targetDirectory);

            var baseVtfPath = Path.Combine(targetDirectory, materialName + ".vtf");
            var normalVtfPath = Path.Combine(targetDirectory, materialName + options.NormalSuffix + ".vtf");
            var vmtPath = Path.Combine(targetDirectory, materialName + ".vmt");

            if (!options.OverwriteExisting &&
                (File.Exists(baseVtfPath) || File.Exists(normalVtfPath)))
            {
                return MaterialExportResult.SkippedExisting(item.SourcePath, materialName);
            }

            progress.Report(10, "чтение исходника");
            using var source = BitmapLoader.Load(item.SourcePath);

            progress.Report(30, "генерация карт");
            using var maps = MaterialGenerator.Generate(source, settings);

            cancellationToken.ThrowIfCancellationRequested();

            // Базовая текстура: DXT1, если альфы нет, иначе DXT5.
            progress.Report(55, "сжатие albedo");
            var albedoOptions = new VtfWriteOptions
            {
                GenerateMipmaps = settings.GenerateMipmaps,
                HasAlpha = source.AlphaType != SKAlphaType.Opaque && BitmapOperations.HasTransparency(maps.Albedo, 254),
                CompressionLevel = settings.CompressionLevel,
                ForceDxt5 = settings.ForceDxt5,
                IsNormalMap = false,
            };
            VtfWriter.Write(baseVtfPath, maps.Albedo, albedoOptions);
            written.Add(Path.GetRelativePath(options.AddonRoot, baseVtfPath));

            cancellationToken.ThrowIfCancellationRequested();

            // Карта нормалей: всегда DXT5. В её альфе лежит маска бликов, и DXT1 её потеряет.
            progress.Report(75, "сжатие карты нормалей");
            var normalOptions = new VtfWriteOptions
            {
                GenerateMipmaps = settings.GenerateMipmaps,
                HasAlpha = settings.EmbedSpecularInNormalAlpha,
                CompressionLevel = settings.CompressionLevel,
                ForceDxt5 = true,
                IsNormalMap = true,
            };
            VtfWriter.Write(normalVtfPath, maps.Normal, normalOptions);
            written.Add(Path.GetRelativePath(options.AddonRoot, normalVtfPath));

            if (options.GenerateVmt && settings.GenerateVmt)
            {
                progress.Report(90, "запись .vmt");

                // Пути внутри .vmt — в формате игры, то есть с прямыми слэшами и без расширения.
                var basePath = BuildGamePath(settings.OutputDirectory, materialName);
                var bumpPath = BuildGamePath(settings.OutputDirectory, materialName + options.NormalSuffix);

                var vmt = VmtGenerator.Generate(new VmtOptions
                {
                    Shader = settings.Shader,
                    BaseTexturePath = basePath,
                    BumpMapPath = bumpPath,
                    SurfaceProp = settings.SurfaceProp,
                    HasAlpha = albedoOptions.HasAlpha,
                    GenerateEnvMap = settings.GenerateEnvMap,
                    SpecularInNormalAlpha = settings.EmbedSpecularInNormalAlpha,
                    EnvMapTint = 0.15f,
                });

                // .vmt пишется в ASCII: русские имена уже транслитерированы,
                // а не-ASCII в файле материала Source читает непредсказуемо.
                File.WriteAllText(vmtPath, vmt, System.Text.Encoding.ASCII);
                written.Add(Path.GetRelativePath(options.AddonRoot, vmtPath));
            }

            progress.Report(100, "готово");
            return new MaterialExportResult(item.SourcePath, materialName, written, false, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException
                                   or UnauthorizedAccessException
                                   or InvalidDataException
                                   or InvalidOperationException
                                   or ArgumentException
                                   or NotSupportedException)
        {
            // Текст ошибки уходит в отчёт по файлу, а не наверх: остальные файлы важнее.
            return MaterialExportResult.Failed(item.SourcePath, materialName, ex.Message);
        }
    }

    /// <summary>
    /// Путь, как его понимает движок: прямые слэши, без расширения, без префикса materials.
    ///
    /// Значения $basetexture и $bumpmap отсчитываются от папки materials, поэтому префикс
    /// materials/ в них лишний: с ним движок ищет materials/materials/... и не находит текстуру,
    /// а в игре и Hammer это выглядит как розово-чёрная клетка.
    /// Проверено на материалах установленной игры: 377 из 388 разрешаются ровно по правилу
    /// materials/&lt;значение ключа&gt;.vtf, и ни один не содержит префикса.
    /// </summary>
    private static string BuildGamePath(string outputDirectory, string materialName)
    {
        var directory = outputDirectory.Replace('\\', '/').Trim('/');

        // Каталог вида "materials" без подпапки даёт пустой путь: файлы лежат прямо в materials.
        if (directory.Equals("materials", StringComparison.OrdinalIgnoreCase))
        {
            return materialName;
        }

        const string materialsPrefix = "materials/";
        if (directory.StartsWith(materialsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            directory = directory[materialsPrefix.Length..];
        }

        return string.IsNullOrEmpty(directory) ? materialName : $"{directory}/{materialName}";
    }

    /// <summary>Переводит стадии одного файла в общий процент пакета.</summary>
    private sealed class ItemProgressReporter
    {
        private readonly IProgress<ExportProgress>? _progress;
        private readonly int _index;
        private readonly int _total;
        private readonly string _name;

        public ItemProgressReporter(IProgress<ExportProgress>? progress, int index, int total, string name)
        {
            _progress = progress;
            _index = index;
            _total = total;
            _name = name;
        }

        /// <summary>Процент внутри файла превращается в долю общего прогресса.</summary>
        public void Report(double percentInItem, string stage)
        {
            if (_progress is null || _total == 0)
            {
                return;
            }

            var overall = ((_index + (percentInItem / 100.0)) / _total) * 100.0;
            _progress.Report(new ExportProgress(overall, _index, _total, $"{_name}: {stage}"));
        }

        public void Completed(MaterialExportResult result)
        {
            if (_progress is null)
            {
                return;
            }

            var message = result switch
            {
                { Skipped: true } => $"{_name}: пропущен, файл уже есть",
                { Success: false } => $"{_name}: ошибка — {result.ErrorMessage}",
                _ => $"{_name}: записано файлов {result.WrittenFiles.Count}",
            };

            _progress.Report(new ExportProgress(
                ((_index + 1) / (double)_total) * 100.0,
                _index + 1,
                _total,
                message));
        }
    }
}

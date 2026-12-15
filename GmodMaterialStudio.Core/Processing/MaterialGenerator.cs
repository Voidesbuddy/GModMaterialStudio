using GmodMaterialStudio.Core.Models;
using SkiaSharp;

namespace GmodMaterialStudio.Core.Processing;

/// <summary>
/// Собирает все три карты материала из одного исходника. Единственное место, где известен
/// порядок шагов конвейера: ресайз, цветокоррекция, карта нормалей, карта бликов, вшивание маски.
/// </summary>
public static class MaterialGenerator
{
    /// <summary>
    /// Строит <see cref="MaterialMaps"/> по исходному изображению и настройкам.
    /// Результат в straight-альфе — именно так тексели должны лечь в VTF.
    /// Владеет результатом вызывающий код.
    /// </summary>
    public static MaterialMaps Generate(SKBitmap source, GenerationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(settings);

        // Шаг 1. Размер: Source принимает только степени двойки.
        using var sized = TextureResizer.ResizeToPowerOfTwo(source, settings.MaxTextureSize, settings.AllowUpscale);

        // Шаг 2. Карты нормалей и бликов считаются от исходной яркости, до цветокоррекции.
        // Иначе ползунок насыщенности незаметно менял бы рельеф, а он к цвету отношения не имеет.
        var normal = NormalMapGenerator.Generate(sized, settings);
        var specular = SpecularMapGenerator.Generate(sized, settings);

        try
        {
            // Шаг 3. Маска бликов уходит в альфа-канал карты нормалей, если так задано.
            if (settings.EmbedSpecularInNormalAlpha)
            {
                NormalMapGenerator.EmbedSpecularIntoAlpha(normal, specular);
            }

            // Шаг 4. Цветокоррекция albedo.
            var albedo = PixelOperations.ApplyToneAndSaturation(
                sized,
                settings.Brightness,
                settings.Contrast,
                settings.Saturation,
                settings.Gamma);

            return new MaterialMaps(albedo, normal, specular);
        }
        catch
        {
            // Если что-то упало на середине, уже созданные карты надо освободить,
            // иначе нативная память Skia останется висеть.
            normal.Dispose();
            specular.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Проверяет настройки перед генерацией. Возвращает описание проблемы или null,
    /// если всё в порядке: интерфейс показывает это до запуска пакета.
    /// </summary>
    public static string? Validate(GenerationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (settings.MaxTextureSize is not (0 or 16 or 32 or 64 or 128 or 256 or 512 or 1024 or 2048 or 4096))
        {
            return $"Недопустимый размер текстуры: {settings.MaxTextureSize}.";
        }

        if (string.IsNullOrWhiteSpace(settings.OutputDirectory))
        {
            return "Не задан каталог вывода.";
        }

        if (settings.OutputDirectory.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return "Каталог вывода содержит недопустимые символы.";
        }

        if (!SurfacePropCatalog.IsKnown(settings.SurfaceProp))
        {
            return $"Неизвестный $surfaceprop: {settings.SurfaceProp}.";
        }

        // Каталог задаёт путь и на диске внутри аддона, и в .vmt. Движок ищет текстуры только
        // внутри папки materials, поэтому каталог обязан с неё начинаться. Иначе файлы запишутся
        // туда, где игра их не найдёт, и материал окажется розово-чёрной клеткой.
        var normalized = settings.OutputDirectory.Replace('\\', '/').Trim('/');
        if (!normalized.Equals("materials", StringComparison.OrdinalIgnoreCase) &&
            !normalized.StartsWith("materials/", StringComparison.OrdinalIgnoreCase))
        {
            return $"Каталог материалов должен начинаться с materials, например materials/my_addon (сейчас: {settings.OutputDirectory}).";
        }

        return null;
    }

    /// <summary>
    /// Имя материала: оно же имя .vtf и .vmt. Приводится к нижнему регистру, пробелы и дефисы
    /// заменяются подчёркиванием, кириллица транслитерируется.
    ///
    /// Транслитерация здесь не украшение: имя файла часто русское, а Source ищет материал
    /// по строке из .vmt и с не-ASCII именами ведёт себя непредсказуемо.
    /// </summary>
    public static string NormalizeMaterialName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var builder = new System.Text.StringBuilder(name.Length);
        foreach (var ch in name.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                builder.Append(ch);
                continue;
            }

            if (ch is '_')
            {
                builder.Append(ch);
                continue;
            }

            if (CyrillicMap.TryGetValue(ch, out var latin))
            {
                builder.Append(latin);
                continue;
            }

            // Пробелы, дефисы, точки и всё остальное становятся подчёркиванием.
            builder.Append('_');
        }

        var result = builder.ToString().Trim('_');

        // Схлопываем повторы подчёркиваний: "мой  файл" не должен дать "мой__файл".
        while (result.Contains("__", StringComparison.Ordinal))
        {
            result = result.Replace("__", "_", StringComparison.Ordinal);
        }

        if (result.Length == 0)
        {
            throw new ArgumentException($"Из имени «{name}» не получилось допустимого имени материала.", nameof(name));
        }

        return result;
    }

    /// <summary>Кириллица в латиницу. Достаточно для имён файлов, точные стандарты тут не нужны.</summary>
    private static readonly Dictionary<char, string> CyrillicMap = new()
    {
        ['а'] = "a", ['б'] = "b", ['в'] = "v", ['г'] = "g", ['д'] = "d", ['е'] = "e",
        ['ё'] = "e", ['ж'] = "zh", ['з'] = "z", ['и'] = "i", ['й'] = "y", ['к'] = "k",
        ['л'] = "l", ['м'] = "m", ['н'] = "n", ['о'] = "o", ['п'] = "p", ['р'] = "r",
        ['с'] = "s", ['т'] = "t", ['у'] = "u", ['ф'] = "f", ['х'] = "h", ['ц'] = "ts",
        ['ч'] = "ch", ['ш'] = "sh", ['щ'] = "sch", ['ъ'] = string.Empty, ['ы'] = "y",
        ['ь'] = string.Empty, ['э'] = "e", ['ю'] = "yu", ['я'] = "ya",
    };
}

namespace GmodMaterialStudio.Core.Processing;

using System.IO;
using SkiaSharp;

/// <summary>
/// Единая точка чтения изображений с диска. Отдельный класс нужен потому, что SkiaSharp
/// читает не всё из заявленных форматов: на .tga <c>SKBitmap.Decode</c> возвращает null,
/// и такие файлы уходят в собственный <see cref="TgaDecoder"/>.
/// </summary>
public static class BitmapLoader
{
    /// <summary>Расширения, которые утилита берётся читать.</summary>
    private static readonly string[] SupportedExtensions =
        [".png", ".jpg", ".jpeg", ".tga", ".webp", ".bmp"];

    /// <summary>
    /// Расширения для подсказок в интерфейсе: без точек, в верхнем регистре, без повторов
    /// с точностью до регистра. Собран из того же списка, что и проверка, поэтому подсказка
    /// не может разойтись с тем, что реально читается.
    /// .jpg и .jpeg остаются оба: это разные расширения, и оба поддерживаются.
    /// </summary>
    public static IReadOnlyList<string> DisplayExtensions { get; } =
        [.. SupportedExtensions
            .Select(extension => extension.TrimStart('.').ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Поддерживается ли файл с таким расширением.</summary>
    public static bool IsSupported(string path) =>
        !string.IsNullOrWhiteSpace(path) &&
        SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Читает файл и отдаёт BGRA8888. Возвращённый объект принадлежит вызывающему коду.
    /// </summary>
    /// <exception cref="InvalidDataException">Файл повреждён или формат не поддерживается.</exception>
    public static SKBitmap Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Исходное изображение не найдено.", path);
        }

        if (!IsSupported(path))
        {
            throw new InvalidDataException($"Формат {Path.GetExtension(path)} не поддерживается.");
        }

        // TGA разбирается отдельно: Skia его не читает и молча возвращает null.
        if (string.Equals(Path.GetExtension(path), ".tga", StringComparison.OrdinalIgnoreCase))
        {
            return TgaDecoder.Decode(path);
        }

        var bitmap = SKBitmap.Decode(path)
                     ?? throw new InvalidDataException($"Не удалось прочитать изображение: {Path.GetFileName(path)}.");

        // Приводим к рабочему формату сразу, чтобы дальше об этом не думать.
        // Если конверсия сделала копию, исходный битмап освобождаем сами.
        var result = EnsureBgra8888(bitmap);
        if (!ReferenceEquals(result, bitmap))
        {
            bitmap.Dispose();
        }

        return result;
    }

    /// <summary>
    /// Гарантирует BGRA8888. Своё владение не меняет: если формат уже нужный, возвращается
    /// тот же объект и освобождать его должен тот, кто передал; иначе возвращается новая копия,
    /// а исходный битмап остаётся на вызывающем коде.
    /// </summary>
    public static SKBitmap EnsureBgra8888(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        if (bitmap.ColorType == BitmapOperations.WorkingColorType)
        {
            return bitmap;
        }

        return bitmap.Copy(BitmapOperations.WorkingColorType)
               ?? throw new InvalidDataException("Skia не смогла привести изображение к BGRA8888.");
    }
}

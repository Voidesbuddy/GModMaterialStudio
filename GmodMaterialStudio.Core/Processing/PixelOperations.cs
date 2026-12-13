using SkiaSharp;

namespace GmodMaterialStudio.Core.Processing;

/// <summary>
/// Цветокоррекция пикселей. Работает по straight-альфе: гамма, яркость и контраст
/// применяются к самому цвету, а не к домноженному на альфу значению, иначе полупрозрачные
/// участки уезжали бы от настроек, действующих на непрозрачных.
///
/// Три из четырёх операций — это функция одной переменной, поэтому они считаются заранее
/// в таблицу на 256 значений. На текстуре 2048x2048 это экономит десятки миллионов операций
/// возведения в степень при пакетном экспорте.
/// </summary>
public static class PixelOperations
{
    /// <summary>
    /// Применяет гамму, яркость, контраст и насыщенность. Возвращает новый битмап в straight-альфе.
    /// </summary>
    public static SKBitmap ApplyToneAndSaturation(
        SKBitmap source,
        float brightness,
        float contrast,
        float saturation,
        float gamma)
    {
        ArgumentNullException.ThrowIfNull(source);

        var straight = BitmapOperations.ToStraight(source);
        if (IsIdentity(brightness, contrast, saturation, gamma))
        {
            return straight;
        }

        var lookup = BuildToneLookup(brightness, contrast, gamma);

        unsafe
        {
            var pixels = straight.GetPixels(out var length);
            var width = straight.Width;
            var height = straight.Height;
            var rowBytes = straight.RowBytes;

            if (length < (width * 4 * (height - 1)) + (width * 4))
            {
                straight.Dispose();
                throw new InvalidOperationException("Буфер пикселей короче ожидаемого.");
            }

            var applySaturation = Math.Abs(saturation - 1.0f) > 0.0001f;

            for (var y = 0; y < height; y++)
            {
                var row = (byte*)pixels.ToPointer() + (y * rowBytes);
                for (var x = 0; x < width; x++)
                {
                    var offset = x * 4;
                    var alpha = row[offset + 3];

                    // Полностью прозрачный пиксель цвета не имеет, трогать нечего.
                    if (alpha == 0)
                    {
                        continue;
                    }

                    // straight-данные: каналы уже не домножены на альфу, читаем как есть.
                    var b = lookup[row[offset]];
                    var g = lookup[row[offset + 1]];
                    var r = lookup[row[offset + 2]];

                    if (applySaturation)
                    {
                        // Насыщенность — единственная операция, которая смешивает каналы,
                        // поэтому в таблицу она не попадает.
                        var luma = (0.2126f * r) + (0.7152f * g) + (0.0722f * b);
                        r = Clamp(luma + ((r - luma) * saturation));
                        g = Clamp(luma + ((g - luma) * saturation));
                        b = Clamp(luma + ((b - luma) * saturation));
                    }

                    row[offset] = b;
                    row[offset + 1] = g;
                    row[offset + 2] = r;
                }
            }
        }

        return straight;
    }

    /// <summary>
    /// Считает таблицу преобразования «значение канала → значение канала».
    /// Порядок как в фоторедакторах: сначала гамма, потом яркость, потом контраст.
    /// </summary>
    private static byte[] BuildToneLookup(float brightness, float contrast, float gamma)
    {
        var lookup = new byte[256];
        var applyGamma = gamma > 0.001f && Math.Abs(gamma - 1.0f) > 0.0001f;

        for (var i = 0; i < 256; i++)
        {
            var value = i / 255.0;

            if (applyGamma)
            {
                // gamma > 1 осветляет: 1/gamma как показатель степени.
                value = Math.Pow(value, 1.0 / gamma);
            }

            value *= brightness;

            // Контраст вокруг середины диапазона, а не вокруг нуля.
            value = ((value - 0.5) * contrast) + 0.5;

            lookup[i] = (byte)Math.Clamp(Math.Round(value * 255.0), 0, 255);
        }

        return lookup;
    }

    private static bool IsIdentity(float brightness, float contrast, float saturation, float gamma) =>
        Math.Abs(brightness - 1.0f) < 0.0001f &&
        Math.Abs(contrast - 1.0f) < 0.0001f &&
        Math.Abs(saturation - 1.0f) < 0.0001f &&
        Math.Abs(gamma - 1.0f) < 0.0001f;

    private static byte Clamp(float value) => (byte)Math.Clamp(MathF.Round(value), 0f, 255f);

    /// <summary>
    /// Вытаскивает яркость в отдельный массив. Нужна и Собелю, и карте бликов:
    /// обе работают с рельефом, а не с цветом.
    /// </summary>
    public static byte[] ExtractLuma(SKBitmap source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var luma = new byte[source.Width * source.Height];

        unsafe
        {
            var pixels = source.GetPixels(out _);
            var rowBytes = source.RowBytes;

            for (var y = 0; y < source.Height; y++)
            {
                var row = (byte*)pixels.ToPointer() + (y * rowBytes);
                var target = y * source.Width;

                for (var x = 0; x < source.Width; x++)
                {
                    var offset = x * 4;
                    // Веса Rec. 709: глаз чувствительнее к зелёному, чем к синему.
                    luma[target + x] = (byte)((0.2126f * row[offset + 2]) +
                                              (0.7152f * row[offset + 1]) +
                                              (0.0722f * row[offset]));
                }
            }
        }

        return luma;
    }

    /// <summary>Создаёт битмап в straight-альфе и заполняет его из массива оттенков серого.</summary>
    public static SKBitmap FromLuma(byte[] luma, int width, int height, byte alpha = 255)
    {
        ArgumentNullException.ThrowIfNull(luma);

        if (luma.Length < width * height)
        {
            throw new ArgumentException("Массив яркости короче изображения.", nameof(luma));
        }

        var bitmap = new SKBitmap(new SKImageInfo(width, height, BitmapOperations.WorkingColorType, SKAlphaType.Unpremul));

        unsafe
        {
            var pixels = bitmap.GetPixels(out _);
            var rowBytes = bitmap.RowBytes;

            for (var y = 0; y < height; y++)
            {
                var row = (byte*)pixels.ToPointer() + (y * rowBytes);
                var source = y * width;

                for (var x = 0; x < width; x++)
                {
                    var value = luma[source + x];
                    var offset = x * 4;
                    row[offset] = value;
                    row[offset + 1] = value;
                    row[offset + 2] = value;
                    row[offset + 3] = alpha;
                }
            }
        }

        return bitmap;
    }
}

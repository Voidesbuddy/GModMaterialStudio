namespace GmodMaterialStudio.Core.Processing;

using SkiaSharp;

/// <summary>
/// Приведение размера к степени двойки. Здесь только геометрия;
/// цветокоррекция и генерация карт лежат в соседних классах.
/// </summary>
public static class TextureResizer
{
    /// <summary>Допустимые стороны текстуры. Source не любит ничего другого, кроме степеней двойки.</summary>
    private static readonly int[] PowerOfTwoSizes = [16, 32, 64, 128, 256, 512, 1024, 2048, 4096];

    /// <summary>Ближайшая степень двойки снизу: для 700 вернёт 512, для 512 вернёт 512.</summary>
    public static int NearestPowerOfTwoDown(int value)
    {
        var result = PowerOfTwoSizes[0];
        foreach (var size in PowerOfTwoSizes)
        {
            if (size <= value)
            {
                result = size;
            }
        }

        return result;
    }

    /// <summary>Ближайшая степень двойки в любую сторону: для 700 вернёт 512, для 900 вернёт 1024.</summary>
    public static int NearestPowerOfTwo(int value)
    {
        var best = PowerOfTwoSizes[0];
        var bestDelta = Math.Abs(value - best);

        foreach (var size in PowerOfTwoSizes)
        {
            var delta = Math.Abs(value - size);
            if (delta < bestDelta)
            {
                best = size;
                bestDelta = delta;
            }
        }

        return best;
    }

    /// <summary>
    /// Размер, к которому надо привести картинку. Итог всегда степень двойки и никогда не больше <paramref name="maxSize"/>.
    /// Квадрат не навязывается: у неквадратной текстуры стороны считаются независимо,
    /// иначе пришлось бы обрезать изображение.
    /// </summary>
    /// <param name="allowUpscale">
    /// false — сторона только уменьшается (700 → 512, 300 → 256);
    /// true — допускается увеличение до ближайшей степени двойки (700 → 1024, 300 → 512).
    /// </param>
    public static SKSizeI CalculateTargetSize(int width, int height, int maxSize, bool allowUpscale)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Изображение нулевого размера.");
        }

        var cap = maxSize > 0 ? NearestPowerOfTwoDown(maxSize) : PowerOfTwoSizes[^1];
        var targetW = ToPowerOfTwo(width, cap, allowUpscale);
        var targetH = ToPowerOfTwo(height, cap, allowUpscale);

        return new SKSizeI(targetW, targetH);
    }

    private static int ToPowerOfTwo(int value, int cap, bool allowUpscale)
    {
        // Неквадратную картинку нельзя вписать в cap одной стороной: 4096x256 при cap 2048
        // обязана стать 2048x256, иначе пропорции разъезжаются. Сторона 256 уже степень двойки,
        // поэтому она и остаётся собой.
        var scale = Math.Min(1.0, (double)cap / Math.Max(value, 1));
        var scaled = value * scale;

        var rounded = scale < 1.0
            ? NearestPowerOfTwoDown((int)Math.Round(scaled))
            : allowUpscale
                ? NearestPowerOfTwo((int)Math.Round(scaled))
                : NearestPowerOfTwoDown((int)Math.Round(scaled));

        // Ниже 16 px текстура бессмысленна, выше cap ресайз не идёт.
        return Math.Clamp(rounded, PowerOfTwoSizes[0], cap);
    }

    /// <summary>
    /// Приводит изображение к степени двойки. Отдаёт новый битмап; если размер уже подходящий,
    /// возвращается копия, а не тот же объект — вызывающий код всегда владеет своим результатом.
    /// </summary>
    public static SKBitmap ResizeToPowerOfTwo(SKBitmap source, int maxSize, bool allowUpscale)
    {
        ArgumentNullException.ThrowIfNull(source);

        var target = CalculateTargetSize(source.Width, source.Height, maxSize, allowUpscale);
        if (target.Width == source.Width && target.Height == source.Height)
        {
            return BitmapOperations.Copy(source);
        }

        return BitmapOperations.ResizeTo(source, target.Width, target.Height);
    }

    /// <summary>
    /// Уменьшенная копия для списка слева. Пропорции сохраняются, ни одна сторона не больше <paramref name="maxSide"/>.
    /// </summary>
    public static SKBitmap CreateThumbnail(SKBitmap source, int maxSide = 96)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSide);

        var scale = Math.Min(1.0, (double)maxSide / Math.Max(source.Width, source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));

        return BitmapOperations.ResizeTo(source, width, height);
    }
}

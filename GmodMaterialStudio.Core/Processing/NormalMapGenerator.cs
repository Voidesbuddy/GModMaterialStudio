using GmodMaterialStudio.Core.Models;
using SkiaSharp;

namespace GmodMaterialStudio.Core.Processing;

/// <summary>
/// Генерация карты нормалей из яркости исходной текстуры.
///
/// Порядок шагов: сглаживание -> яркость -> оператор Собеля -> упаковка вектора в RGB.
/// Высота берётся из яркости, поэтому рельеф получается там, где на текстуре есть перепады
/// света и тени, а не там, где меняется цвет: швы между одинаково светлыми, но разными
/// по цвету участками нормалей не создают.
/// </summary>
public static class NormalMapGenerator
{
    /// <summary>
    /// Нормировка градиента Собеля. Полный размах ядра — 4 * 255, то есть 1020;
    /// после деления градиент лежит в диапазоне примерно [-1, 1] и умножается на силу рельефа.
    /// </summary>
    private const float SobelNormalization = 4f * 255f;

    /// <summary>
    /// Строит карту нормалей. Результат в straight-альфе: RGB — сам вектор нормали,
    /// альфа пока непрозрачная, маска бликов вшивается отдельным шагом.
    /// </summary>
    /// <param name="source">Уже приведённая к степени двойки текстура.</param>
    /// <param name="settings">Сила рельефа, сглаживание, инверсия зелёного, мелкая детализация.</param>
    public static SKBitmap Generate(SKBitmap source, GenerationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(settings);

        // Шаг 1. Сглаживание. Делается до Собеля: на фотографиях он иначе превращает
        // шум сенсора в рельеф, которого в материале нет.
        using var straight = BitmapOperations.ToStraight(source);
        using var gray = BitmapOperations.ToGrayscale(straight);
        using var blurred = BitmapOperations.ToBlurred(gray, settings.NormalSmoothing);

        var width = source.Width;
        var height = source.Height;
        var levels = PixelOperations.ExtractLuma(blurred);

        // Шаг 2. Мелкая детализация: нерезкое маскирование по высоте, поднимает частоты,
        // которые съело сглаживание.
        if (settings.AddFineDetail)
        {
            var baseLuma = PixelOperations.ExtractLuma(gray);
            for (var i = 0; i < levels.Length; i++)
            {
                var detail = levels[i] - baseLuma[i];
                levels[i] = (byte)Math.Clamp(levels[i] + detail, 0, 255);
            }
        }

        var strength = Math.Max(0.01f, settings.NormalStrength);
        var bitmap = new SKBitmap(new SKImageInfo(width, height, BitmapOperations.WorkingColorType, SKAlphaType.Unpremul));

        unsafe
        {
            var pixels = bitmap.GetPixels(out _);
            var rowBytes = bitmap.RowBytes;

            for (var y = 0; y < height; y++)
            {
                var row = (byte*)pixels.ToPointer() + (y * rowBytes);
                for (var x = 0; x < width; x++)
                {
                    // Обёртка по краям, а не зажим: материалы Source почти всегда тайлятся,
                    // и на стыке не должно быть видимого шва из плоских нормалей.
                    var left = (x - 1 + width) % width;
                    var right = (x + 1) % width;
                    var up = (y - 1 + height) % height;
                    var down = (y + 1) % height;

                    var topLeft = levels[(up * width) + left];
                    var top = levels[(up * width) + x];
                    var topRight = levels[(up * width) + right];
                    var midLeft = levels[(y * width) + left];
                    var midRight = levels[(y * width) + right];
                    var bottomLeft = levels[(down * width) + left];
                    var bottom = levels[(down * width) + x];
                    var bottomRight = levels[(down * width) + right];

                    var gx = (topRight + (2 * midRight) + bottomRight) - (topLeft + (2 * midLeft) + bottomLeft);
                    var gy = (bottomLeft + (2 * bottom) + bottomRight) - (topLeft + (2 * top) + topRight);

                    // Знак минус: вектор нормали направлен против градиента яркости,
                    // то есть в сторону роста высоты.
                    var nx = -gx / SobelNormalization * strength;
                    var ny = -gy / SobelNormalization * strength;

                    // Инверсия зелёного канала: у Source зелёный смотрит вниз,
                    // у большинства генераторов высот — вверх.
                    if (settings.FlipNormalGreen)
                    {
                        ny = -ny;
                    }

                    const float nz = 1f;
                    var length = MathF.Sqrt((nx * nx) + (ny * ny) + (nz * nz));

                    // Раскладка BGRA и вектор (X, Y, Z) = (R, G, B):
                    // синий канал несёт Z, зелёный — Y, красный — X.
                    var offset = x * 4;
                    row[offset] = Pack(nz / length);
                    row[offset + 1] = Pack(ny / length);
                    row[offset + 2] = Pack(nx / length);
                    row[offset + 3] = 255;
                }
            }
        }

        return bitmap;
    }

    /// <summary>
    /// Вшивает маску бликов в альфа-канал карты нормалей. Это то, что читает
    /// <c>$normalmapalphaenvmapmask "1"</c>: одна текстура вместо двух.
    /// </summary>
    public static void EmbedSpecularIntoAlpha(SKBitmap normal, SKBitmap specular)
    {
        ArgumentNullException.ThrowIfNull(normal);
        ArgumentNullException.ThrowIfNull(specular);

        if (normal.Width != specular.Width || normal.Height != specular.Height)
        {
            throw new ArgumentException("Карта нормалей и маска бликов должны совпадать по размеру.");
        }

        unsafe
        {
            var normalPixels = normal.GetPixels(out _);
            var specularPixels = specular.GetPixels(out _);
            var normalRowBytes = normal.RowBytes;
            var specularRowBytes = specular.RowBytes;

            for (var y = 0; y < normal.Height; y++)
            {
                var normalRow = (byte*)normalPixels.ToPointer() + (y * normalRowBytes);
                var specularRow = (byte*)specularPixels.ToPointer() + (y * specularRowBytes);

                for (var x = 0; x < normal.Width; x++)
                {
                    // Берём красный канал: маска бликов хранится серой, каналы равны.
                    // ВАЖНО: цвет нормали не домножается на альфу, иначе вектор поедет.
                    normalRow[(x * 4) + 3] = specularRow[x * 4];
                }
            }
        }
    }

    /// <summary>Упаковка составляющей вектора из [-1, 1] в байт [0, 255].</summary>
    private static byte Pack(float unit) =>
        (byte)Math.Clamp(MathF.Round(((unit * 0.5f) + 0.5f) * 255f), 0f, 255f);
}

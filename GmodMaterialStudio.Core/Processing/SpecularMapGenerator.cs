namespace GmodMaterialStudio.Core.Processing;

using GmodMaterialStudio.Core.Models;
using SkiaSharp;

/// <summary>
/// Генерация карты бликов (specular / roughness) из яркости текстуры.
///
/// Логика простая и предсказуемая: светлые участки считаются глянцевыми, тёмные — матовыми.
/// Для roughness-карт, где всё наоборот, есть инверсия, и она применяется к яркости до
/// уровней: так «шероховатость» и «глянец» настраиваются одними и теми же ползунками.
/// </summary>
public static class SpecularMapGenerator
{
    public static SKBitmap Generate(SKBitmap source, GenerationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(settings);

        using var straight = BitmapOperations.ToStraight(source);
        using var gray = BitmapOperations.ToGrayscale(straight);

        var width = source.Width;
        var height = source.Height;
        var luma = PixelOperations.ExtractLuma(gray);

        var brightness = settings.SpecularBrightness;
        var contrast = settings.SpecularContrast;

        for (var i = 0; i < luma.Length; i++)
        {
            // Инверсия идёт первой: уровни должны работать уже с той полярностью,
            // которую увидит движок.
            var value = settings.InvertSpecular
                ? 255f - luma[i]
                : luma[i];

            // Уровни вокруг середины диапазона, затем общая яркость.
            var normalized = (value / 255f - 0.5f) * contrast + 0.5f;
            normalized *= brightness;

            luma[i] = (byte)Math.Clamp(MathF.Round(normalized * 255f), 0f, 255f);
        }

        // Альфа непрозрачная: маска бликов читается по цвету, а в альфу карты нормалей
        // её переносит отдельный шаг.
        return PixelOperations.FromLuma(luma, width, height);
    }
}

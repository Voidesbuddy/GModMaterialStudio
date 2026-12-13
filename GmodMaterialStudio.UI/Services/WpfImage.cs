namespace GmodMaterialStudio.UI.Services;

using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

/// <summary>
/// Мост между пикселями Skia и WPF. Skia про WPF ничего не знает,
/// поэтому конверсия живёт на стороне UI, а не в Core.
///
/// Раскладка BGRA8888 у Skia совпадает с WPF побайтово, поэтому перестановки каналов
/// не требуется. Разница только в смысле альфы: у Skia по умолчанию premultiplied,
/// а WPF различает Pbgra32 (premultiplied) и Bgra32 (straight). Формат выбирается
/// по AlphaType битмапа, иначе полупрозрачные пиксели потемнеют или посветлеют.
/// </summary>
public static class WpfImage
{
    /// <summary>
    /// Копирует пиксели в BitmapSource. Буфер копируется в управляемый массив,
    /// поэтому исходный SKBitmap можно освобождать сразу после вызова.
    /// Все возвращаемые BitmapSource заморожены и безопасны для передачи между потоками.
    /// </summary>
    public static BitmapSource ToBitmapSource(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        var width = bitmap.Width;
        var height = bitmap.Height;
        var address = bitmap.GetPixels(out var length);

        // Значимая часть строки без хвоста выравнивания.
        var payload = width * 4;
        var rowBytes = bitmap.RowBytes;

        if (length < ((payload * (height - 1)) + payload))
        {
            throw new InvalidOperationException("Буфер пикселей короче ожидаемого.");
        }

        var buffer = new byte[payload * height];
        for (var y = 0; y < height; y++)
        {
            // Копируем строку целиком, обрезая выравнивание.
            Marshal.Copy(address + (y * rowBytes), buffer, y * payload, payload);
        }

        var format = bitmap.AlphaType == SKAlphaType.Premul
            ? PixelFormats.Pbgra32
            : PixelFormats.Bgra32;

        var source = BitmapSource.Create(width, height, 96, 96, format, palette: null, buffer, payload);
        source.Freeze();
        return source;
    }

    /// <summary>
    /// Декодирует PNG из памяти. Поток живёт внутри, поэтому BitmapImage получается замороженным
    /// и не держит ни файл с диска, ни нативный буфер Skia.
    /// </summary>
    public static BitmapSource FromPngBytes(byte[] pngBytes)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);

        using var stream = new MemoryStream(pngBytes);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();

        return bitmap;
    }
}

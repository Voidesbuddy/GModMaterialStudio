namespace GmodMaterialStudio.Core.Processing;

using SkiaSharp;

/// <summary>
/// Общие операции над <see cref="SKBitmap"/>. Конвейер везде работает в BGRA8888:
/// этот формат нативно совпадает с раскладкой памяти WPF и его же ждёт BCnEncoder,
/// поэтому перестановки каналов при выводе не требуется.
///
/// Копирование и проверка альфы идут через указатель на пиксели напрямую: Skia не отдаёт
/// управляемый массив, а лишняя копия целой текстуры 2048x2048 это 16 МБ на ровном месте.
/// </summary>
public static class BitmapOperations
{
    /// <summary>Порядок каналов и альфа, в которых работает весь конвейер.</summary>
    public const SKColorType WorkingColorType = SKColorType.Bgra8888;

    /// <summary>Байт на пиксель в рабочем формате.</summary>
    private const int BytesPerPixel = 4;

    private static readonly SKSamplingOptions LinearSampling =
        new(SKFilterMode.Linear, SKMipmapMode.Linear);

    /// <summary>
    /// Создаёт пустой битмап нужного размера. Альфа premultiplied — так устроена Skia внутри,
    /// и это же соответствует WPF-формату Pbgra32.
    /// </summary>
    public static SKBitmap Create(int width, int height, SKAlphaType alphaType = SKAlphaType.Premul) =>
        new(new SKImageInfo(width, height, WorkingColorType, alphaType));

    /// <summary>
    /// Копия в рабочем формате. Если исходник уже BGRA8888, копирование идёт напрямую,
    /// минуя цветовую конверсию Skia.
    /// </summary>
    public static SKBitmap Copy(SKBitmap source)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (source.ColorType == WorkingColorType)
        {
            var direct = Create(source.Width, source.Height, source.AlphaType);
            CopyPixels(source, direct);
            return direct;
        }

        return source.Copy(WorkingColorType)
               ?? throw new InvalidOperationException("Skia не смогла привести изображение к BGRA8888.");
    }

    /// <summary>
    /// Копирует пиксели из одного битмапа в другой. Строка копируется целиком по элементам
    /// по 4 байта, поэтому выравнивание хвоста строки у Skia учитывается само и
    /// испортить соседние байты нечем.
    /// </summary>
    public static unsafe void CopyPixels(SKBitmap source, SKBitmap target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        if (source.Width != target.Width || source.Height != target.Height)
        {
            throw new ArgumentException($"Размеры не совпадают: {source.Width}x{source.Height} и {target.Width}x{target.Height}.");
        }

        var sourcePixels = source.GetPixels(out var sourceLength);
        var targetPixels = target.GetPixels(out var targetLength);

        // Значимая часть строки: 4 байта на пиксель. Хвост выравнивания в неё не входит.
        var payload = source.Width * BytesPerPixel;
        var sourceRowBytes = source.RowBytes;
        var targetRowBytes = target.RowBytes;

        var required = (payload * (source.Height - 1)) + payload;
        if (sourceLength < required || targetLength < required)
        {
            throw new InvalidOperationException("Буфер пикселей короче ожидаемого.");
        }

        for (var y = 0; y < source.Height; y++)
        {
            var from = new Span<byte>((byte*)sourcePixels.ToPointer() + (y * sourceRowBytes), payload);
            var to = new Span<byte>((byte*)targetPixels.ToPointer() + (y * targetRowBytes), payload);

            from.CopyTo(to);
        }
    }

    /// <summary>
    /// Есть ли в изображении прозрачные пиксели. Если альфа заявлена как непрозрачная,
    /// проверять нечего — это экономит полный проход по пикселям на больших текстурах.
    /// </summary>
    public static unsafe bool HasTransparency(SKBitmap bitmap, byte threshold = 255)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        if (bitmap.AlphaType == SKAlphaType.Opaque)
        {
            return false;
        }

        var pixels = bitmap.GetPixels(out var length);
        var payload = bitmap.Width * BytesPerPixel;
        var rowBytes = bitmap.RowBytes;

        if (length < (payload * (bitmap.Height - 1)) + payload)
        {
            throw new InvalidOperationException("Буфер пикселей короче ожидаемого.");
        }

        for (var y = 0; y < bitmap.Height; y++)
        {
            var row = (byte*)pixels.ToPointer() + (y * rowBytes);
            for (var x = 0; x < bitmap.Width; x++)
            {
                // Альфа лежит четвёртым байтом пикселя BGRA.
                if (row[(x * BytesPerPixel) + 3] < threshold)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Переводит в оттенки серого через цветовую матрицу по стандартным весам яркости (Rec. 709).
    /// </summary>
    public static SKBitmap ToGrayscale(SKBitmap source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var target = Create(source.Width, source.Height, source.AlphaType);
        using var canvas = new SKCanvas(target);
        using var paint = new SKPaint { IsAntialias = false };

        paint.ColorFilter = SKColorFilter.CreateColorMatrix(new float[]
        {
            0.2126f, 0.7152f, 0.0722f, 0, 0,
            0.2126f, 0.7152f, 0.0722f, 0, 0,
            0.2126f, 0.7152f, 0.0722f, 0, 0,
            0,       0,       0,       1, 0,
        });

        canvas.DrawBitmap(source, 0, 0, paint);
        return target;
    }

    /// <summary>Размытие по всему изображению. Основа сглаживания перед Собелем.</summary>
    public static SKBitmap ToBlurred(SKBitmap source, float sigma)
    {
        ArgumentNullException.ThrowIfNull(source);

        var target = Create(source.Width, source.Height, source.AlphaType);

        if (sigma <= 0.01f)
        {
            CopyPixels(source, target);
            return target;
        }

        using var canvas = new SKCanvas(target);
        using var paint = new SKPaint { IsAntialias = false };

        // Clamp по краям, иначе на границе текстуры вылезет прозрачная кайма.
        paint.ImageFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
        canvas.DrawBitmap(source, 0, 0, paint);
        return target;
    }

    /// <summary>Ресайз битмапа целиком.</summary>
    public static SKBitmap ResizeTo(SKBitmap source, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(source);

        var info = new SKImageInfo(width, height, WorkingColorType, source.AlphaType);
        return source.Resize(info, LinearSampling)
               ?? throw new InvalidOperationException($"Не удалось изменить размер до {width}x{height}.");
    }

    /// <summary>
    /// Переводит изображение между straight и premultiplied альфой.
    ///
    /// Нужно потому, что требования разные: Skia корректно масштабирует и размывает только
    /// premultiplied данные, а VTF хранит тексели как есть, и Source ожидает там straight-альфу.
    /// Если записать premultiplied, у карты нормалей цвет окажется домножен на маску бликов
    /// и нормали поедут, а у albedo с альфой потемнеют полупрозрачные края.
    ///
    /// Режим наложения Src, а не SrcOver: нужна конверсия формата, а не композиция.
    /// </summary>
    public static SKBitmap ConvertAlphaType(SKBitmap source, SKAlphaType targetAlphaType)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (source.AlphaType == targetAlphaType)
        {
            return Copy(source);
        }

        var target = new SKBitmap(new SKImageInfo(source.Width, source.Height, WorkingColorType, targetAlphaType));
        using var canvas = new SKCanvas(target);
        using var paint = new SKPaint { BlendMode = SKBlendMode.Src, IsAntialias = false };

        canvas.DrawBitmap(source, 0, 0, paint);
        return target;
    }

    /// <summary>Приводит к straight-альфе: именно в таком виде тексели уходят в VTF.</summary>
    public static SKBitmap ToStraight(SKBitmap source) => ConvertAlphaType(source, SKAlphaType.Unpremul);

    /// <summary>Приводит к premultiplied-альфе: в таком виде Skia масштабирует и размывает.</summary>
    public static SKBitmap ToPremultiplied(SKBitmap source) => ConvertAlphaType(source, SKAlphaType.Premul);
}

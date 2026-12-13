using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using GmodMaterialStudio.Core.Processing;
using SkiaSharp;

namespace GmodMaterialStudio.Core.Vtf;

/// <summary>
/// Что и как писать в VTF.
/// </summary>
public sealed class VtfWriteOptions
{
    /// <summary>Строить цепочку мипмапов. Без неё текстура мерцает вдали.</summary>
    public bool GenerateMipmaps { get; init; } = true;

    /// <summary>
    /// В текстуре есть осмысленная альфа. Вместе с <see cref="ForceDxt5"/> выбирает DXT5.
    /// Для карты нормалей ставится true, если в альфе лежит маска бликов.
    /// </summary>
    public bool HasAlpha { get; init; }

    /// <summary>Писать DXT5 даже без альфы. Нужно картам нормалей: DXT1 потерял бы маску в альфе.</summary>
    public bool ForceDxt5 { get; init; }

    /// <summary>Это карта нормалей: выставляется флаг NORMAL и масштаб рельефа.</summary>
    public bool IsNormalMap { get; init; }

    /// <summary>0 — быстро, 1 — сбалансированно, 2 — максимальное качество.</summary>
    public int CompressionLevel { get; init; } = 1;
}

/// <summary>
/// Запись текстуры в формат VTF 7.4.
///
/// Раскладка файла: заголовок 80 байт, затем сжатые мип-уровни от меньшего к большему.
/// Порядок «от 1x1 к полному размеру» задан движком и описан в SDK; перепутать его —
/// значит получить в игре кашу из пикселей вместо текстуры.
///
/// Пиксели берутся в straight-альфе: VTF хранит тексели как есть, а premultiplied
/// исказил бы и полупрозрачные края, и вектор нормали, домножив его на маску бликов.
/// </summary>
public static class VtfWriter
{
    /// <summary>Пишет VTF по указанному пути, перезаписывая существующий файл.</summary>
    public static void Write(string path, SKBitmap bitmap, VtfWriteOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var stream = File.Create(path);
        Write(stream, bitmap, options);
    }

    /// <summary>Пишет VTF в поток. Поток не закрывается.</summary>
    public static void Write(Stream stream, SKBitmap bitmap, VtfWriteOptions options)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(bitmap);
        ArgumentNullException.ThrowIfNull(options);

        if (bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            throw new InvalidDataException("Пустое изображение.");
        }

        // DXT5 нужен карте нормалей и текстуре с альфой; иначе хватает DXT1 вдвое меньшего размера.
        var useDxt5 = options.ForceDxt5 || options.HasAlpha || options.IsNormalMap;
        var imageFormat = useDxt5 ? VtfFormat.ImageFormatDxt5 : VtfFormat.ImageFormatDxt1;
        var compressionFormat = useDxt5 ? CompressionFormat.Bc3 : CompressionFormat.Bc1;

        using var straight = BitmapOperations.ToStraight(bitmap);

        var mipCount = options.GenerateMipmaps
            ? VtfFormat.MipCount(straight.Width, straight.Height)
            : 1;

        var encodedMips = EncodeMipChain(straight, mipCount, compressionFormat, options.CompressionLevel);

        // Уменьшенная копия нужна движку для предпросмотра и для отражений на большом удалении.
        // Она всегда DXT1: экономить здесь нечего, а формат предписан.
        var (lowResWidth, lowResHeight) = VtfFormat.LowResSize(straight.Width, straight.Height);
        var lowResData = EncodeLowRes(straight, lowResWidth, lowResHeight, options.CompressionLevel);

        var reflectivity = CalculateReflectivity(straight);

        // Два ресурса: уменьшенная копия и основное изображение. Порядок записей в словаре —
        // по возрастанию числового значения метки, то есть 0x01, затем 0x30.
        const int resourceCount = 2;
        var headerSize = VtfFormat.HeaderSize(resourceCount);
        var lowResOffset = headerSize;
        var imageOffset = headerSize + lowResData.Length;

        WriteHeader(
            stream,
            imageFormat,
            (ushort)straight.Width,
            (ushort)straight.Height,
            (byte)mipCount,
            (ushort)lowResWidth,
            (ushort)lowResHeight,
            headerSize,
            options,
            useDxt5,
            reflectivity);

        WriteResourceTable(stream, lowResOffset, imageOffset);

        // Данные идут сразу за заголовком: сначала уменьшенная копия, затем мипмапы.
        stream.Write(lowResData);

        // В файле мипмапы идут от 1x1 к полному размеру, а кодировались они от полного к меньшему.
        for (var i = encodedMips.Count - 1; i >= 0; i--)
        {
            stream.Write(encodedMips[i]);
        }
    }

    /// <summary>
    /// Кодирует уменьшенную копию в DXT1. Она не участвует в мип-цепочке и живёт отдельно.
    /// </summary>
    private static byte[] EncodeLowRes(SKBitmap source, int width, int height, int compressionLevel)
    {
        using var scaled = width == source.Width && height == source.Height
            ? BitmapOperations.Copy(source)
            : BitmapOperations.ResizeTo(source, width, height);

        var encoder = new BcEncoder(CompressionFormat.Bc1);
        encoder.OutputOptions.GenerateMipMaps = false;
        encoder.OutputOptions.Quality = compressionLevel switch
        {
            <= 0 => CompressionQuality.Fast,
            >= 2 => CompressionQuality.BestQuality,
            _ => CompressionQuality.Balanced,
        };

        var packed = PackTightly(scaled);
        var encoded = encoder.EncodeToRawBytes(
            packed,
            scaled.Width,
            scaled.Height,
            PixelFormat.Bgra32,
            0,
            out var mipWidth,
            out var mipHeight);

        var expected = VtfFormat.MipSizeInBytes(VtfFormat.ImageFormatDxt1, mipWidth, mipHeight);
        if (encoded.Length != expected)
        {
            throw new InvalidOperationException(
                $"Уменьшенная копия сжата в {encoded.Length} байт, ожидалось {expected} для {mipWidth}x{mipHeight}.");
        }

        return encoded;
    }

    /// <summary>
    /// Кодирует цепочку мипмапов. Каждый уровень уменьшается средствами Skia, а не кодировщика:
    /// фильтрация Lanczos даёт меньше артефактов, чем простое усреднение блоков.
    /// </summary>
    private static List<byte[]> EncodeMipChain(
        SKBitmap source,
        int mipCount,
        CompressionFormat format,
        int compressionLevel)
    {
        var encoder = new BcEncoder(format);

        // Мипмапы строим сами, поэтому кодировщик не должен генерировать свою цепочку.
        encoder.OutputOptions.GenerateMipMaps = false;
        encoder.OutputOptions.Quality = compressionLevel switch
        {
            <= 0 => CompressionQuality.Fast,
            >= 2 => CompressionQuality.BestQuality,
            _ => CompressionQuality.Balanced,
        };

        var result = new List<byte[]>(mipCount);
        var blockBytes = VtfFormat.BlockBytes(
            format == CompressionFormat.Bc3 ? VtfFormat.ImageFormatDxt5 : VtfFormat.ImageFormatDxt1);

        var current = BitmapOperations.Copy(source);
        try
        {
            for (var level = 0; level < mipCount; level++)
            {
                if (level > 0)
                {
                    // Каждый следующий уровень — половина предыдущего, но не меньше одного пикселя.
                    var nextWidth = Math.Max(1, current.Width / 2);
                    var nextHeight = Math.Max(1, current.Height / 2);
                    var scaled = BitmapOperations.ResizeTo(current, nextWidth, nextHeight);
                    current.Dispose();
                    current = scaled;
                }

                result.Add(EncodeLevel(encoder, current, blockBytes, level));
            }
        }
        finally
        {
            current.Dispose();
        }

        return result;
    }

    /// <summary>Кодирует один уровень и сверяет размер с ожидаемым: это ловит ошибку в расчёте.</summary>
    private static byte[] EncodeLevel(BcEncoder encoder, SKBitmap bitmap, int blockBytes, int level)
    {
        var packed = PackTightly(bitmap);

        var encoded = encoder.EncodeToRawBytes(
            packed,
            bitmap.Width,
            bitmap.Height,
            PixelFormat.Bgra32,
            0,
            out var mipWidth,
            out var mipHeight);

        var expected = VtfFormat.MipSizeInBytes(
            blockBytes == 16 ? VtfFormat.ImageFormatDxt5 : VtfFormat.ImageFormatDxt1,
            mipWidth,
            mipHeight);

        if (encoded.Length != expected)
        {
            throw new InvalidOperationException(
                $"Мип-уровень {level} сжат в {encoded.Length} байт, ожидалось {expected} для {mipWidth}x{mipHeight}.");
        }

        return encoded;
    }

    /// <summary>
    /// Копирует пиксели без выравнивания строк: строки у Skia могут иметь хвост,
    /// а кодировщик ожидает плотно упакованные данные.
    /// </summary>
    private static unsafe byte[] PackTightly(SKBitmap bitmap)
    {
        var payload = bitmap.Width * 4;
        var packed = new byte[payload * bitmap.Height];
        var pixels = bitmap.GetPixels(out _);
        var rowBytes = bitmap.RowBytes;

        fixed (byte* target = packed)
        {
            for (var y = 0; y < bitmap.Height; y++)
            {
                var source = (byte*)pixels.ToPointer() + (y * rowBytes);
                Buffer.MemoryCopy(source, target + (y * payload), payload, payload);
            }
        }

        return packed;
    }

    /// <summary>
    /// Неизменяемая часть заголовка: ровно 80 байт. Смещения соответствуют структуре из SDK;
    /// поля, которых в 7.4 нет, заполняются нулями, а не пропускаются — длина фиксирована.
    /// </summary>
    private static void WriteHeader(
        Stream stream,
        uint imageFormat,
        ushort width,
        ushort height,
        byte mipCount,
        ushort lowResWidth,
        ushort lowResHeight,
        int headerSize,
        VtfWriteOptions options,
        bool useDxt5,
        (float Red, float Green, float Blue) reflectivity)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);

        // 0: сигнатура "VTF\0"
        writer.Write(VtfFormat.Signature);

        // 4, 8: версия 7.4
        writer.Write(VtfFormat.MajorVersion);
        writer.Write(VtfFormat.MinorVersion);

        // 12: размер заголовка целиком, включая словарь ресурсов.
        // Отсюда же начинаются данные, поэтому это не константа, а вычисленное значение.
        writer.Write((uint)headerSize);

        // 16, 18: размеры
        writer.Write(width);
        writer.Write(height);

        // 20: флаги
        writer.Write(BuildFlags(options, useDxt5));

        // 24: число кадров, 26: первый кадр
        writer.Write((ushort)1);
        writer.Write((ushort)0);

        // 28: 4 байта выравнивания перед reflectivity (VectorAligned требует выравнивания по 16)
        writer.Write(0);

        // 32, 36, 40: reflectivity. Порядок blue, green, red взят из комментария SDK.
        writer.Write(reflectivity.Blue);
        writer.Write(reflectivity.Green);
        writer.Write(reflectivity.Red);

        // 44: четвёртый float выровненного вектора
        writer.Write(0f);

        // 48: масштаб рельефа. Единица — значение по умолчанию для карты нормалей.
        writer.Write(1f);

        // 52: формат основного изображения
        writer.Write(imageFormat);

        // 56: число мип-уровней
        writer.Write(mipCount);

        // 57: формат уменьшенной копии, всегда DXT1
        writer.Write(VtfFormat.ImageFormatDxt1);

        // 61, 62: размеры уменьшенной копии
        writer.Write((byte)lowResWidth);
        writer.Write((byte)lowResHeight);

        // 63: глубина объёмной текстуры (1 для обычной)
        writer.Write((ushort)1);

        // 65: pad4[3]
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((byte)0);

        // 68: число записей словаря ресурсов
        writer.Write(2u);

        // 72: хвост выравнивания структуры до 80 байт
        writer.Write(0u);
        writer.Write(0u);
    }

    /// <summary>
    /// Словарь ресурсов: две записи по 8 байт. Формат записи — три байта метки,
    /// байт флагов и смещение от начала файла.
    ///
    /// Записи обязательны: начиная с 7.3 движок находит данные именно через словарь.
    /// Файла 7.4 с нулевым словарём не существует ни одного, и рассчитывать на то,
    /// что такой файл загрузится, не на чем.
    /// </summary>
    private static void WriteResourceTable(Stream stream, int lowResOffset, int imageOffset)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);

        writer.Write(VtfFormat.ResourceLowResImage);
        writer.Write((uint)lowResOffset);

        writer.Write(VtfFormat.ResourceImage);
        writer.Write((uint)imageOffset);
    }

    /// <summary>
    /// Флаги текстуры.
    ///
    /// Карта нормалей получает NORMAL и EIGHTBITALPHA: альфа несёт маску бликов, и именно
    /// так помечены нормали, собранные самим Valve — например gordon_sheet_normal.vtf.
    /// У albedo с альфой флаг тот же, но без NORMAL.
    /// </summary>
    private static uint BuildFlags(VtfWriteOptions options, bool useDxt5)
    {
        var flags = 0u;

        if (options.IsNormalMap)
        {
            flags |= VtfFormat.FlagsNormal;
        }

        if (useDxt5 && options.HasAlpha)
        {
            flags |= VtfFormat.FlagsEightBitAlpha;
        }

        if (!options.GenerateMipmaps)
        {
            flags |= VtfFormat.FlagsNoMip;
        }

        return flags;
    }

    /// <summary>
    /// Средний цвет текстуры: движок использует его для отражений по умолчанию.
    /// Считается по непрозрачным пикселям, иначе прозрачный фон утянул бы среднее в ноль.
    /// </summary>
    private static unsafe (float Red, float Green, float Blue) CalculateReflectivity(SKBitmap bitmap)
    {
        var pixels = bitmap.GetPixels(out _);
        var rowBytes = bitmap.RowBytes;
        double red = 0, green = 0, blue = 0;
        long count = 0;

        for (var y = 0; y < bitmap.Height; y++)
        {
            var row = (byte*)pixels.ToPointer() + (y * rowBytes);
            for (var x = 0; x < bitmap.Width; x++)
            {
                var offset = x * 4;
                if (row[offset + 3] == 0)
                {
                    continue;
                }

                blue += row[offset];
                green += row[offset + 1];
                red += row[offset + 2];
                count++;
            }
        }

        if (count == 0)
        {
            return (1f, 1f, 1f);
        }

        return (
            (float)(red / count / 255.0),
            (float)(green / count / 255.0),
            (float)(blue / count / 255.0));
    }
}

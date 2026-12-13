using System.IO;
using SkiaSharp;

namespace GmodMaterialStudio.Core.Processing;

/// <summary>
/// Декодер Targa. SkiaSharp TGA не читает: <c>SKBitmap.Decode</c> на .tga возвращает null,
/// это проверено на 3.119.4. Отдельный пакет (Pfim) ради одного формата не тянем.
///
/// Поддержаны true-color и оттенки серого, без сжатия и с RLE, плюс палитровые 8-битные файлы,
/// потому что старые TGA из туториалов по Source именно такие. Всё сводится к BGRA8888,
/// то есть к тому же формату, в котором дальше работает весь конвейер.
/// </summary>
public static class TgaDecoder
{
    /// <summary>Максимальный размер стороны, чтобы битый заголовок не вызвал гигантское выделение памяти.</summary>
    private const int MaxDimension = 16384;

    /// <summary>
    /// Читает TGA и возвращает BGRA8888. Возвращённый объект принадлежит вызывающему коду.
    /// </summary>
    /// <exception cref="InvalidDataException">Файл повреждён или формат не поддерживается.</exception>
    public static SKBitmap Decode(string path)
    {
        using var stream = File.OpenRead(path);
        return Decode(stream);
    }

    /// <inheritdoc cref="Decode(string)" />
    public static SKBitmap Decode(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);

        var idLength = reader.ReadByte();
        var colorMapType = reader.ReadByte();
        var imageType = reader.ReadByte();

        // Color map specification.
        _ = reader.ReadUInt16();              // firstEntryIndex
        var colorMapLength = reader.ReadUInt16();
        var colorMapEntrySize = reader.ReadByte();

        // Image specification.
        _ = reader.ReadUInt16();              // xOrigin
        _ = reader.ReadUInt16();              // yOrigin
        var width = reader.ReadUInt16();
        var height = reader.ReadUInt16();
        var bitsPerPixel = reader.ReadByte();
        var descriptor = reader.ReadByte();

        if (width == 0 || height == 0 || width > MaxDimension || height > MaxDimension)
        {
            throw new InvalidDataException($"Некорректный размер TGA: {width}x{height}.");
        }

        if (idLength > 0)
        {
            reader.ReadBytes(idLength);
        }

        // Биты 0-3: число бит альфы. Если оно ноль, прозрачности в файле нет.
        var alphaBits = descriptor & 0x0F;

        var isColorMapped = colorMapType == 1;
        var isGray = imageType is 3 or 11;
        var isRle = imageType is 9 or 10 or 11;

        if (imageType is not (1 or 2 or 3 or 9 or 10 or 11))
        {
            throw new InvalidDataException($"Тип TGA {imageType} не поддерживается.");
        }

        if (isGray && bitsPerPixel is not (8 or 16))
        {
            throw new InvalidDataException($"Оттенки серого по {bitsPerPixel} бит не поддерживаются.");
        }

        if (!isGray && bitsPerPixel is not (15 or 16 or 24 or 32))
        {
            throw new InvalidDataException($"True-color по {bitsPerPixel} бит не поддерживается.");
        }

        // Палитра читается целиком в BGRA, чтобы дальше обращаться к ней по индексу цвета.
        var palette = isColorMapped
            ? ReadPalette(reader, colorMapLength, colorMapEntrySize)
            : null;

        var pixelData = ReadPixels(reader, isRle, width * height, bitsPerPixel, isGray, isColorMapped);

        // Альфа premultiplied, как и у всего остального конвейера: так работает Skia внутри,
        // и этому же соответствует WPF-формат Pbgra32. Straight alpha пришлось бы конвертировать
        // на каждом шаге, а ресайз такой картинки Skia считал бы неверно.
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));

        // Бит 5 (0x20) — начало координат сверху, бит 4 (0x10) — справа.
        Blit(bitmap, pixelData, bitsPerPixel, isGray, isColorMapped, palette, descriptor);
        return bitmap;
    }

    /// <summary>Читает палитру размером <paramref name="length"/> записей по <paramref name="entrySize"/> бит.</summary>
    private static byte[] ReadPalette(BinaryReader reader, int length, int entrySize)
    {
        var stride = (entrySize + 7) / 8;
        var palette = new byte[length * 4];

        for (var i = 0; i < length; i++)
        {
            var entry = reader.ReadBytes(stride);
            if (entry.Length < stride)
            {
                throw new InvalidDataException("Палитра TGA обрывается.");
            }

            byte b, g, r, a = 255;
            switch (stride)
            {
                case 2:  // 16 бит: 5-5-5-1
                    var value = (ushort)(entry[0] | (entry[1] << 8));
                    b = (byte)((value & 0x1F) << 3);
                    g = (byte)(((value >> 5) & 0x1F) << 3);
                    r = (byte)(((value >> 10) & 0x1F) << 3);
                    a = (value & 0x8000) != 0 ? (byte)255 : (byte)0;
                    break;
                case 3:  // 24 бита: BGR
                    b = entry[0];
                    g = entry[1];
                    r = entry[2];
                    break;
                case 4:  // 32 бита: BGRA
                    b = entry[0];
                    g = entry[1];
                    r = entry[2];
                    a = entry[3];
                    break;
                default:
                    throw new InvalidDataException($"Размер элемента палитры {entrySize} бит не поддерживается.");
            }

            palette[(i * 4)] = b;
            palette[(i * 4) + 1] = g;
            palette[(i * 4) + 2] = r;
            palette[(i * 4) + 3] = a;
        }

        return palette;
    }

    /// <summary>
    /// Данные пикселей в порядке файла: для true-color это BGRA/BGR, для серого — один или два байта.
    /// </summary>
    private static byte[] ReadPixels(BinaryReader reader, bool isRle, int pixelCount, int bitsPerPixel, bool isGray, bool isColorMapped)
    {
        // Байт на пиксель в файле. Палитровый индекс всегда один байт (8 бит), серый — один или два.
        var bytesPerPixel = isColorMapped
            ? 1
            : (bitsPerPixel + 7) / 8;

        var stride = pixelCount * bytesPerPixel;
        var target = new byte[stride];

        if (!isRle)
        {
            var read = reader.ReadBytes(stride);
            if (read.Length < stride)
            {
                throw new InvalidDataException($"Пиксельные данные TGA короче ожидаемых: {read.Length} из {stride}.");
            }

            read.CopyTo(target, 0);
            return target;
        }

        // RLE: пакет начинается байтом, у которого старший бит означает повтор пикселя.
        var offset = 0;
        while (offset < stride)
        {
            var header = reader.ReadByte();
            var count = (header & 0x7F) + 1;
            var isRunLength = (header & 0x80) != 0;

            if (count * bytesPerPixel > stride - offset)
            {
                throw new InvalidDataException("RLE-пакет TGA выходит за пределы изображения.");
            }

            if (isRunLength)
            {
                var pixel = reader.ReadBytes(bytesPerPixel);
                if (pixel.Length < bytesPerPixel)
                {
                    throw new InvalidDataException("RLE-пакет TGA обрывается.");
                }

                for (var i = 0; i < count; i++)
                {
                    pixel.CopyTo(target, offset);
                    offset += bytesPerPixel;
                }
            }
            else
            {
                var block = count * bytesPerPixel;
                var raw = reader.ReadBytes(block);
                if (raw.Length < block)
                {
                    throw new InvalidDataException("Сырой блок TGA обрывается.");
                }

                raw.CopyTo(target, offset);
                offset += block;
            }
        }

        return target;
    }

    /// <summary>
    /// Раскладывает прочитанные пиксели в битмап с учётом ориентации.
    /// TGA по умолчанию хранит строки снизу вверх, поэтому вертикальный переворот здесь обычное дело.
    /// </summary>
    private static unsafe void Blit(
        SKBitmap bitmap,
        byte[] pixelData,
        int bitsPerPixel,
        bool isGray,
        bool isColorMapped,
        byte[]? palette,
        byte descriptor)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var topLeftOrigin = (descriptor & 0x20) != 0;
        var rightToLeft = (descriptor & 0x10) != 0;
        var bytesPerPixel = isColorMapped ? 1 : (bitsPerPixel + 7) / 8;

        var pixels = (byte*)bitmap.GetPixels().ToPointer();
        var rowBytes = bitmap.RowBytes;

        for (var y = 0; y < height; y++)
        {
            // Если начало координат снизу, строку читаем в обратном порядке.
            var sourceRow = topLeftOrigin ? y : height - 1 - y;
            var sourceOffset = sourceRow * width * bytesPerPixel;
            var row = pixels + (y * rowBytes);

            for (var x = 0; x < width; x++)
            {
                var targetX = rightToLeft ? width - 1 - x : x;
                var dst = row + (targetX * 4);
                var src = sourceOffset + (x * bytesPerPixel);

                byte b, g, r, a = 255;

                if (isColorMapped)
                {
                    var index = pixelData[src] * 4;
                    if (palette is null || index + 3 >= palette.Length)
                    {
                        throw new InvalidDataException("Индекс палитры TGA вне диапазона.");
                    }

                    b = palette[index];
                    g = palette[index + 1];
                    r = palette[index + 2];
                    a = palette[index + 3];
                }
                else if (isGray)
                {
                    // 16-битный серый — это яркость плюс альфа.
                    b = g = r = pixelData[src];
                    if (bytesPerPixel == 2)
                    {
                        a = pixelData[src + 1];
                    }
                }
                else if (bitsPerPixel == 32)
                {
                    b = pixelData[src];
                    g = pixelData[src + 1];
                    r = pixelData[src + 2];
                    a = pixelData[src + 3];
                }
                else if (bitsPerPixel == 24)
                {
                    b = pixelData[src];
                    g = pixelData[src + 1];
                    r = pixelData[src + 2];
                }
                else
                {
                    // 15 и 16 бит: 5-5-5 с возможным битом альфы. Младшие биты добираются сдвигом.
                    var value = (ushort)(pixelData[src] | (pixelData[src + 1] << 8));
                    b = (byte)((value & 0x1F) << 3);
                    g = (byte)(((value >> 5) & 0x1F) << 3);
                    r = (byte)(((value >> 10) & 0x1F) << 3);
                    if (bitsPerPixel == 16 && (value & 0x8000) == 0)
                    {
                        a = 0;
                    }
                }

                // Записываем premultiplied: цвет умножается на альфу, округление к ближайшему.
                dst[0] = Premultiply(b, a);
                dst[1] = Premultiply(g, a);
                dst[2] = Premultiply(r, a);
                dst[3] = a;
            }
        }
    }

    /// <summary>
    /// Умножает канал на альфу. Округление к ближайшему, а не отбрасывание:
    /// при 255 * 255 / 255 = 255 иначе получалось бы 254 и белый цвет уезжал бы на единицу.
    /// </summary>
    private static byte Premultiply(byte color, byte alpha) =>
        (byte)(((color * alpha) + 127) / 255);
}

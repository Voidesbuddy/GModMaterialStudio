namespace GmodMaterialStudio.Core.Vtf;

/// <summary>
/// Константы формата VTF. Значения взяты из заголовков Source SDK
/// (<c>vtf/vtf.h</c> и <c>bitmap/imageformat.h</c>), а не подобраны на глаз.
/// </summary>
public static class VtfFormat
{
    /// <summary>Сигнатура файла: "VTF\0" как little-endian uint32.</summary>
    public const uint Signature = 0x00465456;

    public const int MajorVersion = 7;
    public const int MinorVersion = 4;

    /// <summary>
    /// Размер неизменяемой части заголовка, 80 байт.
    ///
    /// Почему 80, а не 72: в SDK отдельно предупреждают, что структура заголовка 7.3
    /// «заканчивается на 0x48, но Infos начинаются с 0x50» — компилятор PC выравнивает
    /// структуру по 16 байт из-за поля reflectivity типа VectorAligned. То есть после
    /// полей идут 8 байт выравнивания, и словарь ресурсов начинается только с 80-го байта.
    /// </summary>
    public const int FixedHeaderSize = 80;

    /// <summary>Размер одной записи словаря ресурсов.</summary>
    public const int ResourceEntrySize = 8;

    /// <summary>
    /// Метка ресурса с уменьшенной копией изображения (VTF_LEGACY_RSRC_LOW_RES_IMAGE).
    /// </summary>
    public const uint ResourceLowResImage = 0x00000001;

    /// <summary>Метка ресурса с основным изображением (VTF_LEGACY_RSRC_IMAGE).</summary>
    public const uint ResourceImage = 0x00000030;

    /// <summary>
    /// Полный размер заголовка: неизменяемая часть плюс словарь ресурсов.
    ///
    /// Это значение пишется в поле headerSize и одновременно является смещением,
    /// с которого начинаются данные. Проверено на 322 реальных файлах версии 7.4:
    /// во всех без исключения headerSize = 80 + 8 * numResources.
    /// </summary>
    public static int HeaderSize(int resourceCount) => FixedHeaderSize + (ResourceEntrySize * resourceCount);

    // Коды форматов из enum ImageFormat. DXT1 = 13, DXT3 = 14, DXT5 = 15,
    // DXT1_ONEBITALPHA = 20, UNKNOWN = -1 (пишется как 0xFFFFFFFF).
    public const uint ImageFormatDxt1 = 13;
    public const uint ImageFormatDxt3 = 14;
    public const uint ImageFormatDxt5 = 15;
    public const uint ImageFormatDxt1OneBitAlpha = 20;

    /// <summary>IMAGE_FORMAT_UNKNOWN: так помечается отсутствие уменьшенной копии.</summary>
    public const uint ImageFormatNone = 0xFFFFFFFF;

    // Флаги из enum CompiledVtfFlags.
    public const uint FlagsPointSample = 0x00000001;
    public const uint FlagsTrilinear = 0x00000002;
    public const uint FlagsClampS = 0x00000004;
    public const uint FlagsClampT = 0x00000008;
    public const uint FlagsAnisotropic = 0x00000010;
    public const uint FlagsNormal = 0x00000080;
    public const uint FlagsNoMip = 0x00000100;
    public const uint FlagsNoLod = 0x00000200;
    public const uint FlagsOneBitAlpha = 0x00001000;
    public const uint FlagsEightBitAlpha = 0x00002000;

    /// <summary>Байт в одном сжатом блоке 4x4: DXT1 хранит 8, DXT5 — 16.</summary>
    public static int BlockBytes(uint imageFormat) => imageFormat switch
    {
        ImageFormatDxt1 or ImageFormatDxt1OneBitAlpha => 8,
        ImageFormatDxt3 or ImageFormatDxt5 => 16,
        _ => throw new ArgumentOutOfRangeException(nameof(imageFormat), imageFormat, "Формат не поддерживается записью."),
    };

    /// <summary>
    /// Размер одного мип-уровня в байтах: блоков по 4x4, с округлением вверх и минимум одним блоком.
    /// </summary>
    public static int MipSizeInBytes(uint imageFormat, int width, int height)
    {
        var blocksX = Math.Max(1, (width + 3) / 4);
        var blocksY = Math.Max(1, (height + 3) / 4);
        return blocksX * blocksY * BlockBytes(imageFormat);
    }

    /// <summary>Полное число мип-уровней для размера: 1 для 1x1, 12 для 2048x2048.</summary>
    public static int MipCount(int width, int height)
    {
        var size = Math.Max(width, height);
        var count = 1;
        while (size > 1)
        {
            size >>= 1;
            count++;
        }

        return count;
    }

    /// <summary>
    /// Размер уменьшенной копии: размер основного изображения, уменьшаемый вдвое,
    /// пока обе стороны не станут не больше 16. Для 256x256 это 16x16, для 256x1 — 16x1.
    /// </summary>
    public static (int Width, int Height) LowResSize(int width, int height)
    {
        var w = width;
        var h = height;

        while (w > 16 || h > 16)
        {
            w = Math.Max(1, w / 2);
            h = Math.Max(1, h / 2);
        }

        return (w, h);
    }
}

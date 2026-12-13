using SkiaSharp;

namespace GmodMaterialStudio.Core.Models;

/// <summary>
/// Готовые карты одного материала. Все три одного размера и в BGRA8888,
/// чтобы кодировщик VTF получал пиксели без промежуточных конверсий.
/// Владеет всеми тремя картами и освобождает их вместе с собой.
/// </summary>
public sealed class MaterialMaps : IDisposable
{
    private bool _disposed;

    public MaterialMaps(SKBitmap albedo, SKBitmap normal, SKBitmap specular)
    {
        Albedo = albedo ?? throw new ArgumentNullException(nameof(albedo));
        Normal = normal ?? throw new ArgumentNullException(nameof(normal));
        Specular = specular ?? throw new ArgumentNullException(nameof(specular));
    }

    /// <summary>Цветная текстура после ресайза и цветокоррекции.</summary>
    public SKBitmap Albedo { get; }

    /// <summary>Карта нормалей. В альфа-канале лежит маска бликов, если она запрошена.</summary>
    public SKBitmap Normal { get; }

    /// <summary>Карта бликов.</summary>
    public SKBitmap Specular { get; }

    public int Width => Albedo.Width;

    public int Height => Albedo.Height;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Albedo.Dispose();
        Normal.Dispose();
        Specular.Dispose();
    }
}

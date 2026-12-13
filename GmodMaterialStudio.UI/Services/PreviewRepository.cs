using GmodMaterialStudio.Core.Models;
using GmodMaterialStudio.Core.Processing;
using SkiaSharp;

namespace GmodMaterialStudio.UI.Services;

/// <summary>
/// Готовит изображения для предпросмотра. Работает целиком на стороне UI и держит
/// только Core-типы; приведение к BitmapSource делает <see cref="WpfImage"/>.
///
/// Второй этап добавит сюда генерацию карт нормалей и бликов по текущим настройкам,
/// поэтому сигнатура уже принимает <see cref="GenerationSettings"/> и CancellationToken.
/// </summary>
public interface IPreviewRepository
{
    /// <summary>Миниатюра для списка файлов. Пропорции сохраняются, сторона не больше <paramref name="maxSide"/>.</summary>
    Task<SKBitmap> LoadThumbnailAsync(string path, int maxSide, CancellationToken cancellationToken);

    /// <summary>
    /// Карта для центрального предпросмотра. Возвращает готовый PNG в памяти:
    /// так предпросмотр не держит нативный битмап и его можно освободить сразу после рендера.
    /// </summary>
    Task<byte[]> RenderPreviewAsync(MaterialProjectItem item, PreviewTab tab, GenerationSettings settings, CancellationToken cancellationToken);

    /// <summary>Размер исходника в пикселях, для строки состояния.</summary>
    Task<SKSizeI> ReadSourceSizeAsync(string path, CancellationToken cancellationToken);
}

public sealed class PreviewRepository : IPreviewRepository
{
    /// <summary>Качество PNG для предпросмотра. 100 — без потерь, лишнего веса здесь нет.</summary>
    private const int PngQuality = 100;

    /// <inheritdoc />
    public async Task<SKBitmap> LoadThumbnailAsync(string path, int maxSide, CancellationToken cancellationToken)
    {
        return await Task.Run(() =>
        {
            using var source = BitmapLoader.Load(path);
            return TextureResizer.CreateThumbnail(source, maxSide);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<byte[]> RenderPreviewAsync(MaterialProjectItem item, PreviewTab tab, GenerationSettings settings, CancellationToken cancellationToken)
    {
        return await Task.Run(() =>
        {
            using var source = BitmapLoader.Load(item.SourcePath);

            // Предпросмотр всегда показывается в том размере, который уйдёт в VTF:
            // иначе пользователь оценивает рельеф по картинке, которой в игре не будет.
            using var sized = TextureResizer.ResizeToPowerOfTwo(source, settings.MaxTextureSize, settings.AllowUpscale);

            using var output = tab switch
            {
                PreviewTab.NormalMap => BuildFlatNormalPreview(sized),
                PreviewTab.SpecularMask => BuildSpecularPreview(sized),
                _ => BitmapOperations.Copy(sized),
            };

            return EncodePng(output);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<SKSizeI> ReadSourceSizeAsync(string path, CancellationToken cancellationToken)
    {
        return await Task.Run(() =>
        {
            using var source = BitmapLoader.Load(path);
            return new SKSizeI(source.Width, source.Height);
        }, cancellationToken).ConfigureAwait(false);
    }

    private static byte[] EncodePng(SKBitmap bitmap)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, PngQuality)
                         ?? throw new InvalidOperationException("Skia не смогла закодировать предпросмотр в PNG.");

        return data.ToArray();
    }

    /// <summary>
    /// Заглушка вкладки Normal Map: нейтральная нормаль (128,128,255).
    /// Второй этап заменит её на реальный Собель.
    /// </summary>
    private static SKBitmap BuildFlatNormalPreview(SKBitmap source)
    {
        var normal = BitmapOperations.Create(source.Width, source.Height, SKAlphaType.Opaque);

        using var canvas = new SKCanvas(normal);
        canvas.Clear(new SKColor(128, 128, 255));
        return normal;
    }

    /// <summary>
    /// Заглушка вкладки Specular Mask: исходник в оттенках серого.
    /// Второй этап заменит её на инверсию с уровнями контраста.
    /// </summary>
    private static SKBitmap BuildSpecularPreview(SKBitmap source) => BitmapOperations.ToGrayscale(source);
}

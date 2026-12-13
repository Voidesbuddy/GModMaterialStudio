using CommunityToolkit.Mvvm.ComponentModel;
using GmodMaterialStudio.Core.Models;

namespace GmodMaterialStudio.UI.ViewModels;

/// <summary>
/// Наблюдаемая обёртка над <see cref="GenerationSettings"/> для привязок в XAML.
///
/// Почему не ObservableProperty прямо на Core-модели: <see cref="GenerationSettings"/> — это
/// описание параметров задачи, и оно должно оставаться простым DTO, который можно
/// сериализовать в файл проекта и передать в экспорт без ссылки на MVVM-инфраструктуру.
/// Обёртка нужна только интерфейсу.
///
/// Владение одностороннее: UI пишет сюда, а перед экспортом вызывает <see cref="SyncTo"/>,
/// который переносит значения в Core-модель. Обратной подписки нет, поэтому зацикливания
/// «изменил модель — пришло уведомление — изменил модель» здесь возникнуть не может.
///
/// ВАЖНО: превью читает Core-модель, а не эту обёртку. Поэтому обновление превью из UI
/// обязано сначала вызвать SyncTo, иначе ползунок сдвинется, а рендер пойдёт по старым числам.
/// </summary>
public sealed partial class ObservableGenerationSettings : ObservableObject
{
    // --- Размер ---

    [ObservableProperty]
    private int _maxTextureSize = 2048;

    [ObservableProperty]
    private bool _allowUpscale;

    // --- Normal map ---

    [ObservableProperty]
    private double _normalStrength = 2.5;

    [ObservableProperty]
    private double _normalSmoothing = 1.0;

    [ObservableProperty]
    private bool _flipNormalGreen = true;

    [ObservableProperty]
    private bool _addFineDetail;

    // --- Specular ---

    [ObservableProperty]
    private double _specularBrightness = 0.5;

    [ObservableProperty]
    private double _specularContrast = 0.75;

    [ObservableProperty]
    private bool _invertSpecular;

    // --- Цвет ---

    [ObservableProperty]
    private double _brightness = 1.0;

    [ObservableProperty]
    private double _contrast = 1.0;

    [ObservableProperty]
    private double _saturation = 1.0;

    [ObservableProperty]
    private double _gamma = 1.0;

    // --- Мипмапы и сжатие ---

    [ObservableProperty]
    private bool _generateMipmaps = true;

    [ObservableProperty]
    private bool _forceDxt5;

    // --- Выход ---

    [ObservableProperty]
    private SourceShaderType _shader = SourceShaderType.LightmappedGeneric;

    [ObservableProperty]
    private string _surfaceProp = SurfacePropCatalog.Default.Name;

    /// <summary>
    /// Путь внутри аддона, куда попадут .vtf и .vmt, например <c>materials/gmod_material_studio</c>.
    /// Именно этот путь прописывается в .vmt, поэтому он должен начинаться с materials.
    /// </summary>
    [ObservableProperty]
    private string _outputDirectory = "materials/gmod_material_studio";

    [ObservableProperty]
    private bool _generateVmt = true;

    [ObservableProperty]
    private bool _generateEnvMap = true;

    [ObservableProperty]
    private bool _embedSpecularInNormalAlpha = true;

    [ObservableProperty]
    private int _compressionLevel = 1;

    /// <summary>Значения, из которых собрана обёртка. Копия, а не ссылка: перезагрузка настроек не должна менять модель под ногами.</summary>
    public static ObservableGenerationSettings FromModel(GenerationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new ObservableGenerationSettings
        {
            MaxTextureSize = settings.MaxTextureSize,
            AllowUpscale = settings.AllowUpscale,
            NormalStrength = settings.NormalStrength,
            NormalSmoothing = settings.NormalSmoothing,
            FlipNormalGreen = settings.FlipNormalGreen,
            AddFineDetail = settings.AddFineDetail,
            SpecularBrightness = settings.SpecularBrightness,
            SpecularContrast = settings.SpecularContrast,
            InvertSpecular = settings.InvertSpecular,
            Brightness = settings.Brightness,
            Contrast = settings.Contrast,
            Saturation = settings.Saturation,
            Gamma = settings.Gamma,
            GenerateMipmaps = settings.GenerateMipmaps,
            ForceDxt5 = settings.ForceDxt5,
            Shader = settings.Shader,
            SurfaceProp = settings.SurfaceProp,
            OutputDirectory = settings.OutputDirectory,
            GenerateVmt = settings.GenerateVmt,
            GenerateEnvMap = settings.GenerateEnvMap,
            EmbedSpecularInNormalAlpha = settings.EmbedSpecularInNormalAlpha,
            CompressionLevel = settings.CompressionLevel,
        };
    }

    /// <summary>Переносит значения обёртки в Core-модель. Вызывается перед превью и перед экспортом.</summary>
    public void SyncTo(GenerationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        settings.MaxTextureSize = MaxTextureSize;
        settings.AllowUpscale = AllowUpscale;

        // double в XAML, float в Core: приводим явно, чтобы не ловить CS0266 в месте вызова.
        settings.NormalStrength = (float)NormalStrength;
        settings.NormalSmoothing = (float)NormalSmoothing;
        settings.FlipNormalGreen = FlipNormalGreen;
        settings.AddFineDetail = AddFineDetail;

        settings.SpecularBrightness = (float)SpecularBrightness;
        settings.SpecularContrast = (float)SpecularContrast;
        settings.InvertSpecular = InvertSpecular;

        settings.Brightness = (float)Brightness;
        settings.Contrast = (float)Contrast;
        settings.Saturation = (float)Saturation;
        settings.Gamma = (float)Gamma;

        settings.GenerateMipmaps = GenerateMipmaps;
        settings.ForceDxt5 = ForceDxt5;

        settings.Shader = Shader;
        settings.SurfaceProp = SurfaceProp;
        settings.OutputDirectory = OutputDirectory;
        settings.GenerateVmt = GenerateVmt;
        settings.GenerateEnvMap = GenerateEnvMap;
        settings.EmbedSpecularInNormalAlpha = EmbedSpecularInNormalAlpha;
        settings.CompressionLevel = CompressionLevel;
    }
}

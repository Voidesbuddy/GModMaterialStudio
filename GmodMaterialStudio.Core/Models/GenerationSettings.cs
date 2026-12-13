namespace GmodMaterialStudio.Core.Models;

/// <summary>
/// Все параметры генерации. Один экземпляр живёт в MainViewModel и применяется ко всем файлам списка,
/// плюс может быть переопределён на уровне отдельного <see cref="MaterialProjectItem"/>.
/// Класс изменяемый: его крутят ползунками, поэтому никаких record с копированием на каждое движение.
/// </summary>
public sealed class GenerationSettings
{
    // --- Размер ---

    /// <summary>
    /// Максимальная сторона результата. Ресайз идёт до ближайшей степени двойки, но не выше этого предела.
    /// 0 = CloseToPowerOfTwo, то есть верхней границы нет.
    /// </summary>
    public int MaxTextureSize { get; set; } = 2048;

    /// <summary>Разрешить апскейл картинок меньше 256 px. По умолчанию выключено.</summary>
    public bool AllowUpscale { get; set; }

    // --- Normal map ---

    /// <summary>Сила рельефа: множитель градиента Собеля. 1.0 — нейтрально, выше — жёстче.</summary>
    public float NormalStrength { get; set; } = 2.5f;

    /// <summary>Размытие перед Собелем. Гасит шум на фото, но убивает мелкую фактуру.</summary>
    public float NormalSmoothing { get; set; } = 1.0f;

    /// <summary>Инверсия по Y. У Source зелёный канал смотрит вниз, поэтому по умолчанию включена.</summary>
    public bool FlipNormalGreen { get; set; } = true;

    /// <summary>Мелкая детализация поверх градиента (High Pass). Выключено.</summary>
    public bool AddFineDetail { get; set; }

    // --- Specular / Roughness ---

    /// <summary>Яркость маски бликов в целом. Это тот множитель, который потом даёт $envmaptint.</summary>
    public float SpecularBrightness { get; set; } = 0.5f;

    /// <summary>Контраст маски: разброс между матовыми и глянцевыми участками.</summary>
    public float SpecularContrast { get; set; } = 0.75f;

    /// <summary>Инверсия: матовые поверхности становятся глянцевыми. Нужна для roughness-карт (Metallic/Roughness workflow).</summary>
    public bool InvertSpecular { get; set; }

    // --- Цвет ---

    public float Brightness { get; set; } = 1.0f;
    public float Contrast { get; set; } = 1.0f;
    public float Saturation { get; set; } = 1.0f;
    public float Gamma { get; set; } = 1.0f;

    // --- Мипмапы и сжатие ---

    /// <summary>Генерировать мипмапы. Для VTF почти всегда нужно, иначе текстура мерцает вдали.</summary>
    public bool GenerateMipmaps { get; set; } = true;

    /// <summary>Принудительно DXT5, даже если альфы нет. Полезно для тестов, но жрёт вдвое больше места.</summary>
    public bool ForceDxt5 { get; set; }

    // --- Выходные данные ---

    public SourceShaderType Shader { get; set; } = SourceShaderType.LightmappedGeneric;

    public string SurfaceProp { get; set; } = SurfacePropCatalog.Default.Name;

    /// <summary>Корень вывода внутри аддона. Относительный путь, без диска.</summary>
    public string OutputDirectory { get; set; } = "materials/gmod_material_studio";

    /// <summary>Создавать .vmt рядом с .vtf.</summary>
    public bool GenerateVmt { get; set; } = true;

    /// <summary>Писать в .vmt $envmap, $envmaptint и $normalmapalphaenvmapmask.</summary>
    public bool GenerateEnvMap { get; set; } = true;

    /// <summary>Вшивать маску бликов в альфа-канал карты нормалей (нужно для $normalmapalphaenvmapmask).</summary>
    public bool EmbedSpecularInNormalAlpha { get; set; } = true;

    /// <summary>Уровень сжатия BCn: 0 = Fast, 1 = Balanced, 2 = BestQuality.</summary>
    public int CompressionLevel { get; set; } = 1;

    public GenerationSettings Clone() => (GenerationSettings)MemberwiseClone();
}

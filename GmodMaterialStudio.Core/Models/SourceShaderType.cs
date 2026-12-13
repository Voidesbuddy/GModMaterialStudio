namespace GmodMaterialStudio.Core.Models;

/// <summary>
/// Шейдер, который прописывается в .vmt.
/// </summary>
public enum SourceShaderType
{
    /// <summary>Мир и браши. Модели так не шейдерятся, но брашам нужен именно он.</summary>
    LightmappedGeneric = 0,

    /// <summary>Модели (prop_static, prop_dynamic). Поддерживает $normalmapalphaenvmapmask.</summary>
    VertexLitGeneric = 1,
}

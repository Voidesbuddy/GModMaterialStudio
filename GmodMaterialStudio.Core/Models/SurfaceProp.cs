namespace GmodMaterialStudio.Core.Models;

/// <summary>
/// Значение $surfaceprop и шейдер, который для него уместен по умолчанию.
/// Список закрытый: движок не падает на незнакомом surfaceprop, но физика и звуки шагов
/// для него берутся из defaults, поэтому мусор в этом поле заметен сразу в игре.
/// </summary>
/// <param name="Name">Значение, как оно пишется в .vmt (нижний регистр, без пробелов).</param>
/// <param name="DisplayName">Подпись для выпадающего списка.</param>
/// <param name="DefaultShader">Шейдер, который выбирается при выборе этого surfaceprop.</param>
public sealed record SurfaceProp(string Name, string DisplayName, SourceShaderType DefaultShader)
{
    public override string ToString() => DisplayName;
}

/// <summary>
/// Набор поддерживаемых $surfaceprop из ТЗ плюс ходовые значения Source.
/// </summary>
public static class SurfacePropCatalog
{
    public static IReadOnlyList<SurfaceProp> All { get; } =
    [
        new("concrete", "Concrete — бетон", SourceShaderType.LightmappedGeneric),
        new("metal", "Metal — металл", SourceShaderType.LightmappedGeneric),
        new("metalbox", "Metalbox — крашеный металл", SourceShaderType.LightmappedGeneric),
        new("wood", "Wood — дерево", SourceShaderType.LightmappedGeneric),
        new("wood_crate", "Wood crate — ящик", SourceShaderType.VertexLitGeneric),
        new("dirt", "Dirt — земля", SourceShaderType.LightmappedGeneric),
        new("grass", "Grass — трава", SourceShaderType.LightmappedGeneric),
        new("gravel", "Gravel — гравий", SourceShaderType.LightmappedGeneric),
        new("sand", "Sand — песок", SourceShaderType.LightmappedGeneric),
        new("glass", "Glass — стекло", SourceShaderType.LightmappedGeneric),
        new("tile", "Tile — плитка", SourceShaderType.LightmappedGeneric),
        new("brick", "Brick — кирпич", SourceShaderType.LightmappedGeneric),
        new("plaster", "Plaster — штукатурка", SourceShaderType.LightmappedGeneric),
        new("plastic", "Plastic — пластик", SourceShaderType.LightmappedGeneric),
        new("rubber", "Rubber — резина", SourceShaderType.LightmappedGeneric),
        new("water", "Water — вода", SourceShaderType.LightmappedGeneric),
        new("computer", "Computer — техника", SourceShaderType.VertexLitGeneric),
        new("flesh", "Flesh — плоть", SourceShaderType.VertexLitGeneric),
        new("alienflesh", "Alien flesh — плоть ксеноса", SourceShaderType.VertexLitGeneric),
        new("default", "Default — без физики", SourceShaderType.LightmappedGeneric),
    ];

    /// <summary>Значение по умолчанию для нового материала.</summary>
    public static SurfaceProp Default => All[0];

    public static bool IsKnown(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        All.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public static SurfaceProp? Find(string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}

namespace GmodMaterialStudio.Core.Vmt;

using GmodMaterialStudio.Core.Models;

/// <summary>
/// Всё, что нужно для сборки текста .vmt.
/// </summary>
public sealed class VmtOptions
{
    /// <summary>Шейдер: LightmappedGeneric для брашей, VertexLitGeneric для моделей.</summary>
    public required SourceShaderType Shader { get; init; }

    /// <summary>
    /// Путь к базовой текстуре без расширения и без кавычек, например
    /// <c>materials/gmod_material_studio/brick</c>. Кавычки добавляет генератор.
    /// </summary>
    public required string BaseTexturePath { get; init; }

    /// <summary>Путь к карте нормалей. Пустая строка, если её нет.</summary>
    public string BumpMapPath { get; init; } = string.Empty;

    /// <summary>Значение $surfaceprop. Влияет на физику и звуки шагов.</summary>
    public required string SurfaceProp { get; init; }

    /// <summary>У albedo есть альфа: нужен режим прозрачности.</summary>
    public bool HasAlpha { get; init; }

    /// <summary>Добавлять $envmap "env_cubemap" и $envmaptint.</summary>
    public bool GenerateEnvMap { get; init; }

    /// <summary>Маска бликов лежит в альфа-канале карты нормалей.</summary>
    public bool SpecularInNormalAlpha { get; init; }

    /// <summary>Яркость отражений. По умолчанию приглушённая, чтобы металл не светился как зеркало.</summary>
    public float EnvMapTint { get; init; } = 0.15f;
}

/// <summary>
/// Сборка текста .vmt.
///
/// Набор ключей зависит от шейдера, и это не формальность: <c>$normalmapalphaenvmapmask</c>
/// понимает только VertexLitGeneric. У LightmappedGeneric маска отражений берётся из альфы
/// базовой текстуры ключом <c>$basealphaenvmapmask</c>, и подсунуть ему модельный ключ нельзя —
/// движок его проигнорирует молча, а материал будет выглядеть не так, как задумано.
/// Поэтому генератор пишет то, что действительно работает, и объясняет разницу комментарием.
/// </summary>
public static class VmtGenerator
{
    /// <summary>Собирает текст материала. Перевод строки в стиле Source — CRLF.</summary>
    public static string Generate(VmtOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var builder = new System.Text.StringBuilder();
        var shader = options.Shader == SourceShaderType.VertexLitGeneric
            ? "VertexLitGeneric"
            : "LightmappedGeneric";

        builder.Append(shader).Append("\r\n{\r\n");

        AppendKey(builder, "$basetexture", options.BaseTexturePath);
        AppendKey(builder, "$surfaceprop", options.SurfaceProp);

        if (!string.IsNullOrWhiteSpace(options.BumpMapPath))
        {
            AppendKey(builder, "$bumpmap", options.BumpMapPath);
        }

        if (options.HasAlpha)
        {
            // $alphatest вместо $translucent: для листвы, решёток и декалей он не даёт
            // артефактов сортировки. Если нужна настоящая полупрозрачность, ключ меняется
            // вручную, о чём и написан комментарий.
            AppendKey(builder, "$alphatest", "1");
            builder.Append("\t// for real translucency replace with $translucent \"1\"\r\n");
        }

        if (options.GenerateEnvMap)
        {
            AppendKey(builder, "$envmap", "env_cubemap");

            if (options.SpecularInNormalAlpha)
            {
                if (options.Shader == SourceShaderType.VertexLitGeneric)
                {
                    AppendKey(builder, "$normalmapalphaenvmapmask", "1");
                }
                else
                {
                    // Комментарии в .vmt пишутся по-английски и только ASCII:
                    // файл сохраняется в ASCII, и русский текст превратился бы в вопросительные знаки.
                    // Понятное объяснение на русском живёт в интерфейсе и в README.
                    builder.Append("\t// $normalmapalphaenvmapmask only works with VertexLitGeneric.\r\n");
                    builder.Append("\t// For world textures the reflection mask is read from $basetexture alpha\r\n");
                    builder.Append("\t// via $basealphaenvmapmask \"1\", but that alpha already carries texture\r\n");
                    builder.Append("\t// transparency. Switch the shader to VertexLitGeneric to use the normal map mask.\r\n");
                }
            }

            var tint = Math.Clamp(options.EnvMapTint, 0f, 1f);
            var value = tint.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            AppendKey(builder, "$envmaptint", $"[{value} {value} {value}]");
        }

        builder.Append("}\r\n");
        return builder.ToString();
    }

    /// <summary>
    /// Ключ со значением. Значение всегда в кавычках: без них Source обрежет строку
    /// на пробеле, а в пути к материалу пробел вполне может оказаться.
    /// </summary>
    private static void AppendKey(System.Text.StringBuilder builder, string key, string value)
    {
        builder.Append('\t').Append(key).Append(" \"").Append(value).Append("\"\r\n");
    }
}

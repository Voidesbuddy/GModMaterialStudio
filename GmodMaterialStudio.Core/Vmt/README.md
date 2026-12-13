# Vmt

Генерация текстового .vmt по выбранному шейдеру и настройкам.

Файлы второго этапа:

- `VmtOptions.cs` — параметры подстановки: шейдер, $surfaceprop, пути к $bumpmap, наличие $envmap.
- `VmtGenerator.cs` — сборка текста материала. Для LightmappedGeneric и VertexLitGeneric набор ключей различается,
  $normalmapalphaenvmapmask поддерживается только вторым.

namespace GmodMaterialStudio.UI.Services;

/// <summary>
/// Выбор файлов. Вынесен в интерфейс, чтобы ViewModel не знал про Microsoft.Win32
/// и чтобы в конструкторе без параметров (для дизайнера Blend) можно было обойтись заглушкой.
/// </summary>
public interface IFilePickerService
{
    /// <summary>Диалог выбора изображений. Возвращает пустой массив, если пользователь закрыл окно.</summary>
    IReadOnlyList<string> PickImages();

    /// <summary>Диалог выбора папки аддона.</summary>
    string? PickFolder(string? initialDirectory);
}

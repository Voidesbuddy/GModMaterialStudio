using System.IO;
using Microsoft.Win32;

namespace GmodMaterialStudio.UI.Services;

/// <summary>
/// Реализация выбора файлов через стандартные диалоги Windows.
/// </summary>
public sealed class FilePickerService : IFilePickerService
{
    /// <summary>
    /// Расширения из заявленных в ТЗ форматов. PNG, JPEG, WebP и BMP читает SkiaSharp,
    /// TGA — собственный декодер, потому что Skia его не поддерживает.
    /// </summary>
    private const string ImageFilter =
        "Изображения (*.png;*.jpg;*.jpeg;*.tga;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.tga;*.webp;*.bmp|" +
        "PNG (*.png)|*.png|" +
        "JPEG (*.jpg;*.jpeg)|*.jpg;*.jpeg|" +
        "Targa (*.tga)|*.tga|" +
        "WebP (*.webp)|*.webp|" +
        "Все файлы (*.*)|*.*";

    public IReadOnlyList<string> PickImages()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите изображения для конвертации",
            Filter = ImageFilter,
            Multiselect = true,
            CheckFileExists = true,
        };

        return dialog.ShowDialog() == true ? dialog.FileNames : [];
    }

    public string? PickFolder(string? initialDirectory)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Выберите папку аддона (внутри должен быть materials)",
            Multiselect = false,
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}

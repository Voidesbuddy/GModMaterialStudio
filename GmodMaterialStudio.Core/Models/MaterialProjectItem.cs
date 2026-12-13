namespace GmodMaterialStudio.Core.Models;

using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using SkiaSharp;

/// <summary>
/// Один исходник в списке слева: путь, настройки и результат генерации.
/// Изменяемый объект с уведомлениями, потому что список в UI привязан к нему напрямую.
/// </summary>
public sealed class MaterialProjectItem : ObservableObject
{
    private string _displayName = string.Empty;
    private MaterialMaps? _maps;
    private bool _isSelected;
    private bool _hasAlpha;
    private Exception? _lastError;
    private ItemStatus _status = ItemStatus.Pending;
    private SKBitmap? _thumbnail;

    public MaterialProjectItem(string sourcePath)
    {
        SourcePath = sourcePath;
        _displayName = Path.GetFileNameWithoutExtension(sourcePath);
        Settings = new GenerationSettings();
    }

    /// <summary>Полный путь к исходному изображению (.png/.jpg/.tga/.webp).</summary>
    public string SourcePath { get; }

    /// <summary>Имя будущего материала. Оно же имя .vtf и .vmt.</summary>
    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    /// <summary>Настройки этого файла. Заполняются из общей панели при экспорте.</summary>
    public GenerationSettings Settings { get; }

    /// <summary>Есть ли альфа в исходнике. Определяется при загрузке и влияет на выбор DXT1/DXT5.</summary>
    public bool HasAlpha
    {
        get => _hasAlpha;
        set => SetProperty(ref _hasAlpha, value);
    }

    /// <summary>
    /// Миниатюра для списка файлов. Держится в формате Skia, а не в BitmapSource:
    /// Core про WPF не знает, приведение делает UI через WpfImage.ToBitmapSource.
    /// </summary>
    public SKBitmap? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (ReferenceEquals(_thumbnail, value))
            {
                return;
            }

            // Старая миниатюра освобождается здесь же: иначе при повторной загрузке
            // файла нативная память Skia остаётся висеть.
            _thumbnail?.Dispose();
            SetProperty(ref _thumbnail, value);
        }
    }

    /// <summary>Результат генерации: albedo, normal, specular. null, пока генерация не выполнялась.</summary>
    public MaterialMaps? Maps
    {
        get => _maps;
        private set => SetProperty(ref _maps, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public ItemStatus Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>Ошибка последней операции. Показывается в списке, не пробрасывается наружу.</summary>
    public Exception? LastError
    {
        get => _lastError;
        private set
        {
            if (SetProperty(ref _lastError, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => LastError is not null;

    /// <summary>Путь назначения без расширения: <c>materials/.../имя</c>.</summary>
    public string OutputRelativePath => $"{Settings.OutputDirectory.TrimEnd('/', '\\')}/{DisplayName}";

    /// <summary>Файл прочитан и готов к генерации.</summary>
    public void MarkReady()
    {
        LastError = null;
        Status = ItemStatus.Ready;
    }

    /// <summary>
    /// Файл не удалось прочитать. Ошибка сохраняется в элементе, а не бросается наружу:
    /// один битый файл не должен прерывать добавление остальных.
    /// </summary>
    public void MarkFailed(Exception error)
    {
        LastError = error ?? throw new ArgumentNullException(nameof(error));
        Status = ItemStatus.Error;
    }

    public void MarkProcessing() => Status = ItemStatus.Processing;

    /// <summary>Есть что показывать и обрабатывать: файл прочитан и ошибок нет.</summary>
    public bool IsUsable => Status is ItemStatus.Ready or ItemStatus.Processing;

    /// <summary>Готовые карты материала. Присваивается конвейером генерации.</summary>
    public void SetMaps(MaterialMaps? maps) => Maps = maps;

    /// <summary>Снимает ошибку и возвращает элемент в очередь.</summary>
    public void ResetStatus()
    {
        LastError = null;
        Status = ItemStatus.Pending;
    }

    /// <summary>
    /// Освобождает картинки. Вызывать при удалении из списка: миниатюры и карты держат неуправляемую память.
    /// </summary>
    public void DisposeImages()
    {
        Thumbnail = null;
        Maps?.Dispose();
        Maps = null;
    }
}

/// <summary>Состояние файла в списке.</summary>
public enum ItemStatus
{
    /// <summary>Добавлен, но ещё не читался.</summary>
    Pending = 0,

    /// <summary>Читается прямо сейчас.</summary>
    Processing = 1,

    /// <summary>Прочитан, можно строить превью и экспортировать.</summary>
    Ready = 2,

    /// <summary>Не удалось прочитать. Подробности в LastError.</summary>
    Error = 3,
}

using System.ComponentModel;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using GmodMaterialStudio.Core.Models;
using GmodMaterialStudio.UI.Services;

namespace GmodMaterialStudio.UI.ViewModels;

/// <summary>
/// Строка списка файлов. Обёртка нужна по одной причине: WPF не умеет рисовать SKBitmap,
/// а Core про WPF не знает, поэтому <see cref="BitmapSource"/> для миниатюры живёт только здесь.
///
/// Обёртка изменяемая, и это принципиально. Раньше при появлении миниатюры элемент коллекции
/// подменялся новым объектом, а WPF на подмену реагирует сбросом выделения в null —
/// выбранный файл терялся, вместе с ним пропадало превью, и кнопка удаления перестала работать.
/// Теперь строка обновляется на месте.
/// </summary>
public sealed class FileItemViewModel : ObservableObject
{
    private BitmapSource? _thumbnail;

    public FileItemViewModel(MaterialProjectItem item, BitmapSource? thumbnail)
    {
        Item = item ?? throw new ArgumentNullException(nameof(item));
        _thumbnail = thumbnail;

        // Состояние и ошибка живут в Core-модели, но строка привязана к обёртке,
        // поэтому изменения надо пробросить наружу.
        Item.PropertyChanged += OnItemPropertyChanged;
    }

    /// <summary>Core-модель: настройки, состояние, карты. Вся работа идёт с ней.</summary>
    public MaterialProjectItem Item { get; }

    /// <summary>Готовая миниатюра для списка. Появляется после чтения файла.</summary>
    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        set => SetProperty(ref _thumbnail, value);
    }

    public string DisplayName => Item.DisplayName;

    public string SourcePath => Item.SourcePath;

    public bool HasError => Item.HasError;

    /// <summary>Ошибка чтения или записи, если была. Показывается подсказкой в строке списка.</summary>
    public string? ErrorText => Item.LastError?.Message;

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MaterialProjectItem.LastError):
            case nameof(MaterialProjectItem.HasError):
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(ErrorText));
                break;

            case nameof(MaterialProjectItem.DisplayName):
                OnPropertyChanged(nameof(DisplayName));
                break;

            default:
                break;
        }
    }

    /// <summary>Отписывается от модели перед удалением строки, чтобы не держать ссылки.</summary>
    public void Detach() => Item.PropertyChanged -= OnItemPropertyChanged;
}

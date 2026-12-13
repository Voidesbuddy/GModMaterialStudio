using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GmodMaterialStudio.Core.Export;
using GmodMaterialStudio.Core.Models;
using GmodMaterialStudio.Core.Processing;
using GmodMaterialStudio.Core.Update;
using GmodMaterialStudio.UI.Services;
using SkiaSharp;

namespace GmodMaterialStudio.UI.ViewModels;

/// <summary>
/// Состояние главного окна. Логики обработки изображений здесь нет:
/// ViewModel только собирает настройки, дёргает Core и раскладывает результат по свойствам.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// Пауза перед перерисовкой превью после последнего движения ползунка.
    /// Число подобрано так, чтобы глаз не видел задержки, а рендер не запускался на каждый пиксель.
    /// </summary>
    private static readonly TimeSpan PreviewDebounce = TimeSpan.FromMilliseconds(150);

    private readonly IFilePickerService _filePicker;
    private readonly IPreviewRepository _previewRepository;
    private readonly UpdateChecker _updateChecker = new();

    /// <summary>Запускает первую проверку обновлений через несколько секунд после старта.</summary>
    private readonly DispatcherTimer _updateTimer;

    /// <summary>Убирает уведомление об отсутствии обновлений: оно показывается ненадолго.</summary>
    private DispatcherTimer? _noticeTimer;

    /// <summary>Последний результат проверки: по нему работает кнопка «Обновить».</summary>
    private UpdateCheckResult? _lastUpdateCheck;

    /// <summary>Отменяет скачивание обновления.</summary>
    private CancellationTokenSource? _updateCts;

    /// <summary>Отменяет предыдущий рендер превью. Меняется на каждом изменении настроек.</summary>
    private CancellationTokenSource? _previewCts;

    /// <summary>Отменяет пакетный экспорт. Живёт до конца операции.</summary>
    private CancellationTokenSource? _exportCts;

    private bool _disposed;

    /// <summary>
    /// Конструктор без параметров нужен дизайнеру Blend и XAML-дизайнеру Visual Studio:
    /// они создают ViewModel сами и не умеют передавать зависимости.
    /// </summary>
    public MainViewModel()
        : this(new FilePickerService(), new PreviewRepository())
    {
    }

    public MainViewModel(IFilePickerService filePicker, IPreviewRepository previewRepository)
    {
        _filePicker = filePicker ?? throw new ArgumentNullException(nameof(filePicker));
        _previewRepository = previewRepository ?? throw new ArgumentNullException(nameof(previewRepository));

        Settings = new ObservableGenerationSettings();
        Settings.PropertyChanged += OnSettingsChanged;

        Items.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasItems));
            OnPropertyChanged(nameof(SelectedSummary));

            // Кнопка экспорта доступна ровно тогда, когда в списке есть файлы. WPF запрашивает
            // CanExecute один раз и перезапрашивает только по событию CanExecuteChanged,
            // поэтому без этой строки кнопка остаётся выключенной и после добавления файлов.
            ExportBatchCommand.NotifyCanExecuteChanged();
        };

        // Список проблем заполняется из фонового отчёта, поэтому уведомление о его непустоте
        // идёт от самой коллекции.
        ExportProblems.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasExportProblems));
        OutputFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GModMaterialStudio");

        // Проверка обновлений запускается не сразу, а через несколько секунд: сначала окно
        // должно открыться и показать список, иначе запуск выглядит как зависание.
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _updateTimer.Tick += OnUpdateTimerTick;
        _updateTimer.Start();
    }

    private void OnUpdateTimerTick(object? sender, EventArgs e)
    {
        _updateTimer.Stop();
        _ = CheckForUpdatesAsync();
    }

    // ============================================================
    // Коллекция и выбор
    // ============================================================

    /// <summary>
    /// Список файлов. Хранит UI-обёртки, а не Core-модели: миниатюра — это BitmapSource,
    /// которого в Core быть не может. Сам файл и его настройки лежат внутри обёртки.
    /// </summary>
    public ObservableCollection<FileItemViewModel> Items { get; } = [];

    /// <summary>Выбранный файл. Это именно Core-модель: с ней работают настройки и экспорт.</summary>
    [ObservableProperty]
    private MaterialProjectItem? _selectedItem;

    /// <summary>Миниатюра выбранного файла, для области предпросмотра и строки состояния.</summary>
    public BitmapSource? ThumbnailBitmap => SelectedItem is not null
        ? Items.FirstOrDefault(i => ReferenceEquals(i.Item, SelectedItem))?.Thumbnail
        : null;

    public bool HasItems => Items.Count > 0;

    public bool HasSelection => SelectedItem is not null;

    /// <summary>Строка под списком: сколько файлов загружено и какой выбран.</summary>
    public string SelectedSummary => Items.Count == 0
        ? "Список пуст: перетащите изображения в левую колонку"
        : $"Файлов: {Items.Count}";

    partial void OnSelectedItemChanged(MaterialProjectItem? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedSummary));
        OnPropertyChanged(nameof(ThumbnailBitmap));

        // Настройки панели сознательно НЕ перезагружаются из выбранного файла.
        // Панель — это общий набор параметров для всего пакета: пользователь настраивает
        // генерацию один раз и применяет её ко всем файлам. Если бы выбор файла подменял
        // панель его значениями, настройки, выставленные до добавления файлов, терялись бы.
        RequestPreviewRefresh();
    }

    // ============================================================
    // Настройки
    // ============================================================

    public ObservableGenerationSettings Settings { get; }

    public IReadOnlyList<SurfaceProp> SurfaceProps { get; } = SurfacePropCatalog.All;

    public IReadOnlyList<SourceShaderType> Shaders { get; } = Enum.GetValues<SourceShaderType>();

    public IReadOnlyList<int> TextureSizes { get; } = [256, 512, 1024, 2048, 4096];

    [ObservableProperty]
    private string _outputFolder = string.Empty;

    partial void OnOutputFolderChanged(string value) => OpenOutputFolderCommand.NotifyCanExecuteChanged();

    /// <summary>Перезаписывать ли уже существующие .vtf и .vmt в каталоге вывода.</summary>
    [ObservableProperty]
    private bool _overwriteExisting = true;

    /// <summary>Суффикс файла карты нормалей. По умолчанию _normal, как принято в материалах Source.</summary>
    [ObservableProperty]
    private string _normalSuffix = "_normal";

    /// <summary>
    /// Проблемы последнего экспорта: файл и причина. Показывается отдельным списком,
    /// потому что «ошибок 3» без подробностей пользователю ничего не даёт.
    /// </summary>
    public ObservableCollection<string> ExportProblems { get; } = [];

    public bool HasExportProblems => ExportProblems.Count > 0;

    partial void OnIsBusyChanged(bool value)
    {
        // Пока идёт экспорт, кнопка запуска блокируется, а отмена становится доступной.
        ExportBatchCommand.NotifyCanExecuteChanged();
        CancelExportCommand.NotifyCanExecuteChanged();
    }

    // ============================================================
    // Предпросмотр
    // ============================================================

    [ObservableProperty]
    private PreviewTab _selectedTab = PreviewTab.Albedo;

    [ObservableProperty]
    private BitmapSource? _previewImage;

    [ObservableProperty]
    private double _zoom = 1.0;

    [ObservableProperty]
    private string _sourceInfo = "Файл не выбран";

    public double ZoomStep { get; } = 0.25;

    public double MinZoom { get; } = 0.25;

    public double MaxZoom { get; } = 8.0;

    /// <summary>
    /// Вкладки предпросмотра как отдельные bool. Так их можно привязать к RadioButton.IsChecked
    /// напрямую, без конвертера: WPF умеет приводить bool к состоянию переключателя сам.
    /// </summary>
    public bool IsAlbedoTab
    {
        get => SelectedTab == PreviewTab.Albedo;
        set
        {
            if (value)
            {
                SelectedTab = PreviewTab.Albedo;
            }
        }
    }

    /// <inheritdoc cref="IsAlbedoTab" />
    public bool IsNormalTab
    {
        get => SelectedTab == PreviewTab.NormalMap;
        set
        {
            if (value)
            {
                SelectedTab = PreviewTab.NormalMap;
            }
        }
    }

    /// <inheritdoc cref="IsAlbedoTab" />
    public bool IsSpecularTab
    {
        get => SelectedTab == PreviewTab.SpecularMask;
        set
        {
            if (value)
            {
                SelectedTab = PreviewTab.SpecularMask;
            }
        }
    }

    partial void OnSelectedTabChanged(PreviewTab value)
    {
        // Все три переключателя должны узнать о смене вкладки, иначе галочка останется на старой.
        OnPropertyChanged(nameof(IsAlbedoTab));
        OnPropertyChanged(nameof(IsNormalTab));
        OnPropertyChanged(nameof(IsSpecularTab));

        RequestPreviewRefresh();
    }

    // ============================================================
    // Состояние операции
    // ============================================================

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage = "Готов к работе";

    [ObservableProperty]
    private double _progressValue;

    // ============================================================
    // Обновления
    // ============================================================

    /// <summary>Версия приложения: показывается в шапке рядом с итогом проверки.</summary>
    public string AppVersionText { get; } =
        "v" + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0");

    /// <summary>Строка в шапке с итогом последней проверки.</summary>
    [ObservableProperty]
    private string _updateStatusText = "Проверка обновлений ещё не выполнялась";

    [ObservableProperty]
    private bool _isCheckingUpdates;

    /// <summary>Текст нижней плашки.</summary>
    [ObservableProperty]
    private string _updateNoticeText = string.Empty;

    [ObservableProperty]
    private bool _isUpdateNoticeVisible;

    /// <summary>Вид плашки: от него зависит цвет и наличие кнопки «Обновить».</summary>
    [ObservableProperty]
    private UpdateNoticeKind _updateNoticeKind = UpdateNoticeKind.Info;

    [ObservableProperty]
    private bool _isDownloadingUpdate;

    [ObservableProperty]
    private double _updateDownloadProgress;

    /// <summary>Кнопка «Обновить» показывается только когда есть что ставить и не идёт скачивание.</summary>
    public bool CanApplyUpdate => UpdateNoticeKind == UpdateNoticeKind.Update &&
                                  _lastUpdateCheck?.CanDownload == true &&
                                  !IsDownloadingUpdate;

    partial void OnIsDownloadingUpdateChanged(bool value)
    {
        OnPropertyChanged(nameof(CanApplyUpdate));
        ApplyUpdateCommand.NotifyCanExecuteChanged();
    }

    partial void OnUpdateNoticeKindChanged(UpdateNoticeKind value)
    {
        OnPropertyChanged(nameof(CanApplyUpdate));
        ApplyUpdateCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsCheckingUpdatesChanged(bool value) => CheckForUpdatesCommand.NotifyCanExecuteChanged();

    /// <summary>
    /// Проверяет обновления. Вызывается и по таймеру после запуска, и кнопкой в шапке.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private async Task CheckForUpdatesAsync()
    {
        IsCheckingUpdates = true;
        UpdateStatusText = "Проверка обновлений…";

        try
        {
            var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);
            var result = await _updateChecker.CheckAsync(current).ConfigureAwait(true);

            _lastUpdateCheck = result;
            UpdateStatusText = BuildStatusText(result);

            switch (result.Status)
            {
                case UpdateStatus.UpdateAvailable:
                    // Плашку с предложением обновления не прячем: её закрывает пользователь.
                    ShowNotice(UpdateNoticeKind.Update, result.Message);
                    break;

                case UpdateStatus.UpToDate:
                    // «Обновлений нет» показывается ненадолго и уходит само.
                    ShowNotice(UpdateNoticeKind.Info, "Обновлений нет", autoHide: true);
                    break;

                default:
                    ShowNotice(UpdateNoticeKind.Error, result.Message);
                    break;
            }
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    private bool CanCheckForUpdates() => !IsCheckingUpdates;

    /// <summary>
    /// Скачивает обновление, распаковывает его и запускает замену файла.
    /// После запуска скрипта приложение закрывается: только так файл можно перезаписать.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanApplyUpdate))]
    private async Task ApplyUpdateAsync()
    {
        if (_lastUpdateCheck is null)
        {
            return;
        }

        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();

        IsDownloadingUpdate = true;
        UpdateDownloadProgress = 0;
        var noticeText = UpdateNoticeText;
        ShowNotice(UpdateNoticeKind.Update, "Скачивание обновления…");

        try
        {
            // Прогресс приходит из фонового потока, Progress переносит его в поток интерфейса.
            var progress = new Progress<double>(value =>
            {
                UpdateDownloadProgress = value;
                UpdateNoticeText = $"Скачивание обновления… {value:F0} %";
            });

            var plan = await UpdateInstaller
                .PrepareAsync(_lastUpdateCheck, progress, _updateCts.Token)
                .ConfigureAwait(true);

            UpdateInstaller.Launch(plan);

            // Приложение обязано закрыться: скрипт ждёт именно этого и только потом копирует файл.
            UpdateNoticeText = "Обновление установится после закрытия программы.";
            Application.Current?.Shutdown();
        }
        catch (OperationCanceledException)
        {
            ShowNotice(UpdateNoticeKind.Error, "Скачивание отменено.");
        }
        catch (Exception ex) when (ex is HttpRequestException
                                   or IOException
                                   or UnauthorizedAccessException
                                   or InvalidDataException
                                   or InvalidOperationException
                                   or System.ComponentModel.Win32Exception)
        {
            UpdateNoticeText = noticeText;
            ShowNotice(UpdateNoticeKind.Error, $"Не удалось обновить: {ex.Message}");
        }
        finally
        {
            IsDownloadingUpdate = false;
            UpdateDownloadProgress = 0;
        }
    }

    /// <summary>Закрывает плашку вручную.</summary>
    [RelayCommand]
    private void DismissUpdateNotice()
    {
        _noticeTimer?.Stop();
        IsUpdateNoticeVisible = false;
    }

    /// <summary>Открывает страницу релизов в браузере.</summary>
    [RelayCommand]
    private void OpenReleasesPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = UpdateSource.Default.ReleasesPageUrl,
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception)
        {
            StatusMessage = $"Не удалось открыть страницу релизов: {ex.Message}";
        }
    }

    /// <summary>Строка в шапке: вердикт и время последней проверки.</summary>
    private static string BuildStatusText(UpdateCheckResult result) => result.Status switch
    {
        UpdateStatus.UpdateAvailable =>
            $"Доступна версия {result.LatestVersion?.ToString(3)} · проверено {result.CheckedAt:HH:mm}",
        UpdateStatus.UpToDate =>
            $"Обновлений нет · проверено {result.CheckedAt:HH:mm}",
        _ =>
            $"Проверка не удалась · {result.CheckedAt:HH:mm}",
    };

    private void ShowNotice(UpdateNoticeKind kind, string text, bool autoHide = false)
    {
        _noticeTimer?.Stop();

        UpdateNoticeKind = kind;
        UpdateNoticeText = text;
        IsUpdateNoticeVisible = true;

        if (!autoHide)
        {
            return;
        }

        // Сообщение об отсутствии обновлений не должно висеть: оно только подтверждает проверку.
        _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer?.Stop();
            IsUpdateNoticeVisible = false;
        };
        _noticeTimer.Start();
    }

    // ============================================================
    // Команды: список файлов
    // ============================================================

    [RelayCommand]
    private async Task AddFilesFromDialogAsync()
    {
        var paths = _filePicker.PickImages();
        if (paths.Count > 0)
        {
            await AddFilesAsync(paths).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Добавляет файлы в список. Вызывается и диалогом, и обработчиком Drag &amp; Drop из MainWindow.xaml.cs.
    /// </summary>
    public async Task AddFilesAsync(IEnumerable<string> paths)
    {
        var added = 0;
        var skipped = 0;

        foreach (var path in paths)
        {
            if (!TryNormalizeImagePath(path, out var fullPath) || ContainsSource(fullPath))
            {
                skipped++;
                continue;
            }

            var item = new MaterialProjectItem(fullPath);

            // Обёртка создаётся с пустой миниатюрой и заменяется на заполненную после чтения файла.
            Items.Add(new FileItemViewModel(item, thumbnail: null));
            added++;

            try
            {
                await LoadItemPreliminaryDataAsync(item).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or NotSupportedException
                                       or InvalidDataException)
            {
                // Битая картинка не должна ронять добавление остальных файлов.
                item.MarkFailed(ex);
            }
        }

        SelectedItem ??= Items.FirstOrDefault()?.Item;
        StatusMessage = skipped > 0
            ? $"Добавлено файлов: {added}, пропущено: {skipped}"
            : $"Добавлено файлов: {added}";
    }

    [RelayCommand]
    private void RemoveSelected()
    {
        if (SelectedItem is null)
        {
            return;
        }

        var selected = SelectedItem;
        var entryToRemove = FindEntry(selected);
        if (entryToRemove is null)
        {
            return;
        }

        var index = Items.IndexOf(entryToRemove);

        // Отписка до освобождения: строка держала обработчик на модели.
        entryToRemove.Detach();
        selected.DisposeImages();
        Items.RemoveAt(index);

        SelectedItem = Items.Count == 0
            ? null
            : Items[Math.Clamp(index, 0, Items.Count - 1)].Item;

        StatusMessage = "Файл убран из списка";
    }

    [RelayCommand]
    private void ClearAll()
    {
        foreach (var entry in Items)
        {
            entry.Detach();
            entry.Item.DisposeImages();
        }

        Items.Clear();
        SelectedItem = null;
        PreviewImage = null;
        SourceInfo = "Файл не выбран";
        StatusMessage = "Список очищен";
    }

    // ============================================================
    // Команды: настройки
    // ============================================================

    [RelayCommand]
    private void ResetSettings()
    {
        CopyIntoSettingsPanel(new GenerationSettings());
        RequestPreviewRefresh();
        StatusMessage = "Настройки сброшены к значениям по умолчанию";
    }

    [RelayCommand]
    private void PickOutputFolder()
    {
        var folder = _filePicker.PickFolder(OutputFolder);
        if (!string.IsNullOrWhiteSpace(folder))
        {
            OutputFolder = folder;
        }
    }

    // ============================================================
    // Команды: зум
    // ============================================================

    [RelayCommand]
    private void ZoomIn() => Zoom = Math.Min(MaxZoom, Zoom + ZoomStep);

    [RelayCommand]
    private void ZoomOut() => Zoom = Math.Max(MinZoom, Zoom - ZoomStep);

    [RelayCommand]
    private void ZoomReset() => Zoom = 1.0;

    [RelayCommand]
    private void FitToWindow() => Zoom = 1.0;

    // ============================================================
    // Команды: экспорт
    // ============================================================

    /// <summary>
    /// Пакетный экспорт. Тяжёлая работа идёт в Core, здесь только сборка задания,
    /// показ прогресса и разбор отчёта.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportBatchAsync()
    {
        _exportCts?.Dispose();
        _exportCts = new CancellationTokenSource();

        IsBusy = true;
        ProgressValue = 0;
        ExportProblems.Clear();
        StatusMessage = "Экспорт запущен";

        // Прогресс приходит из фонового потока, а свойства UI можно менять только в UI-потоке.
        // Progress<T> сам перебрасывает вызов в контекст, в котором создан, то есть в UI.
        var progress = new Progress<ExportProgress>(p =>
        {
            ProgressValue = p.Percent;
            StatusMessage = p.Message;
        });

        try
        {
            var options = new ExportOptions
            {
                AddonRoot = OutputFolder,
                GenerateVmt = Settings.GenerateVmt,
                OverwriteExisting = OverwriteExisting,
                NormalSuffix = NormalSuffix,
            };

            var validation = options.Validate();
            if (validation is not null)
            {
                StatusMessage = validation;
                return;
            }

            var items = BuildExportItems();
            if (items.Count == 0)
            {
                StatusMessage = "Нечего экспортировать: в списке нет пригодных файлов";
                return;
            }

            var summary = await MaterialExporter.ExportAsync(items, options, progress, _exportCts.Token).ConfigureAwait(true);

            ApplyExportResults(summary);
            StatusMessage = summary.Describe();
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Экспорт отменён";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StatusMessage = $"Экспорт не удался: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            ProgressValue = 0;
            ExportBatchCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Отменяет пакетный экспорт. Доступна только пока он идёт.</summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void CancelExport() => _exportCts?.Cancel();

    private bool CanCancel() => IsBusy;

    private bool CanExport() => Items.Count > 0 && !IsBusy;

    /// <summary>
    /// Собирает задание для Core: общие настройки переносятся в каждый элемент,
    /// имя материала нормализуется, непригодные файлы отсеиваются с сообщением.
    /// </summary>
    private List<ExportItem> BuildExportItems()
    {
        var items = new List<ExportItem>(Items.Count);

        foreach (var entry in Items)
        {
            var item = entry.Item;

            if (!item.IsUsable)
            {
                ExportProblems.Add($"{item.DisplayName}: файл не прочитан");
                continue;
            }

            // Общие настройки панели применяются к каждому файлу перед экспортом.
            Settings.SyncTo(item.Settings);

            string materialName;
            try
            {
                materialName = MaterialGenerator.NormalizeMaterialName(item.DisplayName);
            }
            catch (ArgumentException ex)
            {
                ExportProblems.Add($"{item.DisplayName}: {ex.Message}");
                continue;
            }

            items.Add(new ExportItem(item.SourcePath, materialName, item.Settings));
        }

        return items;
    }

    /// <summary>
    /// Переносит отчёт в интерфейс: состояние строк списка и список проблем.
    /// Пользователь должен видеть, какие именно файлы не записались и почему.
    /// </summary>
    private void ApplyExportResults(ExportSummary summary)
    {
        foreach (var result in summary.Results)
        {
            var entry = Items.FirstOrDefault(e => string.Equals(e.Item.SourcePath, result.SourcePath, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                continue;
            }

            if (result.Success)
            {
                entry.Item.MarkReady();
            }
            else
            {
                entry.Item.MarkFailed(new InvalidOperationException(result.ErrorMessage));
                ExportProblems.Add($"{result.MaterialName}: {result.ErrorMessage}");
            }

            // Строка обновляется сама: FileItemViewModel подписана на изменения Core-модели,
            // и подменять элемент коллекции не нужно — это сбрасывало бы выделение.
        }

        OnPropertyChanged(nameof(HasExportProblems));
        OpenOutputFolderCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Открывает каталог вывода в проводнике. Windows-специфично, поэтому здесь, а не в Core.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenOutputFolder))]
    private void OpenOutputFolder()
    {
        try
        {
            if (!Directory.Exists(OutputFolder))
            {
                Directory.CreateDirectory(OutputFolder);
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = OutputFolder,
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            StatusMessage = $"Не удалось открыть папку: {ex.Message}";
        }
    }

    private bool CanOpenOutputFolder() => !string.IsNullOrWhiteSpace(OutputFolder);

    // ============================================================
    // Предпросмотр: отмена предыдущего рендера
    // ============================================================

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Настройки, которые не влияют на картинку, не должны запускать рендер.
        if (e.PropertyName is nameof(ObservableGenerationSettings.GenerateVmt)
            or nameof(ObservableGenerationSettings.GenerateEnvMap)
            or nameof(ObservableGenerationSettings.CompressionLevel))
        {
            return;
        }

        // Превью читает Core-модель, поэтому значения надо перенести туда до рендера.
        if (SelectedItem is not null)
        {
            Settings.SyncTo(SelectedItem.Settings);
        }

        RequestPreviewRefresh();
    }

    /// <summary>
    /// Отменяет текущий рендер и запускает новый с задержкой.
    /// При быстром перетаскивании ползунка до рендера доходит только последнее значение.
    /// </summary>
    public void RequestPreviewRefresh()
    {
        if (_disposed)
        {
            return;
        }

        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = new CancellationTokenSource();
        var token = _previewCts.Token;

        _ = RefreshPreviewDebouncedAsync(token);
    }

    private async Task RefreshPreviewDebouncedAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(PreviewDebounce, cancellationToken).ConfigureAwait(true);
            await RefreshPreviewAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Ожидаемо: пользователь двинул ползунок ещё раз.
        }
    }

    private async Task RefreshPreviewAsync(CancellationToken cancellationToken)
    {
        var item = SelectedItem;
        if (item is null || !item.IsUsable)
        {
            PreviewImage = null;
            SourceInfo = item is null ? "Файл не выбран" : $"Не удалось прочитать: {item.DisplayName}";
            return;
        }

        var tab = SelectedTab;
        var settings = item.Settings;

        try
        {
            var png = await _previewRepository.RenderPreviewAsync(item, tab, settings, cancellationToken).ConfigureAwait(true);

            // Пока рендер шёл, пользователь мог переключиться на другой файл.
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReferenceEquals(item, SelectedItem) || tab != SelectedTab)
            {
                return;
            }

            PreviewImage = WpfImage.FromPngBytes(png);
            SourceInfo = $"{item.DisplayName}{Path.GetExtension(item.SourcePath)} · {item.Settings.MaxTextureSize} px · {(item.HasAlpha ? "DXT5 (альфа)" : "DXT1")}";
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException
                                   or UnauthorizedAccessException
                                   or InvalidDataException)
        {
            item.MarkFailed(ex);
            PreviewImage = null;
            SourceInfo = $"Не удалось прочитать: {item.DisplayName}";
        }
    }

    // ============================================================
    // Загрузка файла
    // ============================================================

    /// <summary>
    /// Готовит элемент после добавления: миниатюра для списка, признак альфы и размер исходника.
    /// Декодирование одно, все три вещи берутся из него.
    /// </summary>
    private async Task LoadItemPreliminaryDataAsync(MaterialProjectItem item)
    {
        var path = item.SourcePath;

        var (thumbnail, hasAlpha, size) = await Task.Run(() =>
        {
            using var source = BitmapLoader.Load(path);
            return (
                Thumbnail: TextureResizer.CreateThumbnail(source, 96),
                HasAlpha: BitmapOperations.HasTransparency(source),
                Size: new SKSizeI(source.Width, source.Height));
        }).ConfigureAwait(true);

        // SKBitmap в списке нарисовать нельзя, поэтому строка получает BitmapSource,
        // а сам битмап остаётся в Core-модели для будущей генерации карт.
        var bitmapSource = WpfImage.ToBitmapSource(thumbnail);
        item.Thumbnail = thumbnail;
        item.HasAlpha = hasAlpha;
        item.MarkReady();

        // Миниатюра ставится прямо в существующую строку, без подмены элемента коллекции:
        // подмена сбрасывала бы выделение в списке, а вместе с ним и превью.
        var entry = FindEntry(item);
        if (entry is not null)
        {
            entry.Thumbnail = bitmapSource;
        }

        if (ReferenceEquals(item, SelectedItem))
        {
            SourceInfo = $"{item.DisplayName}{Path.GetExtension(path)} · {size.Width}x{size.Height}";
            OnPropertyChanged(nameof(ThumbnailBitmap));
        }
    }

    /// <summary>Находит строку списка по Core-модели.</summary>
    private FileItemViewModel? FindEntry(MaterialProjectItem item)
    {
        foreach (var entry in Items)
        {
            if (ReferenceEquals(entry.Item, item))
            {
                return entry;
            }
        }

        return null;
    }

    private bool ContainsSource(string fullPath) =>
        Items.Any(entry => string.Equals(entry.SourcePath, fullPath, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Проверяет и нормализует путь. Не бросает исключений: вызывающий код считает пропуски.
    /// </summary>
    private static bool TryNormalizeImagePath(string? path, out string fullPath)
    {
        fullPath = string.Empty;

        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        string resolved;
        try
        {
            resolved = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        if (!File.Exists(resolved))
        {
            return false;
        }

        // Список поддерживаемых форматов живёт в Core: там же, где их читают.
        if (!BitmapLoader.IsSupported(resolved))
        {
            return false;
        }

        fullPath = resolved;
        return true;
    }

    private void CopyIntoSettingsPanel(GenerationSettings source)
    {
        var copy = ObservableGenerationSettings.FromModel(source);

        // Переносим значения по одному свойству, чтобы не подменять объект Settings:
        // на него уже подписаны привязки в XAML.
        Settings.PropertyChanged -= OnSettingsChanged;
        try
        {
            Settings.MaxTextureSize = copy.MaxTextureSize;
            Settings.AllowUpscale = copy.AllowUpscale;
            Settings.NormalStrength = copy.NormalStrength;
            Settings.NormalSmoothing = copy.NormalSmoothing;
            Settings.FlipNormalGreen = copy.FlipNormalGreen;
            Settings.AddFineDetail = copy.AddFineDetail;
            Settings.SpecularBrightness = copy.SpecularBrightness;
            Settings.SpecularContrast = copy.SpecularContrast;
            Settings.InvertSpecular = copy.InvertSpecular;
            Settings.Brightness = copy.Brightness;
            Settings.Contrast = copy.Contrast;
            Settings.Saturation = copy.Saturation;
            Settings.Gamma = copy.Gamma;
            Settings.GenerateMipmaps = copy.GenerateMipmaps;
            Settings.ForceDxt5 = copy.ForceDxt5;
            Settings.Shader = copy.Shader;
            Settings.SurfaceProp = copy.SurfaceProp;
            Settings.GenerateVmt = copy.GenerateVmt;
            Settings.GenerateEnvMap = copy.GenerateEnvMap;
            Settings.EmbedSpecularInNormalAlpha = copy.EmbedSpecularInNormalAlpha;
            Settings.CompressionLevel = copy.CompressionLevel;
        }
        finally
        {
            Settings.PropertyChanged += OnSettingsChanged;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Таймеры надо остановить до освобождения ресурсов: иначе проверка обновлений
        // может сработать уже после закрытия окна.
        _updateTimer.Stop();
        _updateTimer.Tick -= OnUpdateTimerTick;
        _noticeTimer?.Stop();

        _updateCts?.Cancel();
        _updateCts?.Dispose();

        Settings.PropertyChanged -= OnSettingsChanged;
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _exportCts?.Cancel();
        _exportCts?.Dispose();

        foreach (var entry in Items)
        {
            entry.Item.DisposeImages();
        }

        Items.Clear();
    }
}

/// <summary>
/// Вид нижней плашки. От него зависит и цвет, и то, показывать ли кнопку «Обновить».
/// </summary>
public enum UpdateNoticeKind
{
    /// <summary>Просто сообщение: например, обновлений нет.</summary>
    Info = 0,

    /// <summary>Есть новая версия, можно обновиться.</summary>
    Update = 1,

    /// <summary>Проверить или скачать не удалось.</summary>
    Error = 2,
}

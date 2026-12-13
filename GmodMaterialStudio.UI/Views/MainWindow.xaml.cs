namespace GmodMaterialStudio.UI.Views;

using System.IO;
using System.Windows;
using System.Windows.Media;
using GmodMaterialStudio.Core.Processing;
using GmodMaterialStudio.UI.ViewModels;

/// <summary>
/// Главное окно. В code-behind остаётся только то, что не выражается в XAML:
/// Drag &amp; Drop файлов и подсветка окна при перетаскивании.
/// Вся работа с изображениями идёт через <see cref="MainViewModel"/>.
/// </summary>
// CA1001 требует, чтобы тип с IDisposable-полем сам реализовал IDisposable. Для окна WPF это
// неприменимо: временем жизни управляет WPF, освобождение идёт из Closed, а не через Dispose.
// Подавление намеренное; правило всё равно сработало бы на конструкторе, поэтому охватывает класс.
#pragma warning disable CA1001
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
#pragma warning restore CA1001

    public MainWindow()
    {
        InitializeComponent();

        _viewModel = new MainViewModel();
        DataContext = _viewModel;

        // Закрытие окна обязано освободить неуправляемую память Skia и отменить фоновые рендеры.
        // Подписка снимает себя сама, поэтому окно не остаётся висеть в списке обработчиков.
        Closed += OnWindowClosed;

        // Начальная подсказка берётся из того же списка форматов, что и фильтр перетаскивания.
        DropHint.Text = DropHintText;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        Closed -= OnWindowClosed;
        _viewModel.Dispose();
    }

    /// <summary>
    /// Перетаскивание принимается только в том случае, если среди файлов есть поддерживаемые картинки.
    /// Иначе курсор показывал бы «можно бросить», а дроп молча ничего не делал.
    /// </summary>
    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        var hasImages = TryGetDroppedImages(e, out var images);

        e.Effects = hasImages ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;

        if (hasImages)
        {
            DropHint.Text = $"Отпустите, чтобы добавить: {images.Count}";
            DropHint.Foreground = (Brush)FindResource("AccentBrush");
            LeftPanel.BorderBrush = (Brush)FindResource("AccentBrush");
        }
        else
        {
            ResetDropVisual();
        }
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        ResetDropVisual();

        if (!TryGetDroppedImages(e, out var images))
        {
            return;
        }

        e.Handled = true;

        // Добавление асинхронное: окно не должно замирать на декодировании больших PNG.
        _ = _viewModel.AddFilesAsync(images);
    }

    /// <summary>
    /// Достаёт из DataObject пути к поддерживаемым изображениям.
    /// Папки игнорируются: рекурсивный обход здесь не нужен и легко даёт сюрпризы на большой папке.
    /// </summary>
    private static bool TryGetDroppedImages(DragEventArgs e, out IReadOnlyList<string> images)
    {
        images = [];

        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return false;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
        {
            return false;
        }

        var found = new List<string>();
        foreach (var path in paths)
        {
            if (!File.Exists(path))
            {
                continue;
            }

            // Список форматов живёт в Core: там же, где их читают.
            if (BitmapLoader.IsSupported(path))
            {
                found.Add(path);
            }
        }

        images = found;
        return found.Count > 0;
    }

    private void ResetDropVisual()
    {
        DropHint.Text = DropHintText;
        DropHint.Foreground = (Brush)FindResource("TextSecondaryBrush");
        LeftPanel.BorderBrush = (Brush)FindResource("BorderBrushSoft");
    }

    /// <summary>Подсказка собирается из списка форматов Core, чтобы не разойтись с тем, что реально читается.</summary>
    private static readonly string DropHintText =
        $"Перетащите {string.Join(' ', BitmapLoader.DisplayExtensions.Select(e => "." + e.ToLowerInvariant()))} сюда";
}

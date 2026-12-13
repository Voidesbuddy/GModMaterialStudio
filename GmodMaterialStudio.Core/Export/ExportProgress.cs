namespace GmodMaterialStudio.Core.Export;

/// <summary>
/// Прогресс пакетного экспорта. Отдельный тип, а не кортеж: по нему UI обновляет
/// полосу прогресса и строку состояния, и он должен быть частью контракта Core.
/// </summary>
/// <param name="Percent">Выполнено процентов, от 0 до 100.</param>
/// <param name="Processed">Сколько файлов уже обработано.</param>
/// <param name="Total">Сколько всего файлов в пакете.</param>
/// <param name="Message">Что показать пользователю прямо сейчас.</param>
public readonly record struct ExportProgress(double Percent, int Processed, int Total, string Message);

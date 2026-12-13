namespace GmodMaterialStudio.Core.Update;

/// <summary>Чем закончилась проверка обновлений.</summary>
public enum UpdateStatus
{
    /// <summary>Установлена последняя версия.</summary>
    UpToDate = 0,

    /// <summary>На GitHub лежит версия новее.</summary>
    UpdateAvailable = 1,

    /// <summary>Проверить не удалось: нет сети, GitHub недоступен или ответ непонятен.</summary>
    Failed = 2,
}

/// <summary>
/// Результат проверки. Несёт всё, что нужно интерфейсу: и вердикт, и готовый текст,
/// и данные для скачивания, чтобы окно не ходило в сеть повторно.
/// </summary>
/// <param name="Status">Вердикт проверки.</param>
/// <param name="CurrentVersion">Версия запущенного приложения.</param>
/// <param name="LatestVersion">Версия последнего релиза, если её удалось разобрать.</param>
/// <param name="TagName">Метка релиза как она записана на GitHub, например v1.0.1.</param>
/// <param name="ReleaseUrl">Страница релиза в браузере.</param>
/// <param name="AssetUrl">Прямая ссылка на архив релиза.</param>
/// <param name="AssetName">Имя файла архива.</param>
/// <param name="AssetSize">Размер архива в байтах, 0 если неизвестен.</param>
/// <param name="Message">Готовый текст для интерфейса.</param>
/// <param name="CheckedAt">Когда проверяли: показывается в шапке.</param>
public sealed record UpdateCheckResult(
    UpdateStatus Status,
    Version? CurrentVersion,
    Version? LatestVersion,
    string? TagName,
    string? ReleaseUrl,
    string? AssetUrl,
    string? AssetName,
    long AssetSize,
    string Message,
    DateTimeOffset CheckedAt)
{
    public bool HasUpdate => Status == UpdateStatus.UpdateAvailable;

    /// <summary>Можно ли скачивать: нужен и вердикт, и ссылка на файл.</summary>
    public bool CanDownload => HasUpdate && !string.IsNullOrWhiteSpace(AssetUrl);

    public static UpdateCheckResult Failed(Version currentVersion, string message) =>
        new(UpdateStatus.Failed, currentVersion, null, null, null, null, null, 0, message, DateTimeOffset.Now);
}

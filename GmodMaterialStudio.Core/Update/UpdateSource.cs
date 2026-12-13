namespace GmodMaterialStudio.Core.Update;

/// <summary>
/// Откуда приложение берёт сведения об обновлениях.
/// Одно место, где записаны координаты репозитория: и проверка, и ссылки в интерфейсе
/// должны указывать на один и тот же проект.
/// </summary>
/// <param name="Owner">Владелец репозитория на GitHub.</param>
/// <param name="Repository">Имя репозитория.</param>
public sealed record UpdateSource(string Owner, string Repository)
{
    /// <summary>Репозиторий этого приложения.</summary>
    public static UpdateSource Default { get; } = new("Voidesbuddy", "GModMaterialStudio");

    /// <summary>Страница релизов: её открывает кнопка «Что нового».</summary>
    public string ReleasesPageUrl => $"https://github.com/{Owner}/{Repository}/releases";

    /// <summary>Адрес последнего релиза в API. Проверка идёт без токена, то есть анонимно.</summary>
    public string LatestReleaseApiUrl => $"https://api.github.com/repos/{Owner}/{Repository}/releases/latest";
}

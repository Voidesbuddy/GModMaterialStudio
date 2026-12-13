namespace GmodMaterialStudio.Core.Update;

using System.Net;
using System.Text.Json;

/// <summary>
/// Спрашивает у GitHub последний релиз и сравнивает его версию с текущей.
///
/// Запрос анонимный: без токена и без учётной записи. У анонимных запросов к GitHub
/// есть ограничение по частоте, но одна проверка на запуск в него не упирается.
/// </summary>
public sealed class UpdateChecker
{
    /// <summary>
    /// GitHub не отвечает на запросы без заголовка User-Agent, поэтому он задан на клиенте.
    /// Клиент один на приложение: соединение переиспользуется, а сокеты не копятся.
    /// </summary>
    private static readonly HttpClient SharedClient = CreateClient();

    private readonly UpdateSource _source;
    private readonly HttpClient _client;

    public UpdateChecker(UpdateSource? source = null, HttpClient? client = null)
    {
        _source = source ?? UpdateSource.Default;
        _client = client ?? SharedClient;
    }

    /// <summary>
    /// Проверяет обновление. Исключений не бросает: любая неудача возвращается
    /// результатом со статусом Failed и готовым текстом для интерфейса.
    /// </summary>
    /// <param name="currentVersion">Версия запущенного приложения.</param>
    public async Task<UpdateCheckResult> CheckAsync(Version currentVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);

        try
        {
            using var response = await _client
                .GetAsync(_source.LatestReleaseApiUrl, cancellationToken)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return UpdateCheckResult.Failed(currentVersion,
                    "На GitHub ещё нет ни одного релиза.");
            }

            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                // Так GitHub отвечает, когда исчерпан лимит анонимных запросов.
                return UpdateCheckResult.Failed(currentVersion,
                    "GitHub временно отклонил запрос. Попробуйте позже.");
            }

            if (!response.IsSuccessStatusCode)
            {
                return UpdateCheckResult.Failed(currentVersion,
                    $"GitHub ответил ошибкой {(int)response.StatusCode}.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

            return Parse(document.RootElement, currentVersion);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            // Отмена без запроса отмены означает, что сработал таймаут клиента.
            return UpdateCheckResult.Failed(currentVersion, "GitHub не ответил вовремя.");
        }
        catch (HttpRequestException)
        {
            return UpdateCheckResult.Failed(currentVersion,
                "Не удалось связаться с GitHub. Проверьте подключение к сети.");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return UpdateCheckResult.Failed(currentVersion, "GitHub вернул неожиданный ответ.");
        }
    }

    /// <summary>Разбирает ответ API. Вынесено отдельно, чтобы это можно было проверить без сети.</summary>
    public static UpdateCheckResult Parse(JsonElement root, Version currentVersion)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);

        var tag = GetString(root, "tag_name");
        var latest = ParseVersion(tag);

        if (latest is null)
        {
            return UpdateCheckResult.Failed(currentVersion, "У последнего релиза непонятная версия.");
        }

        var asset = FindAsset(root);
        var normalizedCurrent = Normalize(currentVersion);

        var releaseUrl = GetString(root, "html_url");
        var checkedAt = DateTimeOffset.Now;

        if (latest > normalizedCurrent)
        {
            return new UpdateCheckResult(
                UpdateStatus.UpdateAvailable,
                normalizedCurrent,
                latest,
                tag,
                releaseUrl,
                asset?.Url,
                asset?.Name,
                asset?.Size ?? 0,
                $"Доступна версия {latest.ToString(3)}.",
                checkedAt);
        }

        return new UpdateCheckResult(
            UpdateStatus.UpToDate,
            normalizedCurrent,
            latest,
            tag,
            releaseUrl,
            asset?.Url,
            asset?.Name,
            asset?.Size ?? 0,
            "Установлена последняя версия.",
            checkedAt);
    }

    /// <summary>
    /// Приводит версию к четырём компонентам.
    ///
    /// Без этого сравнение врёт: Version(1,0,0) меньше Version(1,0,0,0), поэтому
    /// один и тот же релиз выглядел бы как обновление, доступное поверх самого себя.
    /// </summary>
    public static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));

    /// <summary>Разбирает метку релиза вида v1.2.3 (возможно, с суффиксом вроде -beta).</summary>
    public static Version? ParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        var text = tag.Trim().TrimStart('v', 'V');

        // Отбрасываем предрелизный суффикс: для сравнения важны только числа.
        var dash = text.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            text = text[..dash];
        }

        return Version.TryParse(text, out var version) ? Normalize(version) : null;
    }

    /// <summary>
    /// Выбирает вложение релиза. Архив предпочтительнее отдельного exe: в нём может лежать
    /// не только исполняемый файл, и распаковка одинакова для любой версии.
    /// </summary>
    private static (string Url, string Name, long Size)? FindAsset(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        (string Url, string Name, long Size)? fallback = null;

        foreach (var asset in assets.EnumerateArray())
        {
            var url = GetString(asset, "browser_download_url");
            var name = GetString(asset, "name");
            if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var size = asset.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var parsed)
                ? parsed
                : 0;

            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                return (url, name, size);
            }

            fallback ??= (url, name, size);
        }

        return fallback;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            // Проверка не должна подвешивать интерфейс, если сеть «есть», но не отвечает.
            Timeout = TimeSpan.FromSeconds(15),
        };

        client.DefaultRequestHeaders.UserAgent.ParseAdd("GModMaterialStudio");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        return client;
    }
}

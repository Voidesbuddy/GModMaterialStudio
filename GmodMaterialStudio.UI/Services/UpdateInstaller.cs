using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security;
using GmodMaterialStudio.Core.Update;
using Microsoft.Win32;

namespace GmodMaterialStudio.UI.Services;

/// <summary>
/// Что подготовлено к установке: где лежит архив, куда распакован, что и куда копировать.
/// </summary>
/// <param name="ArchivePath">Скачанный архив в папке загрузок.</param>
/// <param name="ExtractedFolder">Куда архив распакован.</param>
/// <param name="NewExecutable">Новый исполняемый файл.</param>
/// <param name="TargetExecutable">Текущий исполняемый файл, который надо заменить.</param>
/// <param name="ScriptPath">Скрипт, который выполнит замену после закрытия приложения.</param>
public sealed record UpdateInstallPlan(
    string ArchivePath,
    string ExtractedFolder,
    string NewExecutable,
    string TargetExecutable,
    string ScriptPath);

/// <summary>
/// Скачивает архив релиза, распаковывает его и готовит замену файла.
///
/// Замена делается отдельным скриптом PowerShell, и иначе нельзя: Windows не позволяет
/// перезаписать файл запущенной программы. Скрипт переживает закрытие приложения,
/// дожидается его исчезновения и только потом копирует новый файл на место старого.
///
/// Всё здесь Windows-специфично — папка загрузок из реестра, PowerShell, замена exe, —
/// поэтому код живёт в UI, а в Core осталась только сетевая часть.
/// </summary>
public static class UpdateInstaller
{
    /// <summary>Идентификатор известной папки «Загрузки»: её можно переместить, поэтому берём из реестра.</summary>
    private const string DownloadsFolderRegistryValue = "{374DE290-123F-4565-9164-39C4925E467B}";

    private const string UserShellFoldersKey =
        @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";

    private static readonly HttpClient Client = CreateClient();

    /// <summary>
    /// UTF-8 с меткой порядка байтов. Метка здесь не украшение, а условие работоспособности:
    /// без неё Windows PowerShell читает скрипт как ANSI и портит не-ASCII пути.
    /// </summary>
    private static readonly System.Text.UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    /// <summary>
    /// Скачивает архив обновления и распаковывает его. Владеет скачанным файлом вызывающий код:
    /// архив намеренно остаётся в загрузках, чтобы его можно было поставить руками.
    /// </summary>
    public static async Task<UpdateInstallPlan> PrepareAsync(
        UpdateCheckResult update,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (!update.CanDownload || string.IsNullOrWhiteSpace(update.AssetUrl))
        {
            throw new InvalidOperationException("В релизе нет файла для скачивания.");
        }

        var downloads = GetDownloadsFolder();
        var archiveName = string.IsNullOrWhiteSpace(update.AssetName)
            ? "GModMaterialStudio-update.zip"
            : update.AssetName;
        var archivePath = Path.Combine(downloads, archiveName);

        await DownloadAsync(update.AssetUrl, archivePath, update.AssetSize, progress, cancellationToken)
            .ConfigureAwait(false);

        var version = update.LatestVersion?.ToString(3) ?? "new";
        var target = Environment.ProcessPath
                     ?? throw new InvalidOperationException("Не удалось определить путь к запущенной программе.");

        // Распаковываем в свою папку в LOCALAPPDATA, каждый раз заново:
        // остатки прошлой версии не должны смешиваться с новой.
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GModMaterialStudio");

        var extracted = Path.Combine(root, $"app-{version}");
        if (Directory.Exists(extracted))
        {
            Directory.Delete(extracted, recursive: true);
        }

        Directory.CreateDirectory(extracted);
        ZipFile.ExtractToDirectory(archivePath, extracted, overwriteFiles: true);

        var newExecutable = FindExecutable(extracted, Path.GetFileName(target));
        var scriptPath = Path.Combine(
            Path.GetTempPath(),
            $"gmod-material-studio-update-{Guid.NewGuid():N}.ps1");

        // Скрипт обязательно пишется в UTF-8 с меткой порядка байтов. Windows PowerShell
        // читает файл без метки как ANSI, и любой не-ASCII символ в пути — а LOCALAPPDATA
        // и папка загрузок вполне могут содержать кириллицу в имени пользователя —
        // превратился бы в мусор, а скрипт просто не разобрался бы.
        File.WriteAllText(scriptPath, BuildScript(target, newExecutable, extracted), Utf8WithBom);

        return new UpdateInstallPlan(archivePath, extracted, newExecutable, target, scriptPath);
    }

    /// <summary>
    /// Запускает скрипт замены. После вызова приложение обязано закрыться:
    /// скрипт ждёт именно этого и до тех пор ничего не делает.
    /// </summary>
    public static void Launch(UpdateInstallPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(plan.ScriptPath);

        Process.Start(startInfo);
    }

    /// <summary>
    /// Текст скрипта замены. Пути подставляются в одинарных кавычках, поэтому одинарная
    /// кавычка внутри пути удваивается — иначе скрипт развалится на первом же апострофе в имени папки.
    ///
    /// Литерал с двумя долларами: в таком виде одиночные фигурные скобки остаются текстом,
    /// а вставки значений записываются двойными. Скрипт на PowerShell состоит из скобок,
    /// поэтому без этого пришлось бы экранировать каждую.
    /// </summary>
    public static string BuildScript(string targetExecutable, string newExecutable, string extractedFolder, int? processId = null)
    {
        // Идентификатор процесса — параметр, а не жёстко зашитое значение: так скрипт
        // можно проверить в тесте, не дожидаясь закрытия самой проверяющей программы.
        var pid = processId ?? Environment.ProcessId;

        return $$"""
            # Замена файла запущенной программы. Windows не даёт перезаписать его изнутри,
            # поэтому работа выполняется отдельным процессом уже после закрытия приложения.
            $ErrorActionPreference = 'Stop'

            $appPid  = {{pid}}
            $target  = '{{Escape(targetExecutable)}}'
            $source  = '{{Escape(newExecutable)}}'
            $folder  = '{{Escape(extractedFolder)}}'
            $logPath = Join-Path $env:TEMP 'gmod-material-studio-update.log'

            # Ждём, пока приложение закроется. Две минуты — с запасом на медленное завершение.
            $deadline = (Get-Date).AddMinutes(2)
            while ((Get-Process -Id $appPid -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) {
                Start-Sleep -Milliseconds 250
            }

            # Небольшая пауза: система должна успеть отпустить файл после выхода процесса.
            Start-Sleep -Milliseconds 700

            try {
                Copy-Item -LiteralPath $source -Destination $target -Force
                Start-Process -FilePath $target
            }
            catch {
                # Скорее всего нет прав на запись. Вместо перезапуска открываем папку
                # с распакованной версией, чтобы человек мог поставить её сам.
                try { Add-Content -LiteralPath $logPath -Value $_.Exception.Message } catch { }
                Start-Process -FilePath 'explorer.exe' -ArgumentList ('/select,"' + $source + '"')
            }
            finally {
                # Скрипт удаляет себя: он больше не нужен.
                Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue
            }
            """;
    }

    private static async Task DownloadAsync(
        string url,
        string destination,
        long expectedSize,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await Client
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? expectedSize;

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var target = File.Create(destination);

        var buffer = new byte[81920];
        long written = 0;
        int read;

        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            written += read;

            if (total > 0)
            {
                progress?.Report(Math.Min(100.0, written * 100.0 / total));
            }
        }

        if (written == 0)
        {
            throw new InvalidDataException("Скачанный файл оказался пустым.");
        }
    }

    /// <summary>
    /// Ищет исполняемый файл в распакованной папке. Сначала по имени текущего файла,
    /// иначе берётся единственный найденный exe.
    /// </summary>
    private static string FindExecutable(string folder, string preferredName)
    {
        var executables = Directory.GetFiles(folder, "*.exe", SearchOption.AllDirectories);

        if (executables.Length == 0)
        {
            throw new InvalidDataException("В архиве обновления нет исполняемого файла.");
        }

        var exact = executables.FirstOrDefault(
            path => string.Equals(Path.GetFileName(path), preferredName, StringComparison.OrdinalIgnoreCase));

        return exact ?? executables[0];
    }

    /// <summary>
    /// Папка загрузок. Её положение берётся из реестра: пользователь мог перенести её
    /// на другой диск, и тогда путь по умолчанию указывал бы в никуда.
    /// </summary>
    private static string GetDownloadsFolder()
    {
        try
        {
            if (Registry.GetValue(UserShellFoldersKey, DownloadsFolderRegistryValue, null) is string value &&
                !string.IsNullOrWhiteSpace(value))
            {
                var expanded = Environment.ExpandEnvironmentVariables(value);
                if (Directory.Exists(expanded))
                {
                    return expanded;
                }
            }
        }
        catch (Exception ex) when (ex is SecurityException or IOException or UnauthorizedAccessException)
        {
            // Реестр недоступен — не беда, ниже есть запасной путь.
        }

        var fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads");

        Directory.CreateDirectory(fallback);
        return fallback;
    }

    private static string Escape(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("GModMaterialStudio");

        return client;
    }
}

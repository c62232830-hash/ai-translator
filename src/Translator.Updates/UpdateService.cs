using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Translator.Core.Recognition;
using Translator.Core.Settings;

namespace Translator.Updates;

/// <summary>A newer release published on GitHub.</summary>
public sealed record UpdateInfo(
    Version Version,
    string Tag,
    string ReleaseNotes,
    DateTimeOffset PublishedAt,
    Uri DownloadUrl,
    long Size,
    string? Sha256,
    Uri ReleasePage);

/// <summary>
/// Self-update through GitHub Releases: finds the latest release, downloads Translator_Setup.exe with progress,
/// verifies size + SHA-256 and starts the installer silently (it relaunches the app when done).
/// </summary>
public sealed class UpdateService : IDisposable
{
    public const string DefaultOwner = "c62232830-hash";
    public const string DefaultRepository = "ai-translator";
    public const string InstallerAssetName = "Translator_Setup.exe";
    public static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(12);

    private static readonly Uri GitHubApi = new("https://api.github.com/");

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Uri _latestReleaseUrl;

    public UpdateService(
        Version? currentVersion = null,
        string owner = DefaultOwner,
        string repository = DefaultRepository,
        HttpClient? httpClient = null,
        Uri? apiBase = null)
    {
        CurrentVersion = Normalize(currentVersion ?? GetCurrentVersion());
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _latestReleaseUrl = new Uri(apiBase ?? GitHubApi, $"repos/{owner}/{repository}/releases/latest");
    }

    public Version CurrentVersion { get; }

    public static string DownloadDirectory => Path.Combine(Path.GetTempPath(), "AITranslator-update");

    /// <summary>Version of the running app (assembly version set by `dotnet publish -p:Version=…`).</summary>
    public static Version GetCurrentVersion() =>
        Normalize(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0));

    /// <summary>True when the automatic startup check is enabled and the last one was long enough ago.</summary>
    public static bool ShouldAutoCheck(GeneralSettings settings, DateTime utcNow) =>
        settings.CheckForUpdates
        && (settings.LastUpdateCheckUtc is not { } last || utcNow - last >= AutoCheckInterval || last > utcNow);

    /// <summary>Returns the newer release, or null when the app is up to date / nothing is published yet.</summary>
    public async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));

        using var request = new HttpRequestMessage(HttpMethod.Get, _latestReleaseUrl);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        AddUserAgent(request);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new UpdateException("Сервер обновлений не ответил вовремя. Проверьте подключение к интернету.");
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException("Нет связи с сервером обновлений (GitHub). Проверьте подключение к интернету.", ex);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null; // no published release yet
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new UpdateException("GitHub временно ограничил проверку обновлений. Попробуйте позже.");
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"Не удалось проверить обновления (код {(int)response.StatusCode}).");

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
            var info = ParseRelease(doc.RootElement);
            if (info is null || info.Version <= CurrentVersion)
                return null;

            return info.Sha256 is null ? info with { Sha256 = await TryFetchChecksumAsync(doc.RootElement, cts.Token).ConfigureAwait(false) } : info;
        }
    }

    /// <summary>Downloads the installer into %TEMP%, verifying size and SHA-256. Returns the file path.</summary>
    public async Task<string> DownloadAsync(UpdateInfo update, IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(DownloadDirectory);
        var target = Path.Combine(DownloadDirectory, $"Translator_Setup-{update.Version}.exe");

        if (File.Exists(target) && await IsValidAsync(target, update, ct).ConfigureAwait(false))
        {
            progress?.Report(new DownloadProgress(update.Size, update.Size, 0));
            return target;
        }

        var partial = target + ".part";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, update.DownloadUrl);
            AddUserAgent(request);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"Не удалось скачать обновление (код {(int)response.StatusCode}).");

            var total = response.Content.Headers.ContentLength ?? update.Size;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                long received = 0;
                var clock = Stopwatch.StartNew();
                var lastReport = TimeSpan.Zero;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    sha.AppendData(buffer, 0, read);
                    received += read;
                    if (clock.Elapsed - lastReport >= TimeSpan.FromMilliseconds(100))
                    {
                        lastReport = clock.Elapsed;
                        progress?.Report(new DownloadProgress(received, total, received / Math.Max(0.001, clock.Elapsed.TotalSeconds)));
                    }
                }
                progress?.Report(new DownloadProgress(received, total, received / Math.Max(0.001, clock.Elapsed.TotalSeconds)));

                if (update.Size > 0 && received != update.Size)
                    throw new InvalidDataException("Файл обновления скачан не полностью. Повторите попытку.");
            }

            var hash = Convert.ToHexStringLower(sha.GetHashAndReset());
            if (update.Sha256 is { } expected && !string.Equals(hash, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Файл обновления повреждён: контрольная сумма не совпадает. Повторите загрузку.");

            File.Move(partial, target, overwrite: true);
            return target;
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException("Загрузка обновления прервалась: нет связи с сервером.", ex);
        }
        finally
        {
            if (File.Exists(partial))
                try { File.Delete(partial); } catch (IOException) { /* locked by AV scan; overwritten next time */ }
        }
    }

    /// <summary>
    /// Starts the downloaded installer in silent mode (Windows asks for administrator permission).
    /// The caller must exit the app right after; the installer closes leftovers and relaunches the new version.
    /// </summary>
    public static void StartInstaller(string installerPath)
    {
        var psi = new ProcessStartInfo(installerPath)
        {
            Arguments = "/SILENT /SP- /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS",
            UseShellExecute = true,
        };
        try
        {
            Process.Start(psi);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Установка обновления отменена: не получено разрешение администратора.", ex);
        }
    }

    /// <summary>Removes downloaded installers of versions that are already installed.</summary>
    public void CleanupOldDownloads()
    {
        try
        {
            if (!Directory.Exists(DownloadDirectory)) return;
            foreach (var file in Directory.EnumerateFiles(DownloadDirectory, "Translator_Setup-*"))
            {
                var name = Path.GetFileName(file)["Translator_Setup-".Length..].Replace(".exe.part", "").Replace(".exe", "");
                if (!Version.TryParse(name, out var v) || Normalize(v) <= CurrentVersion)
                    File.Delete(file);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static UpdateInfo? ParseRelease(JsonElement root)
    {
        if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return null;

        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        if (!TryParseVersion(tag, out var version)) return null;

        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (!string.Equals(name, InstallerAssetName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!asset.TryGetProperty("browser_download_url", out var u) || !Uri.TryCreate(u.GetString(), UriKind.Absolute, out var url)) return null;

            var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var sz) ? sz : 0;
            string? sha = null;
            if (asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String && d.GetString() is { } digest
                && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                sha = digest["sha256:".Length..].Trim().ToLowerInvariant();

            var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            var published = root.TryGetProperty("published_at", out var p) && p.TryGetDateTimeOffset(out var dt) ? dt : DateTimeOffset.UtcNow;
            var page = root.TryGetProperty("html_url", out var h) && Uri.TryCreate(h.GetString(), UriKind.Absolute, out var hu) ? hu : url;
            return new UpdateInfo(version, tag, notes, published, url, size, sha, page);
        }
        return null;
    }

    public static bool TryParseVersion(string tag, out Version version)
    {
        var text = tag.Trim().TrimStart('v', 'V');
        var dash = text.IndexOfAny(['-', '+']);
        if (dash >= 0) text = text[..dash];
        if (Version.TryParse(text, out var parsed))
        {
            version = Normalize(parsed);
            return true;
        }
        version = new Version(0, 0, 0);
        return false;
    }

    private static Version Normalize(Version v) => new(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));

    /// <summary>Fallback for releases without asset digests: a "Translator_Setup.exe.sha256" asset.</summary>
    private async Task<string?> TryFetchChecksumAsync(JsonElement root, CancellationToken ct)
    {
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (!string.Equals(asset.GetProperty("name").GetString(), InstallerAssetName + ".sha256", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, asset.GetProperty("browser_download_url").GetString());
                AddUserAgent(request);
                using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                var text = (await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
                var hex = text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex.ToLowerInvariant() : null;
            }
            catch (HttpRequestException)
            {
                return null;
            }
        }
        return null;
    }

    private static async Task<bool> IsValidAsync(string path, UpdateInfo update, CancellationToken ct)
    {
        var length = new FileInfo(path).Length;
        if (update.Size > 0 && length != update.Size) return false;
        if (update.Sha256 is null) return false; // can't prove it's intact — download again
        await using var stream = File.OpenRead(path);
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
        return string.Equals(hash, update.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private void AddUserAgent(HttpRequestMessage request) =>
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("AI-Translator-Updater", CurrentVersion.ToString(3)));

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}

/// <summary>User-facing (Russian) update error.</summary>
public sealed class UpdateException : Exception
{
    public UpdateException(string message, Exception? inner = null) : base(message, inner) { }
}

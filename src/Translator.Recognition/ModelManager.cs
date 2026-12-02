using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Translator.Core.Recognition;

namespace Translator.Recognition;

/// <summary>
/// Downloads, verifies and removes Whisper ggml models.
/// Downloads go to "&lt;file&gt;.part" (resumable via HTTP Range), are SHA-256 verified and then atomically renamed.
/// </summary>
public sealed class ModelManager : IModelManager
{
    private const int MaxConsecutiveFailures = 3;
    private const int BufferSize = 1 << 20;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(100);

    private static readonly HttpClient Http = CreateHttpClient();

    private readonly ConcurrentDictionary<string, byte> _activeDownloads = new(StringComparer.OrdinalIgnoreCase);

    public ModelManager(string? modelsDirectory = null)
    {
        ModelsDirectory = Path.GetFullPath(string.IsNullOrWhiteSpace(modelsDirectory) ? DefaultModelsDirectory : modelsDirectory);
    }

    public static string DefaultModelsDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RealtimeTranslator", "Models");

    public IReadOnlyList<WhisperModelInfo> Catalog => ModelCatalog.All;

    public string ModelsDirectory { get; }

    public string GetModelPath(string modelId) => Path.Combine(ModelsDirectory, ModelCatalog.Get(modelId).FileName);

    public bool IsInstalled(string modelId)
    {
        var model = ModelCatalog.Find(modelId);
        if (model is null) return false;
        var file = new FileInfo(Path.Combine(ModelsDirectory, model.FileName));
        return file.Exists && file.Length == model.SizeBytes;
    }

    public async Task<bool> VerifyAsync(string modelId, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!IsInstalled(modelId)) return false;
        var model = ModelCatalog.Get(modelId);
        var hash = await FileHasher.ComputeSha256Async(GetModelPath(modelId), progress, ct).ConfigureAwait(false);
        return string.Equals(hash, model.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    public void Delete(string modelId)
    {
        var path = GetModelPath(modelId);
        File.Delete(path);
        File.Delete(PartPath(path));
    }

    public async Task DownloadAsync(string modelId, IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        var model = ModelCatalog.Get(modelId);
        if (!_activeDownloads.TryAdd(model.Id, 0))
            throw new InvalidOperationException($"Модель «{model.DisplayName}» уже загружается.");

        try
        {
            if (IsInstalled(model.Id))
            {
                progress?.Report(new DownloadProgress(model.SizeBytes, model.SizeBytes, 0));
                return;
            }

            Directory.CreateDirectory(ModelsDirectory);
            var finalPath = GetModelPath(model.Id);
            var partPath = PartPath(finalPath);

            await DownloadWithRetriesAsync(model, partPath, progress, ct).ConfigureAwait(false);

            var hash = await FileHasher.ComputeSha256Async(partPath, null, ct).ConfigureAwait(false);
            if (!string.Equals(hash, model.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(partPath);
                throw new InvalidDataException(
                    $"Файл модели «{model.DisplayName}» повреждён: контрольная сумма SHA-256 не совпадает. " +
                    "Повреждённый файл удалён, повторите загрузку.");
            }

            File.Move(partPath, finalPath, overwrite: true);
        }
        finally
        {
            _activeDownloads.TryRemove(model.Id, out _);
        }
    }

    private static async Task DownloadWithRetriesAsync(
        WhisperModelInfo model, string partPath, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var failures = 0;
        while (true)
        {
            var before = FileLength(partPath);
            try
            {
                await DownloadAttemptAsync(model, partPath, progress, ct).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (IsTransient(ex, ct))
            {
                // An attempt that made progress resets the counter: only consecutive failures count.
                failures = FileLength(partPath) > before ? 1 : failures + 1;
                if (failures >= MaxConsecutiveFailures)
                    throw new HttpRequestException(
                        $"Не удалось загрузить модель «{model.DisplayName}»: ошибка сети ({ex.Message}). " +
                        "Проверьте подключение к интернету и повторите — загрузка продолжится с места остановки.", ex);

                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, failures - 1)), ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task DownloadAttemptAsync(
        WhisperModelInfo model, string partPath, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var total = model.SizeBytes;
        var existing = FileLength(partPath);
        if (existing > total)
        {
            File.Delete(partPath);
            existing = 0;
        }
        if (existing == total)
        {
            progress?.Report(new DownloadProgress(total, total, 0));
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, model.Url);
        if (existing > 0) request.Headers.Range = new RangeHeaderValue(existing, null);

        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            // The partial file does not match the server copy; start over on the next attempt.
            File.Delete(partPath);
            throw new HttpRequestException("Сервер отклонил продолжение загрузки.", null, response.StatusCode);
        }
        response.EnsureSuccessStatusCode();

        var resumed = response.StatusCode == HttpStatusCode.PartialContent;
        if (!resumed) existing = 0;

        await using var file = new FileStream(partPath, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write,
            FileShare.None, BufferSize, FileOptions.Asynchronous);
        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

        var meter = new ProgressMeter(progress, existing, total, ProgressInterval);
        meter.Report(force: true);

        var buffer = new byte[BufferSize];
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        while (true)
        {
            readCts.CancelAfter(ReadTimeout);
            int read;
            try
            {
                read = await body.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("Сервер перестал отвечать во время загрузки.");
            }
            if (read == 0) break;

            await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            meter.Add(read);
        }
        await file.FlushAsync(ct).ConfigureAwait(false);
        meter.Report(force: true);

        if (meter.Received != total)
            throw new IncompleteDownloadException($"Соединение прервано: получено {meter.Received} из {total} байт.");
    }

    private static bool IsTransient(Exception ex, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return false;
        return ex switch
        {
            HttpRequestException { StatusCode: null } => true,
            HttpRequestException { StatusCode: var code } => (int)code! >= 500
                || code is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or HttpStatusCode.RequestedRangeNotSatisfiable,
            TimeoutException => true,
            TaskCanceledException => true, // HttpClient timeout, not user cancellation
            IOException { InnerException: SocketException or HttpRequestException } => true,
            IncompleteDownloadException => true,
            _ => false,
        };
    }

    private static long FileLength(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? info.Length : 0;
    }

    private static string PartPath(string finalPath) => finalPath + ".part";

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RealtimeTranslator/1.0");
        return client;
    }

    private sealed class IncompleteDownloadException(string message) : IOException(message);

    /// <summary>Tracks received bytes and reports throttled progress with a smoothed transfer speed.</summary>
    private sealed class ProgressMeter(IProgress<DownloadProgress>? progress, long received, long total, TimeSpan interval)
    {
        private readonly long _startedAtTicks = Environment.TickCount64;
        private long _lastReportTicks = Environment.TickCount64;
        private long _lastReportBytes = received;
        private double _speed;

        public long Received { get; private set; } = received;

        public void Add(int bytes)
        {
            Received += bytes;
            Report(force: false);
        }

        public void Report(bool force)
        {
            if (progress is null) return;
            var now = Environment.TickCount64;
            var elapsedMs = now - _lastReportTicks;
            if (!force && elapsedMs < interval.TotalMilliseconds) return;

            if (elapsedMs > 0)
            {
                var instant = (Received - _lastReportBytes) * 1000.0 / elapsedMs;
                // Exponential smoothing; the first second uses the raw value so the UI shows a speed quickly.
                _speed = now - _startedAtTicks < 1000 || _speed == 0 ? instant : _speed * 0.8 + instant * 0.2;
            }
            _lastReportTicks = now;
            _lastReportBytes = Received;
            progress.Report(new DownloadProgress(Received, total, _speed));
        }
    }
}

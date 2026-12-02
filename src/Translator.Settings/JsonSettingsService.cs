using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Translator.Core.Settings;

namespace Translator.Settings;

/// <summary>
/// Persists <see cref="AppSettings"/> as indented JSON in settings.json.
/// Writes are atomic (temp file + replace), a corrupt file is backed up and replaced by defaults,
/// values are clamped to valid ranges after every load, and API keys are DPAPI-protected at rest.
/// </summary>
public sealed class JsonSettingsService : ISettingsService
{
    public const string FileName = "settings.json";

    private static readonly JsonSerializerOptions SerializerOptions = CreateSerializerOptions();

    private readonly object _sync = new();
    private AppSettings _current = new();

    public JsonSettingsService(string? directory = null)
    {
        SettingsDirectory = Path.GetFullPath(string.IsNullOrWhiteSpace(directory) ? DefaultDirectory : directory);
        SettingsFilePath = Path.Combine(SettingsDirectory, FileName);
    }

    public static string DefaultDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "RealtimeTranslator");

    public AppSettings Current
    {
        get { lock (_sync) return _current; }
    }

    public string SettingsDirectory { get; }

    public string SettingsFilePath { get; }

    /// <summary>Full path of the backup made the last time a corrupt settings file was found, otherwise null.</summary>
    public string? LastCorruptBackupPath { get; private set; }

    public event EventHandler? Changed;

    public void Load()
    {
        lock (_sync)
        {
            _current = ReadFromDisk();
        }
    }

    public void Save()
    {
        lock (_sync)
        {
            SettingsValidator.Normalize(_current);
            Directory.CreateDirectory(SettingsDirectory);

            var node = JsonSerializer.SerializeToNode(_current, SerializerOptions)
                       ?? throw new InvalidOperationException("Settings serialized to null.");
            ApiKeyProtector.TransformKeys(node, ApiKeyProtector.Protect);
            var json = node.ToJsonString(SerializerOptions);

            WriteAtomically(json);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private AppSettings ReadFromDisk()
    {
        if (!File.Exists(SettingsFilePath)) return new AppSettings();

        string json;
        try
        {
            json = File.ReadAllText(SettingsFilePath, Encoding.UTF8);
        }
        catch (IOException)
        {
            return new AppSettings();
        }
        catch (UnauthorizedAccessException)
        {
            return new AppSettings();
        }

        try
        {
            var node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            if (node is not JsonObject) throw new JsonException("Settings root is not a JSON object.");

            ApiKeyProtector.TransformKeys(node, ApiKeyProtector.Unprotect);
            var settings = node.Deserialize<AppSettings>(SerializerOptions) ?? new AppSettings();
            SettingsValidator.Normalize(settings);
            return settings;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException
                                       or FormatException or ArgumentException)
        {
            BackupCorruptFile();
            return new AppSettings();
        }
    }

    private void BackupCorruptFile()
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var backupPath = Path.Combine(SettingsDirectory, $"settings.corrupt-{stamp}.json");
        try
        {
            File.Move(SettingsFilePath, backupPath, overwrite: true);
            LastCorruptBackupPath = backupPath;
        }
        catch (IOException)
        {
            LastCorruptBackupPath = null;
        }
        catch (UnauthorizedAccessException)
        {
            LastCorruptBackupPath = null;
        }
    }

    private void WriteAtomically(string json)
    {
        var tempPath = SettingsFilePath + ".tmp";
        using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None,
                   bufferSize: 4096, FileOptions.WriteThrough))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
        {
            writer.Write(json);
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }

        try
        {
            if (File.Exists(SettingsFilePath))
            {
                try
                {
                    File.Replace(tempPath, SettingsFilePath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                catch (Exception ex) when (ex is PlatformNotSupportedException or IOException or UnauthorizedAccessException)
                {
                    // File.Replace fails on some volumes (EFS/redirected folders: "Unable to remove the file to be replaced").
                    // A plain overwrite-move is still a single rename on NTFS.
                    File.Move(tempPath, SettingsFilePath, overwrite: true);
                }
            }
            else
            {
                File.Move(tempPath, SettingsFilePath, overwrite: true);
            }
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals | JsonNumberHandling.AllowReadingFromString,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}

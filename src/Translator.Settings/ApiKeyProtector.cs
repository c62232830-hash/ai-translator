using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Translator.Core.Settings;

namespace Translator.Settings;

/// <summary>
/// Protects API keys at rest with Windows DPAPI (CurrentUser scope). Protected values are stored as "dpapi:&lt;base64&gt;".
/// Plaintext values found on disk (e.g. hand-edited) are accepted on load and get protected on the next save.
/// </summary>
internal static class ApiKeyProtector
{
    private const string Prefix = "dpapi:";
    private const string TranslationSection = nameof(AppSettings.Translation);

    private static readonly string[] KeyProperties =
    [
        nameof(TranslationSettings.DeepLApiKey),
        nameof(TranslationSettings.OpenAiApiKey),
        nameof(TranslationSettings.GeminiApiKey),
        nameof(TranslationSettings.LibreTranslateApiKey),
    ];

    // Ties the ciphertext to this application so other DPAPI consumers of the same user cannot trivially reuse it.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RealtimeTranslator.Settings.ApiKey.v1");

    public static void TransformKeys(JsonNode root, Func<string, string> transform)
    {
        if (root is not JsonObject rootObject) return;
        if (FindProperty(rootObject, TranslationSection) is not JsonObject translation) return;

        foreach (var keyName in KeyProperties)
        {
            var actualName = FindPropertyName(translation, keyName);
            if (actualName is null) continue;
            if (translation[actualName] is JsonValue value && value.TryGetValue<string>(out var text))
            {
                translation[actualName] = transform(text);
            }
        }
    }

    public static string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return "";
        var cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(plaintext), Entropy, DataProtectionScope.CurrentUser);
        return Prefix + Convert.ToBase64String(cipher);
    }

    /// <summary>Decrypts a stored value. Values that cannot be decrypted (other user/machine, damaged) become empty.</summary>
    public static string Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return stored;
        try
        {
            var cipher = Convert.FromBase64String(stored[Prefix.Length..]);
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return "";
        }
    }

    private static JsonNode? FindProperty(JsonObject obj, string name)
    {
        var actual = FindPropertyName(obj, name);
        return actual is null ? null : obj[actual];
    }

    private static string? FindPropertyName(JsonObject obj, string name)
    {
        foreach (var property in obj)
        {
            if (string.Equals(property.Key, name, StringComparison.OrdinalIgnoreCase)) return property.Key;
        }
        return null;
    }
}

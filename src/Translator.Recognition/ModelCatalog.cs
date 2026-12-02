using Translator.Core.Recognition;

namespace Translator.Recognition;

/// <summary>
/// Whisper ggml models published at huggingface.co/ggerganov/whisper.cpp.
/// Sizes and SHA-256 hashes are the LFS metadata of the repository (main branch).
/// </summary>
public static class ModelCatalog
{
    public const string RecommendedModelId = "large-v3-turbo-q5_0";

    private const string BaseUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/";

    public static IReadOnlyList<WhisperModelInfo> All { get; } =
    [
        Model("large-v3-turbo-q5_0", "Large v3 Turbo (Q5)", "ggml-large-v3-turbo-q5_0.bin",
            574_041_195, "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2",
            "Лучший баланс качества и скорости, ~550 МБ. Рекомендуется для видеокарт RTX.",
            recommended: true),
        Model("large-v3-turbo", "Large v3 Turbo", "ggml-large-v3-turbo.bin",
            1_624_555_275, "1fc70f774d38eb169993ac391eea357ef47c88757ef72ee5943879b7e8e2bc69",
            "Полная точность Turbo, ~1,6 ГБ. Чуть точнее Q5, но требует больше видеопамяти."),
        Model("medium-q5_0", "Medium (Q5)", "ggml-medium-q5_0.bin",
            539_212_467, "19fea4b380c3a618ec4723c3eef2eb785ffba0d0538cf43f8f235e7b3b34220f",
            "Хорошее качество, ~515 МБ. Медленнее Turbo, подходит как запасной вариант."),
        Model("small", "Small", "ggml-small.bin",
            487_601_967, "1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b",
            "Быстрая модель, ~465 МБ. Подходит для слабых видеокарт и работы на процессоре."),
        Model("base", "Base", "ggml-base.bin",
            147_951_465, "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe",
            "Очень быстрая, ~140 МБ. Заметно ниже качество, для слабых компьютеров."),
        Model("tiny", "Tiny", "ggml-tiny.bin",
            77_691_713, "be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21",
            "Самая маленькая, ~75 МБ. Только для проверки работы, качество низкое."),
    ];

    public static WhisperModelInfo? Find(string modelId) =>
        All.FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase));

    public static WhisperModelInfo Get(string modelId) =>
        Find(modelId) ?? throw new ArgumentException($"Неизвестная модель распознавания: «{modelId}».", nameof(modelId));

    private static WhisperModelInfo Model(
        string id, string displayName, string fileName, long size, string sha256, string description, bool recommended = false) =>
        new(id, displayName, fileName, BaseUrl + fileName, size, sha256, description, recommended);
}

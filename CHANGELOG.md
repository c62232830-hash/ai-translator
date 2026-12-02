# Changelog

Все заметные изменения проекта описываются в этом файле.
Формат основан на [Keep a Changelog](https://keepachangelog.com/ru/1.1.0/), версии следуют [Semantic Versioning](https://semver.org/lang/ru/).

## [Unreleased]

## [1.0.0] - 2026-12-02

Первый публичный релиз.

### Добавлено

- Распознавание речи в реальном времени с помощью Whisper (whisper.cpp / Whisper.net) на GPU через Vulkan (обычный драйвер; CUDA — опционально, нужен CUDA 13 runtime) с автоматическим откатом на CPU.
- Загрузка моделей Whisper из приложения (по умолчанию Large v3 Turbo Q5, ~550 МБ) с докачкой и выбором других моделей.
- Захват системного звука (WASAPI loopback) и микрофона.
- Автоматическое определение языка речи.
- Провайдеры перевода: Google Translate (с автоматическим fallback на MyMemory), MyMemory, DeepL, Google Gemini, OpenAI-совместимые API (включая Ollama и LM Studio), LibreTranslate.
- Оверлей субтитров поверх всех окон с настройкой внешнего вида и положения.
- Игровой режим: click-through субтитры для игр в режиме borderless windowed.
- История переводов в SQLite с поиском и очисткой.
- Глобальные горячие клавиши: `Ctrl+Shift+T` (старт/стоп), `Ctrl+Shift+O` (оверлей), `Ctrl+Shift+G` (игровой режим), `Ctrl+Shift+H` (оригинал), `Ctrl+Shift+C` (копировать перевод).
- Шифрование API-ключей с помощью Windows DPAPI.
- Иконка в трее, логи в `%LOCALAPPDATA%\RealtimeTranslator\logs`.
- Установщик Inno Setup (русский, украинский, английский) и portable-архив; self-contained сборка — установка .NET не требуется.

[Unreleased]: https://github.com/c62232830-hash/ai-translator/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/c62232830-hash/ai-translator/releases/tag/v1.0.0

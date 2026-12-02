# AI Translator

**Синхронный перевод речи в реальном времени для Windows 10/11** — слушает звук системы (игры, видео, созвоны) или микрофон, распознаёт речь локально на видеокарте с помощью Whisper и показывает перевод субтитрами поверх любых окон.

[![Build](https://github.com/c62232830-hash/ai-translator/actions/workflows/build.yml/badge.svg)](https://github.com/c62232830-hash/ai-translator/actions/workflows/build.yml)
[![Release](https://img.shields.io/github/v/release/c62232830-hash/ai-translator?display_name=tag&sort=semver)](https://github.com/c62232830-hash/ai-translator/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D6)

[English version below](#english)

---

## Возможности

- **Распознавание речи в реальном времени на GPU** — Whisper (whisper.cpp через Whisper.net). На видеокартах NVIDIA (а также AMD/Intel) используется **Vulkan с обычным драйвером** — ничего дополнительно ставить не нужно; без GPU работает на CPU.
- **Два источника звука** — системный звук (WASAPI loopback: всё, что вы слышите) и микрофон.
- **Автоопределение языка** речи.
- **Провайдеры перевода:**
  - Google Translate (бесплатно, без ключа; при ограничениях автоматически переключается на MyMemory);
  - MyMemory;
  - DeepL (нужен API-ключ);
  - Google Gemini (нужен API-ключ);
  - любые OpenAI-совместимые API, включая локальные **Ollama** и **LM Studio**;
  - LibreTranslate (в том числе собственный сервер).
- **Оверлей** — полупрозрачные субтитры поверх всех окон, настраиваемые шрифт, размер, цвет и положение.
- **Игровой режим** — субтитры «пропускают» клики мыши (click-through) и не мешают играть; работает с играми в режиме *borderless windowed* («оконный без рамки»).
- **История переводов** в локальной базе SQLite с поиском.
- **Глобальные горячие клавиши** (см. таблицу ниже), их можно переназначить.
- **Установщик без зависимостей** — .NET устанавливать не нужно, всё включено.

## Скриншоты

> Скриншоты добавляет мейнтейнер в папку [`docs/screenshots/`](docs/screenshots/).
> Когда они появятся, раскомментируйте строки ниже.

<!--
![Главное окно](docs/screenshots/main-window.png)
![Оверлей в игре](docs/screenshots/overlay-gaming.png)
![Настройки](docs/screenshots/settings.png)
-->

## Установка

1. Откройте страницу [Releases](https://github.com/c62232830-hash/ai-translator/releases/latest).
2. Скачайте **`Translator_Setup.exe`** и запустите его.
3. Следуйте шагам мастера установки (русский, украинский или английский язык).

Также в релизе есть portable-архив `Translator_Portable_<версия>.zip` — распакуйте его в папку с **коротким путём** (например, `C:\AITranslator`) и запустите `Translator.exe`.

> Windows SmartScreen может предупредить о неизвестном издателе, так как установщик не подписан цифровой подписью. Нажмите «Подробнее» → «Выполнить в любом случае».

## Первый запуск

При первом запуске программа предложит скачать модель распознавания речи **Whisper Large v3 Turbo (Q5) — около 550 МБ**. Модель загружается один раз с Hugging Face и хранится в `%LOCALAPPDATA%\RealtimeTranslator`. В настройках можно выбрать другую модель (меньше и быстрее или больше и точнее).

## Использование

1. Выберите **источник звука**: «Системный звук» или «Микрофон».
2. Выберите **язык перевода** (язык речи определяется автоматически, но его можно задать вручную).
3. Выберите **провайдера перевода** и при необходимости введите API-ключ.
4. Нажмите **«Старт»** или `Ctrl+Shift+T`.
5. Включите **оверлей** (`Ctrl+Shift+O`), чтобы видеть субтитры поверх других окон. Для игр включите **игровой режим** (`Ctrl+Shift+G`).

### Горячие клавиши

| Сочетание        | Действие                                   |
|------------------|--------------------------------------------|
| `Ctrl+Shift+T`   | Запустить / остановить перевод             |
| `Ctrl+Shift+O`   | Показать / скрыть оверлей                  |
| `Ctrl+Shift+G`   | Включить / выключить игровой режим         |
| `Ctrl+Shift+H`   | Показать / скрыть оригинальный текст       |
| `Ctrl+Shift+C`   | Скопировать последний перевод              |

Все сочетания можно переназначить в настройках.

## Системные требования

- Windows 10 (1809+) или Windows 11, **x64**.
- **Рекомендуется видеокарта NVIDIA** (GTX 10xx и новее) с обычным драйвером — распознавание идёт на GPU через Vulkan. Видеокарты AMD/Intel с поддержкой Vulkan тоже подходят.
- Без подходящей видеокарты программа работает на **CPU** — медленнее, лучше выбрать модель поменьше.
- ~1 ГБ свободного места (программа + модель), больше — для крупных моделей.
- Интернет — для загрузки модели и для онлайн-провайдеров перевода.

## Конфиденциальность

- **Распознавание речи выполняется полностью локально** — звук никуда не отправляется.
- **Распознанный текст отправляется выбранному провайдеру перевода** (Google, MyMemory, DeepL, Gemini, OpenAI-совместимый сервер, LibreTranslate). Для полностью офлайн-режима используйте локальный сервер Ollama / LM Studio / LibreTranslate.
- API-ключи хранятся локально и шифруются средствами Windows (DPAPI, привязка к учётной записи пользователя).
- История переводов хранится только локально (SQLite) и может быть очищена в любой момент.
- Программа не собирает телеметрию.

## Сборка из исходников

Требования:

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) (только для сборки установщика): `winget install JRSoftware.InnoSetup`

```powershell
git clone https://github.com/c62232830-hash/ai-translator.git
cd ai-translator
.\build.ps1                    # Translator_Setup.exe + portable zip
.\build.ps1 -Version 1.2.3     # с указанием версии
.\build.ps1 -SkipInstaller     # только self-contained publish
```

Результат:

- `artifacts\Translator_Setup.exe` — установщик;
- `artifacts\Translator_Portable_<версия>.zip` — portable-версия (self-contained win-x64);
- `%TEMP%\AITranslator-build\publish\` — распакованная сборка `Translator.exe` (короткий путь нужен из-за ограничения MAX_PATH для нативных библиотек Whisper).

Для разработки достаточно открыть `src\Translator.App\Translator.App.csproj` в Visual Studio 2026 / Rider или выполнить `dotnet run --project src\Translator.App`.

## Структура проекта

| Проект                          | Назначение                                                        |
|---------------------------------|-------------------------------------------------------------------|
| `src/Translator.Core`           | Общие модели, интерфейсы, настройки                               |
| `src/Translator.Audio`          | Захват звука: WASAPI loopback и микрофон (NAudio)                 |
| `src/Translator.Recognition`    | Распознавание речи: Whisper.net (CUDA / Vulkan / CPU), загрузка моделей |
| `src/Translator.Translation`    | Провайдеры перевода, кэш, fallback                                |
| `src/Translator.History`        | История переводов в SQLite                                        |
| `src/Translator.Settings`       | Хранение настроек, защита API-ключей (DPAPI)                      |
| `src/Translator.Overlay`        | Окно субтитров, игровой режим (click-through)                     |
| `src/Translator.App`            | WPF-приложение: UI, трей, горячие клавиши                          |
| `tests/*`                       | Консольные smoke-тесты                                            |
| `installer/Translator.iss`      | Скрипт установщика Inno Setup                                     |
| `site/`                         | Сайт проекта (GitHub Pages)                                       |

## FAQ

**Субтитры не видны поверх игры.**
Оверлей не может отображаться поверх игр в режиме *эксклюзивного полноэкранного* режима (exclusive fullscreen) — это ограничение Windows. Переключите игру в режим «оконный без рамки» (borderless windowed / «полноэкранный в окне»).

**Чем отличаются бэкенды CUDA и Vulkan?**
**Vulkan** работает с обычным драйвером NVIDIA (а также AMD/Intel), ничего дополнительно устанавливать не нужно — это основной режим на видеокартах NVIDIA. Бэкенд **CUDA** в Whisper.net требует установленного **CUDA 13 runtime**; без него программа автоматически использует Vulkan, а при отсутствии Vulkan — CPU. Устанавливать CUDA ради программы не нужно.

**Перевод через Google перестал работать.**
Бесплатный эндпоинт Google может временно ограничивать запросы (HTTP 429). В этом случае программа автоматически переключается на MyMemory. Для стабильной работы используйте DeepL, Gemini или локальную модель.

**Где лежат логи?**
`%LOCALAPPDATA%\RealtimeTranslator\logs` — приложите свежий лог к issue при сообщении об ошибке.

**Как удалить все данные?**
Деинсталлятор предложит удалить загруженные модели, историю и настройки. Вручную: папки `%LOCALAPPDATA%\RealtimeTranslator` и `%APPDATA%\RealtimeTranslator`.

## Участие в разработке

См. [CONTRIBUTING.md](CONTRIBUTING.md). Об уязвимостях — [SECURITY.md](SECURITY.md). История изменений — [CHANGELOG.md](CHANGELOG.md).

## Лицензия

[MIT](LICENSE). Используемые компоненты распространяются под собственными лицензиями: whisper.cpp / Whisper.net (MIT), модели Whisper (MIT), NAudio (MIT), Microsoft.Data.Sqlite (MIT).

---

<a id="english"></a>

## English

**AI Translator** is a real-time speech translator for Windows 10/11. It captures system audio (games, videos, calls) or the microphone, recognizes speech **locally on your GPU** with Whisper (whisper.cpp via Whisper.net; Vulkan on the regular GPU driver, CPU fallback), and shows translated subtitles in an always-on-top overlay.

**Features:** automatic language detection; translation via Google (falls back to MyMemory), MyMemory, DeepL, Google Gemini, any OpenAI-compatible API (including local Ollama / LM Studio), LibreTranslate; subtitle overlay; Gaming Mode with click-through subtitles for borderless-windowed games; searchable SQLite history; global hotkeys `Ctrl+Shift+T/O/G/H/C`; self-contained installer — no .NET install required.

**Install:** download `Translator_Setup.exe` (or the portable `Translator_Portable_<version>.zip`) from [Releases](https://github.com/c62232830-hash/ai-translator/releases/latest). On first run the app downloads the Whisper model (~550 MB).

**Requirements:** Windows 10/11 x64; an NVIDIA GPU is recommended — it runs via Vulkan with the regular driver (the optional CUDA backend needs the CUDA 13 runtime); CPU-only works, just slower.

**Privacy:** speech recognition is fully local; only the recognized text is sent to the translation provider you choose. API keys are encrypted with Windows DPAPI.

**Build:** install the .NET 10 SDK and Inno Setup 6, then run `.\build.ps1` → `artifacts\Translator_Setup.exe` and `artifacts\Translator_Portable_<version>.zip`.

**Known limitation:** the overlay cannot appear on top of games running in exclusive fullscreen — use borderless windowed mode.

Licensed under the [MIT License](LICENSE).

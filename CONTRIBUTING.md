# Участие в разработке

Спасибо за интерес к AI Translator! Мы рады issue, идеям и pull request'ам.

## Сообщить об ошибке или предложить идею

- Перед созданием issue поищите, нет ли похожего.
- Используйте шаблоны «Сообщение об ошибке» и «Предложение функции».
- Для ошибок приложите версию Windows, модель видеокарты, источник звука, провайдера перевода и свежий лог из `%LOCALAPPDATA%\RealtimeTranslator\logs`.
- **Не публикуйте API-ключи** — удалите их из логов и скриншотов.
- Об уязвимостях сообщайте приватно — см. [SECURITY.md](SECURITY.md).

## Окружение разработчика

- Windows 10/11 x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Visual Studio 2026 / JetBrains Rider / VS Code с C# Dev Kit
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) — только для сборки установщика

```powershell
dotnet build src\Translator.App\Translator.App.csproj
dotnet run --project src\Translator.App
.\build.ps1 -SkipInstaller   # проверка self-contained publish
```

## Тесты

В `tests/` лежат консольные smoke-тесты (код возврата 0 — успех):

| Проект                     | Что проверяет                         | Требования                 |
|----------------------------|---------------------------------------|----------------------------|
| `tests/Data.Smoke`         | История (SQLite) и настройки          | —                          |
| `tests/Translation.Smoke`  | Провайдеры перевода (fake-сервер + сеть) | Интернет (сетевые проверки пропускаются при недоступности) |
| `tests/Audio.Smoke`        | Захват звука                          | Аудиоустройства            |
| `tests/Recognition.Smoke`  | Распознавание Whisper                 | Модель, желательно GPU     |
| `tests/Overlay.Demo`       | Оверлей (ручная проверка)             | Рабочий стол               |

```powershell
dotnet build tests\Data.Smoke -c Release
dotnet tests\Data.Smoke\bin\Release\net10.0-windows\Data.Smoke.dll
```

## Pull request

1. Сделайте fork и создайте ветку от `main` (`feature/...` или `fix/...`).
2. Держите изменения небольшими и сфокусированными; одна задача — один PR.
3. Следуйте стилю кода проекта: nullable включён, async/await без `.Result`, тексты интерфейса — на русском.
4. Убедитесь, что сборка проходит без новых предупреждений и smoke-тесты зелёные.
5. Добавьте запись в раздел `[Unreleased]` файла [CHANGELOG.md](CHANGELOG.md), если изменение заметно пользователю.
6. Заполните шаблон PR и опишите, как проверяли изменения.

Отправляя PR, вы соглашаетесь распространять свой вклад под лицензией [MIT](LICENSE).

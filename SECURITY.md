# Политика безопасности / Security Policy

## Поддерживаемые версии

| Версия | Поддержка |
|--------|-----------|
| 1.x    | ✅        |
| < 1.0  | ❌        |

## Как сообщить об уязвимости

**Не создавайте публичный issue для уязвимостей.**

Используйте приватный канал GitHub: вкладка **Security → Report a vulnerability** в этом репозитории ([GitHub Private Vulnerability Reporting](https://github.com/c62232830-hash/ai-translator/security/advisories/new)).

Опишите:

- версию приложения и Windows;
- шаги воспроизведения и ожидаемое/фактическое поведение;
- оценку последствий (утечка ключей, выполнение кода и т. п.).

Мы постараемся ответить в течение 7 дней и выпустить исправление как можно быстрее. После исправления уязвимость будет раскрыта в release notes с благодарностью автору (если он не против).

## Как приложение обращается с данными

- **API-ключи** провайдеров перевода (DeepL, Gemini, OpenAI-совместимые, LibreTranslate) хранятся локально и шифруются Windows **DPAPI** (`CurrentUser` scope) — расшифровать их может только та же учётная запись Windows на том же компьютере. Если вы заметили ключ в логе или где-либо в открытом виде — это уязвимость, сообщите о ней.
- **Аудио** обрабатывается только локально (Whisper); никуда не отправляется.
- **Распознанный текст** отправляется выбранному провайдеру перевода по HTTPS (или на указанный вами локальный сервер).
- **История** хранится локально в SQLite: `%LOCALAPPDATA%\RealtimeTranslator`.
- Модели Whisper загружаются по HTTPS с Hugging Face.
- Телеметрия не собирается.

---

**English:** please report vulnerabilities privately via GitHub *Security → Report a vulnerability*, not in public issues. API keys are stored locally, encrypted with Windows DPAPI (CurrentUser scope); audio never leaves the machine; only recognized text is sent to the translation provider you select.

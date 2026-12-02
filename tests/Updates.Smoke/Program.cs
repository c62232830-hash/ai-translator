using System.Net;
using System.Security.Cryptography;
using System.Text;
using Translator.Core.Recognition;
using Translator.Core.Settings;
using Translator.Updates;

Console.OutputEncoding = Encoding.UTF8;
var failures = 0;
void Check(bool ok, string what)
{
    Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {what}");
    if (!ok) failures++;
}

var installer = RandomNumberGenerator.GetBytes(300_000);
var sha = Convert.ToHexStringLower(SHA256.HashData(installer));
const string Dl = "https://github.com/o/r/releases/download/v1.2.0/Translator_Setup.exe";

string Release(string tag, bool digest = true, bool shaAsset = false, bool prerelease = false) => $$"""
{
  "tag_name": "{{tag}}", "draft": false, "prerelease": {{(prerelease ? "true" : "false")}},
  "html_url": "https://github.com/o/r/releases/tag/{{tag}}", "body": "Что нового", "published_at": "2026-12-02T10:00:00Z",
  "assets": [
    { "name": "Translator_Portable_1.2.0.zip", "size": 10, "browser_download_url": "https://x/zip" },
    { "name": "Translator_Setup.exe", "size": {{installer.Length}}, "browser_download_url": "{{Dl}}"{{(digest ? $", \"digest\": \"sha256:{sha}\"" : "")}} }
    {{(shaAsset ? ", { \"name\": \"Translator_Setup.exe.sha256\", \"size\": 90, \"browser_download_url\": \"https://x/sha\" }" : "")}}
  ]
}
""";

UpdateService Service(Func<HttpRequestMessage, HttpResponseMessage> handler, string current = "1.0.0") =>
    new(Version.Parse(current), "o", "r", new HttpClient(new StubHandler(handler)));

HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
    new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

Console.WriteLine("== Check ==");
using (var s = Service(r => Json(Release("v1.2.0"))))
{
    var info = await s.CheckAsync();
    Check(info is { } i && i.Version == new Version(1, 2, 0) && i.Sha256 == sha && i.Size == installer.Length && i.ReleaseNotes == "Что нового",
        "newer release found with size + digest + notes");
}
using (var s = Service(r => Json(Release("v1.0.0")))) Check(await s.CheckAsync() is null, "same version -> no update");
using (var s = Service(r => Json(Release("v0.9.9")))) Check(await s.CheckAsync() is null, "older version -> no update");
using (var s = Service(r => Json(Release("v2.0.0", prerelease: true)))) Check(await s.CheckAsync() is null, "prerelease ignored");
using (var s = Service(r => Json("{\"message\":\"Not Found\"}", HttpStatusCode.NotFound))) Check(await s.CheckAsync() is null, "no releases yet (404) -> null");
using (var s = Service(r => Json("{}", HttpStatusCode.Forbidden)))
{
    try { await s.CheckAsync(); Check(false, "rate limit throws"); }
    catch (UpdateException ex) { Check(ex.Message.Contains("ограничил"), $"rate limit -> Russian error: {ex.Message}"); }
}
using (var s = Service(r => r.RequestUri!.AbsoluteUri == "https://x/sha"
           ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{sha.ToUpperInvariant()}  Translator_Setup.exe") }
           : Json(Release("v1.2.0", digest: false, shaAsset: true))))
{
    var info = await s.CheckAsync();
    Check(info?.Sha256 == sha, "checksum taken from .sha256 asset when digest missing");
}
using (var s = Service(r =>
       {
           Check(r.Headers.UserAgent.ToString().Contains("AI-Translator-Updater/1.0.0"), "User-Agent sent");
           return Json(Release("v1.2.0"));
       })) await s.CheckAsync();
Check(UpdateService.TryParseVersion("v1.2.3-beta+5", out var pv) && pv == new Version(1, 2, 3), "tag parsing v1.2.3-beta+5");

Console.WriteLine("== Download ==");
var reports = new List<DownloadProgress>();
using (var s = Service(r => r.RequestUri!.AbsoluteUri == Dl
           ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(installer) }
           : Json(Release("v1.2.0"))))
{
    var info = (await s.CheckAsync())!;
    var path = await s.DownloadAsync(info, new SyncProgress<DownloadProgress>(reports.Add));
    Check(File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(installer), $"installer downloaded to {path}");
    Check(reports.Count > 0 && reports[^1].Percent >= 99.9, $"progress reported ({reports.Count}x, last {reports[^1].Percent:0}%)");
    Check(!File.Exists(path + ".part"), "no .part left");

    var again = await s.DownloadAsync(info);
    Check(again == path, "valid cached installer reused");

    var corrupt = info with { Sha256 = new string('0', 64), Version = new Version(1, 2, 1) };
    try { await s.DownloadAsync(corrupt); Check(false, "bad hash throws"); }
    catch (InvalidDataException ex) { Check(ex.Message.Contains("контрольная сумма"), "hash mismatch -> InvalidDataException (ru)"); }
    Check(!File.Exists(Path.Combine(UpdateService.DownloadDirectory, "Translator_Setup-1.2.1.exe")), "corrupt file not kept");
    File.Delete(path);
}

Console.WriteLine("== Auto-check policy ==");
var now = DateTime.UtcNow;
Check(UpdateService.ShouldAutoCheck(new GeneralSettings(), now), "never checked -> check");
Check(!UpdateService.ShouldAutoCheck(new GeneralSettings { LastUpdateCheckUtc = now.AddHours(-1) }, now), "checked 1 h ago -> skip");
Check(UpdateService.ShouldAutoCheck(new GeneralSettings { LastUpdateCheckUtc = now.AddHours(-13) }, now), "checked 13 h ago -> check");
Check(!UpdateService.ShouldAutoCheck(new GeneralSettings { CheckForUpdates = false }, now), "disabled -> skip");

Console.WriteLine(failures == 0 ? "\nALL CHECKS PASSED" : $"\n{failures} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;

sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        Task.FromResult(respond(request));
}

sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}

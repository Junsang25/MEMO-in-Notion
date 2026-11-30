using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace NotionSticky.Core
{
    public class UpdateInfo
    {
        /// <summary>이 exe를 만든 커밋.</summary>
        public string Commit { get; init; } = "";
        public string Url { get; init; } = "";
        public long Size { get; init; }
        public string? Sha256 { get; init; }
    }

    /// <summary>GitHub Releases 의 "latest" 에서 새 exe를 받아 지금 파일과 바꾼다.</summary>
    public static class Updater
    {
        private const string Repo = "Junsang25/MEMO-in-Notion";
        public const string ReleaseApi = "https://api.github.com/repos/" + Repo + "/releases/tags/latest";
        public const string DownloadPrefix = "https://github.com/" + Repo + "/releases/download/";
        public const string FileName = "NotionSticky.exe";

        public static HttpClient CreateHttp()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("NotionSticky"); // GitHub API는 이 값이 필요하다
            return http;
        }

        /// <summary>"0.1.0+커밋" 모양의 버전에서 커밋만 꺼낸다. 없으면 null.</summary>
        public static string? CommitOf(string? version)
        {
            int plus = version?.IndexOf('+') ?? -1;
            return plus < 0 || plus == version!.Length - 1 ? null : version.Substring(plus + 1);
        }

        public static bool IsNewer(string? currentCommit, UpdateInfo latest) =>
            !string.Equals(currentCommit, latest.Commit, StringComparison.OrdinalIgnoreCase);

        public static UpdateInfo ParseRelease(string json)
        {
            var release = JsonNode.Parse(json);
            var asset = (release?["assets"] as JsonArray)?
                .FirstOrDefault(a => a?["name"]?.GetValue<string>() == FileName);
            var url = asset?["browser_download_url"]?.GetValue<string>();
            var commit = release?["target_commitish"]?.GetValue<string>();
            if (asset == null || url == null || commit == null || !url.StartsWith(DownloadPrefix, StringComparison.Ordinal))
                throw new InvalidDataException("새 버전 정보를 읽지 못했습니다.");
            var digest = asset["digest"]?.GetValue<string>();
            return new UpdateInfo
            {
                Commit = commit,
                Url = url,
                Size = asset["size"]!.GetValue<long>(),
                Sha256 = digest != null && digest.StartsWith("sha256:") ? digest.Substring(7) : null,
            };
        }

        public static async Task<UpdateInfo> CheckAsync(HttpClient http)
        {
            using var response = await http.GetAsync(ReleaseApi);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new InvalidDataException("새 버전을 올리는 중일 수 있습니다. 몇 분 뒤에 다시 해 보세요.");
            response.EnsureSuccessStatusCode();
            return ParseRelease(await response.Content.ReadAsStringAsync());
        }

        /// <summary>새 exe를 path 에 받는다. 크기나 확인값이 다르면 지우고 오류를 낸다.</summary>
        public static async Task DownloadAsync(HttpClient http, UpdateInfo info, string path, IProgress<int>? percent = null)
        {
            using var response = await http.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            using (var source = await response.Content.ReadAsStreamAsync())
            using (var file = File.Create(path))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read, last = -1;
                while ((read = await source.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    await file.WriteAsync(buffer, 0, read);
                    total += read;
                    int now = info.Size > 0 ? (int)Math.Min(100, total * 100 / info.Size) : 0;
                    if (now != last) percent?.Report(last = now);
                }
            }
            Verify(info, path);
        }

        public static void Verify(UpdateInfo info, string path)
        {
            bool ok = new FileInfo(path).Length == info.Size;
            if (ok && info.Sha256 != null)
            {
                using var file = File.OpenRead(path);
                using var sha = SHA256.Create();
                ok = string.Equals(Convert.ToHexString(sha.ComputeHash(file)), info.Sha256, StringComparison.OrdinalIgnoreCase);
            }
            if (ok) return;
            File.Delete(path);
            throw new InvalidDataException("받은 파일이 올바르지 않습니다. 다시 해 보세요.");
        }

        /// <summary>
        /// 실행 중인 exe는 덮어쓸 수 없지만 이름은 바꿀 수 있다.
        /// 지금 파일을 .old 로 바꾸고 새 파일을 원래 이름으로 옮긴다. 실패하면 되돌린다.
        /// </summary>
        public static void Swap(string exePath, string newPath)
        {
            var old = exePath + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(exePath, old);
            try { File.Move(newPath, exePath); }
            catch
            {
                File.Move(old, exePath);
                throw;
            }
        }

        /// <summary>지난 업데이트에서 남은 예전 파일을 지운다. 못 지우면 다음에 다시 한다.</summary>
        public static void CleanUp(string exePath)
        {
            try { File.Delete(exePath + ".old"); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }
    }
}

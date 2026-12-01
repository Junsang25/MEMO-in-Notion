using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace NotionSticky.Core
{
    public class NotionException : Exception
    {
        public int Status { get; }
        public string Code { get; }

        public NotionException(int status, string code, string message) : base(message)
        {
            Status = status;
            Code = code;
        }
    }

    /// <summary>
    /// Notion REST API (버전 2025-09-03) 호출.
    /// 요청은 한 줄로 세워서 보내고 (초당 약 3개 제한), 429/5xx 응답은 기다렸다가 다시 보낸다.
    /// </summary>
    public class NotionClient : IDisposable
    {
        public const string ApiVersion = "2025-09-03";
        public const string DefaultBaseUrl = "https://api.notion.com/v1/";

        public static readonly HashSet<string> TextBlockTypes = new()
        {
            "paragraph", "heading_1", "heading_2", "heading_3", "bulleted_list_item",
            "numbered_list_item", "to_do", "toggle", "quote", "callout", "code",
        };

        private readonly HttpClient _http;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private DateTime _lastRequest = DateTime.MinValue;

        public TimeSpan MinInterval { get; set; } = TimeSpan.FromMilliseconds(350);
        public int RequestCount { get; private set; }

        public NotionClient(string token, string? baseUrl = null, HttpMessageHandler? handler = null)
        {
            _http = handler == null ? new HttpClient() : new HttpClient(handler);
            _http.BaseAddress = new Uri(baseUrl ?? DefaultBaseUrl);
            _http.Timeout = TimeSpan.FromSeconds(30);
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            _http.DefaultRequestHeaders.Add("Notion-Version", ApiVersion);
        }

        public void Dispose() => _http.Dispose();

        public async Task<JsonNode> SendAsync(HttpMethod method, string path, JsonNode? body = null)
        {
            for (int attempt = 0; ; attempt++)
            {
                await _gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    var wait = _lastRequest + MinInterval - DateTime.UtcNow;
                    if (wait > TimeSpan.Zero) await Task.Delay(wait).ConfigureAwait(false);

                    using var req = new HttpRequestMessage(method, path);
                    if (body != null)
                        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

                    HttpResponseMessage resp;
                    try
                    {
                        RequestCount++;
                        resp = await _http.SendAsync(req).ConfigureAwait(false);
                    }
                    finally { _lastRequest = DateTime.UtcNow; }

                    using (resp)
                    {
                        var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (resp.IsSuccessStatusCode)
                            return JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text)!;

                        int status = (int)resp.StatusCode;
                        bool retryable = status == 429 || status == 500 || status == 502 ||
                                         status == 503 || status == 504 || status == 529;
                        if (retryable && attempt < 4)
                        {
                            var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt));
                            if (resp.Headers.RetryAfter?.Delta is TimeSpan ra) delay = ra;
                            else if (resp.Headers.TryGetValues("Retry-After", out var vals) &&
                                     int.TryParse(vals.FirstOrDefault(), out var secs)) delay = TimeSpan.FromSeconds(secs);
                            if (delay > TimeSpan.FromSeconds(60)) delay = TimeSpan.FromSeconds(60);
                            await Task.Delay(delay).ConfigureAwait(false);
                            continue;
                        }

                        string code = "", msg = text;
                        try
                        {
                            var err = JsonNode.Parse(text);
                            code = err?["code"]?.GetValue<string>() ?? "";
                            msg = err?["message"]?.GetValue<string>() ?? text;
                        }
                        catch { }
                        throw new NotionException(status, code, msg);
                    }
                }
                finally { _gate.Release(); }
            }
        }

        // ---------- 글자 변환 ----------

        public static JsonArray RichText(string text)
        {
            var arr = new JsonArray();
            int pos = 0;
            while (pos < text.Length)
            {
                int len = Math.Min(2000, text.Length - pos);
                if (len < text.Length - pos && char.IsHighSurrogate(text[pos + len - 1])) len--;
                arr.Add(new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = new JsonObject { ["content"] = text.Substring(pos, len) },
                });
                pos += len;
            }
            return arr;
        }

        public static string PlainText(JsonNode? richText)
        {
            if (richText is not JsonArray arr) return "";
            var sb = new StringBuilder();
            foreach (var item in arr)
            {
                var p = item?["plain_text"]?.GetValue<string>() ?? item?["text"]?["content"]?.GetValue<string>();
                if (p != null) sb.Append(p);
            }
            return sb.ToString();
        }

        public static JsonObject Paragraph(string line, List<StyleSpan>? styles = null) => new()
        {
            ["object"] = "block",
            ["type"] = "paragraph",
            ["paragraph"] = new JsonObject
            {
                ["rich_text"] = styles == null || styles.Count == 0
                    ? RichText(line)
                    : RichTextMerge.ApplyStyle(RichText(line), line, styles),
            },
        };

        public static string GetPageTitle(JsonNode page)
        {
            if (page["properties"] is JsonObject props)
                foreach (var kv in props)
                    if (kv.Value?["type"]?.GetValue<string>() == "title")
                        return PlainText(kv.Value["title"]);
            return "";
        }

        public static string? GetSelectName(JsonNode page, string prop) =>
            page["properties"]?[prop]?["select"]?["name"]?.GetValue<string>();

        /// <summary>data source 의 선택 속성 항목들. 그 속성이 없으면 null.</summary>
        public static List<JsonNode>? GetSelectOptions(JsonNode dataSource, string prop)
        {
            if (dataSource["properties"]?[prop]?["select"] is not JsonObject select) return null;
            return ((select["options"] as JsonArray) ?? new JsonArray()).Where(x => x != null).Select(x => x!).ToList();
        }

        public static bool IsTrashed(JsonNode page) =>
            (page["in_trash"]?.GetValue<bool>() ?? false) || (page["archived"]?.GetValue<bool>() ?? false);

        public static string Id(JsonNode node) => node["id"]!.GetValue<string>();

        /// <summary>블록이 글자 블록이면 RemoteBlock으로, 아니면 null.</summary>
        public static RemoteBlock? ToRemoteBlock(JsonNode block)
        {
            var type = block["type"]?.GetValue<string>() ?? "";
            if (!TextBlockTypes.Contains(type)) return null;
            return new RemoteBlock
            {
                Id = Id(block),
                Type = type,
                Text = PlainText(block[type]?["rich_text"]),
                Data = block[type]?.ToJsonString(),
                HasChildren = block["has_children"]?.GetValue<bool>() ?? false,
            };
        }

        // ---------- API ----------

        public Task<JsonNode> GetSelfAsync() => SendAsync(HttpMethod.Get, "users/me");

        /// <summary>objectType: "page" 또는 "data_source".</summary>
        public async Task<List<JsonNode>> SearchAsync(string query, string objectType)
        {
            var body = new JsonObject
            {
                ["query"] = query,
                ["page_size"] = 100,
                ["filter"] = new JsonObject { ["property"] = "object", ["value"] = objectType },
            };
            var res = await SendAsync(HttpMethod.Post, "search", body).ConfigureAwait(false);
            return ((res["results"] as JsonArray) ?? new JsonArray()).Where(x => x != null).Select(x => x!).ToList();
        }

        public Task<JsonNode> CreateDatabaseAsync(string parentPageId, string title, JsonObject properties) =>
            SendAsync(HttpMethod.Post, "databases", new JsonObject
            {
                ["parent"] = new JsonObject { ["type"] = "page_id", ["page_id"] = parentPageId },
                ["title"] = RichText(title),
                ["initial_data_source"] = new JsonObject { ["properties"] = properties },
            });

        public Task<JsonNode> GetDatabaseAsync(string id) => SendAsync(HttpMethod.Get, $"databases/{id}");

        public Task<JsonNode> GetDataSourceAsync(string id) => SendAsync(HttpMethod.Get, $"data_sources/{id}");

        public Task<JsonNode> UpdateDataSourceAsync(string id, JsonObject properties) =>
            SendAsync(HttpMethod.Patch, $"data_sources/{id}", new JsonObject { ["properties"] = properties });

        public async Task<List<JsonNode>> QueryAllPagesAsync(string dataSourceId)
        {
            var all = new List<JsonNode>();
            string? cursor = null;
            do
            {
                var body = new JsonObject { ["page_size"] = 100 };
                if (cursor != null) body["start_cursor"] = cursor;
                var res = await SendAsync(HttpMethod.Post, $"data_sources/{dataSourceId}/query", body).ConfigureAwait(false);
                foreach (var r in (res["results"] as JsonArray) ?? new JsonArray())
                    if (r != null) all.Add(r);
                cursor = (res["has_more"]?.GetValue<bool>() ?? false) ? res["next_cursor"]?.GetValue<string>() : null;
            } while (cursor != null);
            return all;
        }

        public Task<JsonNode> CreatePageAsync(string dataSourceId, JsonObject properties, JsonArray children) =>
            SendAsync(HttpMethod.Post, "pages", new JsonObject
            {
                ["parent"] = new JsonObject { ["type"] = "data_source_id", ["data_source_id"] = dataSourceId },
                ["properties"] = properties,
                ["children"] = children,
            });

        public Task<JsonNode> GetPageAsync(string pageId) => SendAsync(HttpMethod.Get, $"pages/{pageId}");

        public Task<JsonNode> UpdatePageAsync(string pageId, JsonObject properties) =>
            SendAsync(HttpMethod.Patch, $"pages/{pageId}", new JsonObject { ["properties"] = properties });

        public Task<JsonNode> TrashPageAsync(string pageId) =>
            SendAsync(HttpMethod.Patch, $"pages/{pageId}", new JsonObject { ["in_trash"] = true });

        public async Task<List<JsonNode>> ListChildrenAsync(string blockId)
        {
            var all = new List<JsonNode>();
            string? cursor = null;
            do
            {
                var path = $"blocks/{blockId}/children?page_size=100";
                if (cursor != null) path += "&start_cursor=" + Uri.EscapeDataString(cursor);
                var res = await SendAsync(HttpMethod.Get, path).ConfigureAwait(false);
                foreach (var r in (res["results"] as JsonArray) ?? new JsonArray())
                    if (r != null) all.Add(r);
                cursor = (res["has_more"]?.GetValue<bool>() ?? false) ? res["next_cursor"]?.GetValue<string>() : null;
            } while (cursor != null);
            return all;
        }

        public async Task<List<RemoteBlock>> ListTextBlocksAsync(string pageId)
        {
            var list = new List<RemoteBlock>();
            foreach (var b in await ListChildrenAsync(pageId).ConfigureAwait(false))
            {
                var rb = ToRemoteBlock(b);
                if (rb != null) list.Add(rb);
            }
            return list;
        }

        /// <summary>글자만 바꾼다. 보내지 않은 값(체크 표시, 블록 색 등)은 Notion에 그대로 남는다.</summary>
        public Task<JsonNode> UpdateTextBlockAsync(string blockId, string type, JsonArray richText) =>
            SendAsync(HttpMethod.Patch, $"blocks/{blockId}", new JsonObject
            {
                [type] = new JsonObject { ["rich_text"] = richText },
            });

        public Task<JsonNode> DeleteBlockAsync(string blockId) => SendAsync(HttpMethod.Delete, $"blocks/{blockId}");

        /// <summary>after 가 null 이면 맨 끝에 붙는다. 새로 만든 블록들을 돌려준다.</summary>
        public async Task<List<JsonNode>> AppendChildrenAsync(string parentId, JsonArray children, string? after)
        {
            var body = new JsonObject { ["children"] = children };
            if (after != null) body["after"] = after;
            var res = await SendAsync(HttpMethod.Patch, $"blocks/{parentId}/children", body).ConfigureAwait(false);
            return ((res["results"] as JsonArray) ?? new JsonArray()).Where(x => x != null).Select(x => x!).ToList();
        }
    }
}

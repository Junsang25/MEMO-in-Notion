using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CoreTests
{
    /// <summary>테스트용 가짜 Notion API. 실제 API와 같은 모양의 JSON을 돌려준다 (사용하는 부분만).</summary>
    public class FakeNotion : IDisposable
    {
        public class Block { public string Id = ""; public string ParentId = ""; public string Type = "paragraph"; public string Text = ""; public JsonObject? Data; public bool HasChildren; }
        public class Page
        {
            public string Id = ""; public string DsId = ""; public bool Trash;
            public DateTime Created; public DateTime Edited;
            public Dictionary<string, string?> Props = new();
            public List<Block> Children = new();
        }
        public class DataSource { public string Id = ""; public string DbId = ""; public string Title = ""; public JsonObject Properties = new(); }

        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();
        public string BaseUrl { get; }
        public Func<DateTime> Clock = () => DateTime.UtcNow;
        public readonly Dictionary<string, Page> Pages = new();
        public readonly Dictionary<string, Block> Blocks = new();
        public readonly Dictionary<string, DataSource> DataSources = new();
        public readonly HashSet<string> SharedPages = new();
        public int Requests;
        public int Fail429Next;
        public List<string> Log = new();
        private readonly object _lock = new();

        public FakeNotion()
        {
            int port = new Random().Next(20000, 40000);
            BaseUrl = $"http://localhost:{port}/v1/";
            _listener.Prefixes.Add(BaseUrl);
            _listener.Start();
            Task.Run(Loop);
        }

        public void Dispose() { _cts.Cancel(); _listener.Stop(); }

        private static string NewId() => Guid.NewGuid().ToString();
        private DateTime Rounded() { var t = Clock(); return new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, DateTimeKind.Utc); }
        private static string Iso(DateTime t) => t.ToString("yyyy-MM-ddTHH:mm:ss.000Z");

        // ---------- 테스트에서 "Notion에서 사람이 고친 것"을 흉내 ----------
        public string AddSharedPage(string title) { var id = NewId(); SharedPages.Add(id); return id; }

        public Page AddPageExternally(string dsId, string title, params string[] lines)
        {
            lock (_lock)
            {
                var p = new Page { Id = NewId(), DsId = dsId, Created = Rounded(), Edited = Rounded() };
                p.Props["이름"] = title;
                foreach (var l in lines) AddBlock(p, l, p.Children.Count);
                Pages[p.Id] = p;
                return p;
            }
        }
        public void EditLine(Page p, int index, string text) { lock (_lock) { p.Children[index].Text = text; p.Children[index].Data = null; p.Edited = Rounded(); } }
        public void SetProp(Page p, string name, string? value)
        {
            lock (_lock)
            {
                if (value != null) AddOption(DataSources[p.DsId], name, value);
                p.Props[name] = value; p.Edited = Rounded();
            }
        }
        public List<string> OptionsOf(string dsId, string prop)
        {
            lock (_lock) return DataSources[dsId].Properties[prop]!["select"]!["options"]!.AsArray()
                .Select(o => o!["name"]!.GetValue<string>()).ToList();
        }
        /// <summary>Notion 화면에서 선택 항목 이름을 바꾼 것.</summary>
        public void RenameOption(string dsId, string prop, string from, string to)
        {
            lock (_lock)
            {
                foreach (var o in DataSources[dsId].Properties[prop]!["select"]!["options"]!.AsArray())
                    if (o!["name"]!.GetValue<string>() == from) o["name"] = to;
                foreach (var p in Pages.Values.Where(p => p.DsId == dsId))
                    if (p.Props.GetValueOrDefault(prop) == from) p.Props[prop] = to;
            }
        }
        private static void AddOption(DataSource d, string prop, string name)
        {
            if (d.Properties[prop]?["select"] is not JsonObject select) return;
            var options = select["options"]!.AsArray();
            if (!options.Any(o => o!["name"]!.GetValue<string>() == name))
                options.Add((JsonNode)new JsonObject { ["id"] = NewId(), ["name"] = name, ["color"] = "default" });
        }
        public void TrashPage(Page p) { lock (_lock) { p.Trash = true; p.Edited = Rounded(); } }
        public string TextOf(Page p) { lock (_lock) return string.Join("\n", p.Children.Select(c => c.Text)); }
        public Page PageOf(string id) => Pages[Guid.Parse(id).ToString()];

        private Block AddBlock(Page p, string text, int index, string type = "paragraph")
        {
            var b = new Block { Id = NewId(), ParentId = p.Id, Text = text, Type = type };
            Blocks[b.Id] = b;
            p.Children.Insert(index, b);
            return b;
        }

        // ---------- JSON ----------
        private static JsonArray Rich(string text) => new()
        {
            new JsonObject { ["type"] = "text", ["text"] = new JsonObject { ["content"] = text }, ["plain_text"] = text },
        };

        private static string PlainOfInput(JsonNode? arr)
        {
            var sb = new StringBuilder();
            if (arr is JsonArray a)
                foreach (var x in a)
                {
                    var c = x?["text"]?["content"]?.GetValue<string>() ?? "";
                    if (c.Length > 2000) throw new Bad("rich text content too long");
                    sb.Append(c);
                }
            return sb.ToString();
        }

        private class Bad : Exception { public int Status; public Bad(string m, int s = 400) : base(m) { Status = s; } }

        private JsonObject PageJson(Page p)
        {
            var ds = DataSources[p.DsId];
            var props = new JsonObject();
            foreach (var kv in ds.Properties)
            {
                var type = kv.Value!["type"]!.GetValue<string>();
                p.Props.TryGetValue(kv.Key, out var v);
                if (type == "title") props[kv.Key] = new JsonObject { ["id"] = "title", ["type"] = "title", ["title"] = Rich(v ?? "") };
                else if (type == "select")
                    props[kv.Key] = new JsonObject
                    {
                        ["id"] = kv.Key, ["type"] = "select",
                        ["select"] = v == null ? null : new JsonObject { ["name"] = v, ["color"] = "default" },
                    };
            }
            return new JsonObject
            {
                ["object"] = "page", ["id"] = p.Id,
                ["created_time"] = Iso(p.Created), ["last_edited_time"] = Iso(p.Edited),
                ["in_trash"] = p.Trash, ["archived"] = p.Trash,
                ["parent"] = new JsonObject { ["type"] = "data_source_id", ["data_source_id"] = p.DsId, ["database_id"] = ds.DbId },
                ["properties"] = props,
                ["url"] = "https://www.notion.so/" + p.Id.Replace("-", ""),
            };
        }

        private static JsonObject BlockJson(Block b) => new()
        {
            ["object"] = "block", ["id"] = b.Id, ["type"] = b.Type, ["has_children"] = b.HasChildren,
            [b.Type] = b.Data?.DeepClone() ?? new JsonObject { ["rich_text"] = Rich(b.Text) },
        };

        /// <summary>받은 블록 내용을 저장한다. 실제 API처럼 rich_text 에 plain_text 를 붙이고, 안 보낸 값은 남긴다.</summary>
        private static void SetData(Block b, JsonNode input)
        {
            b.Text = PlainOfInput(input["rich_text"]);
            var data = b.Data ?? new JsonObject();
            foreach (var kv in input.AsObject()) data[kv.Key] = kv.Value?.DeepClone();
            foreach (var x in data["rich_text"]!.AsArray())
                x!["plain_text"] = x["text"]?["content"]?.GetValue<string>() ?? "";
            b.Data = data;
        }

        private JsonObject DsJson(DataSource d)
        {
            var props = new JsonObject();
            foreach (var kv in d.Properties) props[kv.Key] = kv.Value!.DeepClone();
            return new JsonObject
            {
                ["object"] = "data_source", ["id"] = d.Id, ["title"] = Rich(d.Title), ["properties"] = props,
                ["parent"] = new JsonObject { ["type"] = "database_id", ["database_id"] = d.DbId },
            };
        }

        private static JsonObject NormalizeSchema(JsonObject input)
        {
            var o = new JsonObject();
            foreach (var kv in input)
            {
                string type = kv.Value!.AsObject().First().Key;
                var prop = new JsonObject { ["id"] = kv.Key, ["name"] = kv.Key, ["type"] = type };
                var value = kv.Value![type]!.DeepClone().AsObject();
                if (type == "select" && value["options"] == null) value["options"] = new JsonArray();
                prop[type] = value;
                o[kv.Key] = prop;
            }
            return o;
        }

        private void ApplyProps(Page p, JsonObject? props)
        {
            if (props == null) return;
            var ds = DataSources[p.DsId];
            foreach (var kv in props)
            {
                if (!ds.Properties.ContainsKey(kv.Key)) throw new Bad($"{kv.Key} is not a property that exists.");
                var type = ds.Properties[kv.Key]!["type"]!.GetValue<string>();
                if (type == "title") p.Props[kv.Key] = PlainOfInput(kv.Value!["title"]);
                else if (type == "select")
                {
                    var name = kv.Value!["select"]?["name"]?.GetValue<string>();
                    if (name != null) AddOption(ds, kv.Key, name);
                    p.Props[kv.Key] = name;
                }
            }
        }

        private Page GetPage(string id)
        {
            var key = Guid.TryParse(id, out var g) ? g.ToString() : id;
            if (!Pages.TryGetValue(key, out var p)) throw new Bad("Could not find page", 404);
            return p;
        }

        // ---------- 라우팅 ----------
        private JsonNode Handle(string method, string path, string query, JsonNode? body)
        {
            Match m;
            if (method == "GET" && path == "users/me") return new JsonObject { ["object"] = "user", ["type"] = "bot", ["name"] = "테스트 연결" };

            if (method == "POST" && path == "search")
            {
                var kind = body?["filter"]?["value"]?.GetValue<string>();
                var res = new JsonArray();
                if (kind == "page")
                    foreach (var id in SharedPages)
                        res.Add(new JsonObject { ["object"] = "page", ["id"] = id, ["properties"] = new JsonObject { ["title"] = new JsonObject { ["type"] = "title", ["title"] = Rich("공유된 페이지") } } });
                if (kind == "data_source") foreach (var d in DataSources.Values) res.Add(DsJson(d));
                return new JsonObject { ["results"] = res, ["has_more"] = false };
            }

            if (method == "POST" && path == "databases")
            {
                var parent = body!["parent"]!["page_id"]!.GetValue<string>();
                if (!SharedPages.Any(s => NotionSticky.Core.NotionIds.Same(s, parent))) throw new Bad("Could not find page", 404);
                var d = new DataSource { Id = NewId(), DbId = NewId(), Title = PlainOfInput(body["title"]) };
                d.Properties = NormalizeSchema(body["initial_data_source"]!["properties"]!.AsObject());
                DataSources[d.Id] = d;
                return new JsonObject
                {
                    ["object"] = "database", ["id"] = d.DbId,
                    ["data_sources"] = new JsonArray { new JsonObject { ["id"] = d.Id, ["name"] = d.Title } },
                };
            }

            if (method == "GET" && (m = Regex.Match(path, "^databases/([^/]+)$")).Success)
            {
                var key = NotionSticky.Core.NotionIds.Normalize(m.Groups[1].Value);
                var d = DataSources.Values.FirstOrDefault(x => NotionSticky.Core.NotionIds.Normalize(x.DbId) == key)
                        ?? throw new Bad("Could not find database", 404);
                return new JsonObject
                {
                    ["object"] = "database", ["id"] = d.DbId,
                    ["data_sources"] = new JsonArray { new JsonObject { ["id"] = d.Id, ["name"] = d.Title } },
                };
            }

            if (method == "GET" && (m = Regex.Match(path, "^pages/([^/]+)$")).Success &&
                SharedPages.Any(s => NotionSticky.Core.NotionIds.Same(s, m.Groups[1].Value)))
                return new JsonObject { ["object"] = "page", ["id"] = SharedPages.First(s => NotionSticky.Core.NotionIds.Same(s, m.Groups[1].Value)) };

            if ((m = Regex.Match(path, "^data_sources/([^/]+)$")).Success)
            {
                var d = DataSources.Values.FirstOrDefault(x => NotionSticky.Core.NotionIds.Same(x.Id, m.Groups[1].Value))
                        ?? throw new Bad("Could not find data_source", 404);
                if (method == "PATCH")
                {
                    foreach (var kv in NormalizeSchema(body!["properties"]!.AsObject())) d.Properties[kv.Key] = kv.Value!.DeepClone();
                    // 실제 Notion처럼, 항목을 빼면 그 값을 쓰던 페이지는 비워진다.
                    foreach (var p in Pages.Values.Where(p => p.DsId == d.Id))
                        foreach (var key in p.Props.Keys.ToList())
                            if (d.Properties[key]?["select"]?["options"] is JsonArray options && p.Props[key] != null &&
                                !options.Any(o => o!["name"]!.GetValue<string>() == p.Props[key]))
                                p.Props[key] = null;
                }
                return DsJson(d);
            }

            if (method == "POST" && (m = Regex.Match(path, "^data_sources/([^/]+)/query$")).Success)
            {
                var dsId = m.Groups[1].Value;
                if (!DataSources.ContainsKey(dsId)) throw new Bad("Could not find data_source", 404);
                var all = Pages.Values.Where(p => p.DsId == dsId && !p.Trash).OrderBy(p => p.Created).ToList();
                int start = int.TryParse(body?["start_cursor"]?.GetValue<string>(), out var s) ? s : 0;
                int size = body?["page_size"]?.GetValue<int>() ?? 100;
                var slice = all.Skip(start).Take(size).ToList();
                var res = new JsonArray();
                foreach (var p in slice) res.Add(PageJson(p));
                bool more = start + size < all.Count;
                return new JsonObject { ["results"] = res, ["has_more"] = more, ["next_cursor"] = more ? (start + size).ToString() : null };
            }

            if (method == "POST" && path == "pages")
            {
                var dsId = body!["parent"]!["data_source_id"]!.GetValue<string>();
                if (!DataSources.ContainsKey(dsId)) throw new Bad("Could not find data_source", 404);
                var p = new Page { Id = NewId(), DsId = dsId, Created = Rounded(), Edited = Rounded() };
                Pages[p.Id] = p;
                ApplyProps(p, body["properties"] as JsonObject);
                var ch = body["children"] as JsonArray ?? new JsonArray();
                if (ch.Count > 100) throw new Bad("children length should be ≤ 100");
                foreach (var c in ch) SetData(AddBlock(p, "", p.Children.Count), c!["paragraph"]!);
                return PageJson(p);
            }

            if ((m = Regex.Match(path, "^pages/([^/]+)$")).Success)
            {
                var p = GetPage(m.Groups[1].Value);
                if (method == "GET") return PageJson(p);
                if (method == "PATCH")
                {
                    if (body?["in_trash"] != null) { p.Trash = body["in_trash"]!.GetValue<bool>(); p.Edited = Rounded(); return PageJson(p); }
                    if (p.Trash) throw new Bad("Can't edit block that is archived.");
                    ApplyProps(p, body?["properties"] as JsonObject);
                    p.Edited = Rounded();
                    return PageJson(p);
                }
            }

            if ((m = Regex.Match(path, "^blocks/([^/]+)/children$")).Success)
            {
                var p = GetPage(m.Groups[1].Value);
                if (method == "GET")
                {
                    var q = System.Web.HttpUtility.ParseQueryString(query);
                    int start = int.TryParse(q["start_cursor"], out var s) ? s : 0;
                    int size = int.TryParse(q["page_size"], out var z) ? z : 100;
                    var res = new JsonArray();
                    foreach (var b in p.Children.Skip(start).Take(size)) res.Add(BlockJson(b));
                    bool more = start + size < p.Children.Count;
                    return new JsonObject { ["results"] = res, ["has_more"] = more, ["next_cursor"] = more ? (start + size).ToString() : null };
                }
                if (method == "PATCH")
                {
                    if (p.Trash) throw new Bad("Can't edit block that is archived.");
                    var ch = body!["children"] as JsonArray ?? new JsonArray();
                    if (ch.Count > 100) throw new Bad("children length should be ≤ 100");
                    int index = p.Children.Count;
                    var after = body["after"]?.GetValue<string>();
                    if (after != null)
                    {
                        index = p.Children.FindIndex(b => b.Id == after);
                        if (index < 0) throw new Bad("after block not found");
                        index++;
                    }
                    var res = new JsonArray();
                    foreach (var c in ch)
                    {
                        var type = c!["type"]!.GetValue<string>();
                        var b = AddBlock(p, "", index++, type);
                        SetData(b, c[type]!);
                        res.Add((JsonNode)BlockJson(b));
                    }
                    p.Edited = Rounded();
                    return new JsonObject { ["results"] = res };
                }
            }

            if ((m = Regex.Match(path, "^blocks/([^/]+)$")).Success)
            {
                if (!Blocks.TryGetValue(m.Groups[1].Value, out var b)) throw new Bad("Could not find block", 404);
                var p = Pages[b.ParentId];
                if (p.Trash) throw new Bad("Can't edit block that is archived.");
                if (method == "DELETE") { p.Children.Remove(b); Blocks.Remove(b.Id); p.Edited = Rounded(); return BlockJson(b); }
                if (method == "PATCH")
                {
                    if (body![b.Type] == null) throw new Bad("block type mismatch");
                    SetData(b, body[b.Type]!);
                    p.Edited = Rounded();
                    return BlockJson(b);
                }
            }
            throw new Bad($"no route {method} {path}", 404);
        }

        private async Task Loop()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); } catch { return; }
                var req = ctx.Request;
                string body = new StreamReader(req.InputStream, Encoding.UTF8).ReadToEnd();
                string path = req.Url!.AbsolutePath.Substring("/v1/".Length);
                int status = 200; JsonNode result;
                lock (_lock)
                {
                    Requests++;
                    Log.Add(req.HttpMethod + " " + path);
                    if (req.Headers["Notion-Version"] != "2025-09-03") { status = 400; result = Err("missing_version", "bad version"); }
                    else if (req.Headers["Authorization"] != "Bearer secret_test") { status = 401; result = Err("unauthorized", "API token is invalid."); }
                    else if (Fail429Next > 0) { Fail429Next--; status = 429; result = Err("rate_limited", "slow down"); ctx.Response.AddHeader("Retry-After", "1"); }
                    else
                    {
                        try { result = Handle(req.HttpMethod, path, req.Url.Query, body.Length > 0 ? JsonNode.Parse(body) : null); }
                        catch (Bad b) { status = b.Status; result = Err(b.Status == 404 ? "object_not_found" : "validation_error", b.Message); }
                        catch (Exception e) { status = 500; result = Err("internal", e.ToString()); }
                    }
                }
                var bytes = Encoding.UTF8.GetBytes(result.ToJsonString());
                ctx.Response.StatusCode = status;
                ctx.Response.ContentType = "application/json";
                ctx.Response.OutputStream.Write(bytes);
                ctx.Response.Close();
            }
        }

        private static JsonObject Err(string code, string msg) => new() { ["object"] = "error", ["code"] = code, ["message"] = msg };
    }
}

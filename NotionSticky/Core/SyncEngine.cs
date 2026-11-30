using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace NotionSticky.Core
{
    /// <summary>
    /// 메모와 Notion 데이터베이스를 맞춘다.
    ///  - 보내기: 앱에서 고친 메모는 타이핑이 멈추고 잠시 뒤 Notion으로 보낸다. 바뀐 줄만 고친다.
    ///  - 가져오기: 정해진 주기마다 DB 전체를 읽어서 폴더·색상·삭제·새 페이지·본문 변경을 반영한다.
    ///  - 양쪽이 같이 바뀌면 앱 쪽 본문이 이긴다.
    /// UI 스레드에서 부르면 이벤트도 UI 스레드에서 나온다.
    /// </summary>
    public class SyncEngine
    {
        private readonly NoteStore _store;
        private NotionClient? _client;
        private bool _running, _rerun, _rerunPull;
        private DateTime _pushDueAt = DateTime.MaxValue;
        private DateTime _lastPull = DateTime.MinValue;
        private DateTime _retryAt = DateTime.MinValue;

        public event Action<Note>? NoteUpdatedRemotely;
        public event Action<Note>? NoteAddedRemotely;
        public event Action<Note>? NoteRemovedRemotely;
        public event Action<string>? StatusChanged;
        public event Action? SyncFinished;

        public Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;
        public TimeSpan PushDelay { get; set; } = TimeSpan.FromSeconds(1.5);
        /// <summary>Notion 수정 시각이 분 단위로 잘려서 오므로, 최근 이 시간 안에 바뀐 페이지는 본문을 직접 비교한다.</summary>
        public TimeSpan RecentWindow { get; set; } = TimeSpan.FromMinutes(2);
        public string Status { get; private set; } = "Notion 미연결";
        public bool IsRunning => _running;

        public SyncEngine(NoteStore store) { _store = store; }

        private AppSettings Settings => _store.Data.Settings;

        public bool IsConfigured => _client != null && !string.IsNullOrEmpty(Settings.DataSourceId);

        public void SetClient(NotionClient? client)
        {
            _client = client;
            _lastPull = DateTime.MinValue;
            _retryAt = DateTime.MinValue;
            SetStatus(client == null ? "Notion 미연결" : IsConfigured ? "연결됨" : "메모 DB를 선택하세요");
        }

        private void SetStatus(string s)
        {
            Status = s;
            StatusChanged?.Invoke(s);
        }

        // ---------- 앱에서 부르는 것 ----------

        public void MarkContentChanged(Note n)
        {
            n.DirtyContent = true;
            n.SyncError = null;
            n.UpdatedAt = Now();
            SchedulePush(PushDelay);
        }

        public void MarkMetaChanged(Note n)
        {
            n.DirtyMeta = true;
            n.SyncError = null;
            n.UpdatedAt = Now();
            SchedulePush(PushDelay);
        }

        public void DeleteNote(Note n)
        {
            n.IsOpen = false;
            if (n.PageId == null) { _store.MoveToTrash(n); return; }
            n.PendingDelete = true;
            SchedulePush(TimeSpan.Zero);
        }

        /// <summary>다른 DB로 바꿀 때: 모든 메모를 새 DB에 다시 올리도록 연결을 끊는다.</summary>
        public void ResetLinks()
        {
            foreach (var n in _store.Data.Notes.Where(n => n.PendingDelete).ToList()) _store.MoveToTrash(n);
            foreach (var n in _store.Data.Notes)
            {
                n.PageId = null;
                n.Remote = new RemoteState();
                n.SyncError = null;
                n.DirtyContent = n.Text.Length > 0 || n.Folder.Length > 0;
                n.DirtyMeta = false;
            }
            _lastPull = DateTime.MinValue;
        }

        public void RequestSyncNow() { _lastPull = DateTime.MinValue; _retryAt = DateTime.MinValue; _pushDueAt = Now(); }

        private void SchedulePush(TimeSpan delay) => _pushDueAt = Now() + delay;

        /// <summary>1초마다 불러준다. 할 일이 있으면 동기화를 시작한다.</summary>
        public void Tick()
        {
            if (!IsConfigured || _running) return;
            var now = Now();
            if (now < _retryAt) return;
            bool pullDue = now - _lastPull >= TimeSpan.FromSeconds(Math.Max(10, Settings.PollSeconds));
            bool pushDue = now >= _pushDueAt;
            if (pullDue || pushDue) _ = RunOnceAsync(pullDue);
        }

        public async Task RunOnceAsync(bool pull)
        {
            if (!IsConfigured) return;
            if (_running) { _rerun = true; _rerunPull |= pull; return; }
            _running = true;
            try
            {
                do
                {
                    bool doPull = pull || _rerunPull;
                    _rerun = false; _rerunPull = false; pull = false;
                    _pushDueAt = DateTime.MaxValue;
                    SetStatus("동기화 중…");
                    if (doPull) { await PullAsync(); _lastPull = Now(); }
                    await PushAllAsync();
                } while (_rerun);
                _retryAt = DateTime.MinValue;
                var errors = _store.Data.Notes.Count(n => n.SyncError != null);
                SetStatus(errors > 0
                    ? $"동기화됨 {DateTime.Now:HH:mm} (메모 {errors}개 실패)"
                    : $"동기화됨 {DateTime.Now:HH:mm}");
            }
            catch (NotionException ex) when (ex.Status == 401)
            {
                SetStatus("토큰이 맞지 않음 — 설정에서 다시 연결하세요");
                _retryAt = Now() + TimeSpan.FromSeconds(60);
            }
            catch (NotionException ex) when (ex.Status == 404 && ex.Message.Contains("data_source", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("메모 DB를 찾을 수 없음 — DB가 연결에 공유됐는지 확인하세요");
                _retryAt = Now() + TimeSpan.FromSeconds(60);
            }
            catch (NotionException ex)
            {
                SetStatus("Notion 오류: " + Short(ex.Message));
                _retryAt = Now() + TimeSpan.FromSeconds(30);
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
            {
                SetStatus("오프라인 — 연결되면 다시 보냄");
                _retryAt = Now() + TimeSpan.FromSeconds(15);
            }
            catch (Exception ex)
            {
                SetStatus("동기화 오류: " + Short(ex.Message));
                _retryAt = Now() + TimeSpan.FromSeconds(30);
            }
            finally
            {
                _running = false;
                if (_pushDueAt == DateTime.MaxValue && _store.Data.Notes.Any(NeedsPush)) _pushDueAt = Now();
                SyncFinished?.Invoke();
            }
        }

        private static string Short(string s) => s.Length > 80 ? s.Substring(0, 80) + "…" : s;

        // ---------- 보내기 ----------

        private static bool NeedsPush(Note n) =>
            n.SyncError == null &&
            (n.PendingDelete || n.DirtyContent || n.DirtyMeta);

        private async Task PushAllAsync()
        {
            foreach (var note in _store.Data.Notes.ToList())
            {
                if (!_store.Data.Notes.Contains(note) || !NeedsPush(note)) continue;
                await PushNoteAsync(note);
            }
        }

        private JsonObject BuildProps(Note n)
        {
            return new JsonObject
            {
                [Settings.TitleProperty] = new JsonObject { ["title"] = NotionClient.RichText(n.Title) },
                [NotionSchema.ColorName] = new JsonObject
                {
                    ["select"] = new JsonObject { ["name"] = NoteColors.IsValid(n.Color) ? n.Color : NoteColors.Default },
                },
                [NotionSchema.FolderName] = new JsonObject
                {
                    ["select"] = string.IsNullOrWhiteSpace(n.Folder) ? null : new JsonObject { ["name"] = CleanSelect(n.Folder) },
                },
            };
        }

        /// <summary>Notion 선택 값은 쉼표를 못 쓰고 100자까지다.</summary>
        public static string CleanSelect(string s)
        {
            var t = s.Replace(',', ' ').Trim();
            return t.Length > 100 ? t.Substring(0, 100) : t;
        }

        private async Task PushNoteAsync(Note note)
        {
            var client = _client!;
            var ds = Settings.DataSourceId!;

            if (note.PendingDelete)
            {
                if (note.PageId != null)
                {
                    try { await client.TrashPageAsync(note.PageId); }
                    catch (NotionException ex) when (ex.Status == 404 || ex.Status == 400) { }
                }
                _store.MoveToTrash(note);
                note.PendingDelete = false;
                return;
            }

            var text = note.Text;
            var color = note.Color;
            var folder = note.Folder;

            if (note.PageId == null)
            {
                if (text.Length == 0 && folder.Length == 0) { note.DirtyContent = note.DirtyMeta = false; return; }
                var lines = NoteText.SplitLines(text);
                var first = new JsonArray();
                foreach (var l in lines.Take(100)) first.Add(NotionClient.Paragraph(l));
                JsonNode page;
                try { page = await client.CreatePageAsync(ds, BuildProps(note), first); }
                catch (NotionException ex) when (ex.Status == 400)
                {
                    note.SyncError = ex.Message;
                    return;
                }
                note.PageId = NotionClient.Id(page);
                string? lastEdited = page["last_edited_time"]?.GetValue<string>();
                if (lines.Count > 100)
                {
                    string? after = null;
                    var existing = await client.ListTextBlocksAsync(note.PageId);
                    if (existing.Count > 0) after = existing[^1].Id;
                    for (int i = 100; i < lines.Count; i += 100)
                    {
                        var chunk = new JsonArray();
                        foreach (var l in lines.Skip(i).Take(100)) chunk.Add(NotionClient.Paragraph(l));
                        var created = await client.AppendChildrenAsync(note.PageId, chunk, after);
                        if (created.Count > 0) after = NotionClient.Id(created[^1]);
                    }
                    lastEdited = (await client.GetPageAsync(note.PageId))["last_edited_time"]?.GetValue<string>();
                }
                note.Remote = new RemoteState
                {
                    Blocks = await client.ListTextBlocksAsync(note.PageId),
                    SyncedText = text,
                    LastEdited = lastEdited,
                };
            }
            else
            {
                bool retried = false;
                while (true)
                {
                    try
                    {
                        if (note.DirtyContent && text != note.Remote.SyncedText)
                        {
                            await DiffPushAsync(client, note, text);
                        }
                        note.Remote.SyncedText = text;
                        var page = await client.UpdatePageAsync(note.PageId, BuildProps(note));
                        note.Remote.LastEdited = page["last_edited_time"]?.GetValue<string>();
                        break;
                    }
                    catch (NotionException ex) when (ex.Status == 400 || ex.Status == 404 || ex.Status == 409)
                    {
                        // 페이지가 지워졌거나, 블록 목록이 Notion과 달라졌거나, 접근 권한이 없어졌다.
                        JsonNode? page = null;
                        try { page = await client.GetPageAsync(note.PageId); }
                        catch (NotionException ex2) when (ex2.Status == 404) { }

                        if (page == null)
                        {
                            // 연결이 페이지를 못 본다 → 새 페이지로 다시 올린다.
                            note.PageId = null;
                            note.Remote = new RemoteState();
                            note.DirtyContent = true;
                            SchedulePush(TimeSpan.Zero);
                            return;
                        }
                        if (NotionClient.IsTrashed(page) || !InThisDataSource(page))
                        {
                            RemoveRemote(note);
                            return;
                        }
                        if (retried) { note.SyncError = ex.Message; return; }
                        retried = true;
                        note.Remote.Blocks = await client.ListTextBlocksAsync(note.PageId);
                        note.Remote.SyncedText = null;
                    }
                }
            }

            // 보내는 동안 사용자가 더 고쳤으면 다시 보내야 하니 dirty 를 유지한다.
            if (note.Text == text) note.DirtyContent = false;
            if (note.Color == color && note.Folder == folder) note.DirtyMeta = false;
            if (note.DirtyContent || note.DirtyMeta) SchedulePush(PushDelay);
        }

        /// <summary>바뀐 줄만 Notion에 반영한다. 앞뒤로 같은 줄은 그대로 두고 가운데만 고친다.</summary>
        private static async Task DiffPushAsync(NotionClient client, Note note, string text)
        {
            var pageId = note.PageId!;
            var oldBlocks = note.Remote.Blocks;
            var newLines = NoteText.SplitLines(text);

            int pre = 0;
            while (pre < oldBlocks.Count && pre < newLines.Count && oldBlocks[pre].Text == newLines[pre]) pre++;
            int suf = 0;
            while (suf < oldBlocks.Count - pre && suf < newLines.Count - pre &&
                   oldBlocks[oldBlocks.Count - 1 - suf].Text == newLines[newLines.Count - 1 - suf]) suf++;

            int oldMid = oldBlocks.Count - pre - suf;
            int newMid = newLines.Count - pre - suf;

            // Notion은 "맨 앞에 넣기"를 못 하므로, 맨 앞에 줄을 넣어야 하면 전체를 앞에서부터 다시 쓴다.
            if (pre == 0 && newMid > oldMid && oldBlocks.Count > 0 && Math.Min(oldMid, newMid) == 0)
            {
                pre = 0; suf = 0;
                oldMid = oldBlocks.Count;
                newMid = newLines.Count;
            }

            var result = new List<RemoteBlock>(oldBlocks.Take(pre));
            int common = Math.Min(oldMid, newMid);

            for (int k = 0; k < common; k++)
            {
                var b = oldBlocks[pre + k];
                var line = newLines[pre + k];
                if (b.Text != line) await client.UpdateTextBlockAsync(b.Id, b.Type, line);
                result.Add(new RemoteBlock { Id = b.Id, Type = b.Type, Text = line });
            }
            for (int k = common; k < oldMid; k++)
            {
                await client.DeleteBlockAsync(oldBlocks[pre + k].Id);
            }
            if (newMid > common)
            {
                string? after = result.Count > 0 ? result[^1].Id : null;
                var toAdd = newLines.Skip(pre + common).Take(newMid - common).ToList();
                for (int i = 0; i < toAdd.Count; i += 100)
                {
                    var chunk = new JsonArray();
                    var part = toAdd.Skip(i).Take(100).ToList();
                    foreach (var l in part) chunk.Add(NotionClient.Paragraph(l));
                    var created = await client.AppendChildrenAsync(pageId, chunk, after);
                    for (int c = 0; c < created.Count && c < part.Count; c++)
                    {
                        result.Add(new RemoteBlock
                        {
                            Id = NotionClient.Id(created[c]),
                            Type = created[c]["type"]?.GetValue<string>() ?? "paragraph",
                            Text = part[c],
                        });
                    }
                    if (created.Count < part.Count)
                        throw new NotionException(409, "append_mismatch", "블록 추가 결과가 예상과 다름");
                    after = result[^1].Id;
                }
            }
            result.AddRange(oldBlocks.Skip(oldBlocks.Count - suf));
            note.Remote.Blocks = result;
        }

        // ---------- 가져오기 ----------

        private bool InThisDataSource(JsonNode page)
        {
            var parent = page["parent"];
            if (parent == null) return true; // 모르면 지우지 않는다
            var type = parent["type"]?.GetValue<string>();
            var ds = parent["data_source_id"]?.GetValue<string>();
            if (ds == null) return type == "database_id"; // 페이지/작업공간 아래로 옮겨졌으면 false
            return NotionIds.Same(ds, Settings.DataSourceId);
        }

        private void RemoveRemote(Note note)
        {
            note.PendingDelete = false;
            _store.MoveToTrash(note);
            NoteRemovedRemotely?.Invoke(note);
        }

        private bool MaybeChanged(string? remoteEdited, string? knownEdited)
        {
            if (remoteEdited == null || knownEdited == null) return true;
            if (!DateTimeOffset.TryParse(remoteEdited, out var r) || !DateTimeOffset.TryParse(knownEdited, out var k)) return true;
            if (r > k) return true;
            return Now() - r.UtcDateTime < RecentWindow;
        }

        private async Task PullAsync()
        {
            var client = _client!;
            var pages = await client.QueryAllPagesAsync(Settings.DataSourceId!);
            var seen = new HashSet<string>();

            foreach (var page in pages)
            {
                if (NotionClient.IsTrashed(page)) continue;
                var pageId = NotionClient.Id(page);
                seen.Add(NotionIds.Normalize(pageId));
                var edited = page["last_edited_time"]?.GetValue<string>();
                var remoteFolder = NotionClient.GetSelectName(page, NotionSchema.FolderName) ?? "";
                var remoteColor = NotionClient.GetSelectName(page, NotionSchema.ColorName);

                var note = _store.FindByPage(pageId);
                if (note == null)
                {
                    var blocks = await client.ListTextBlocksAsync(pageId);
                    var t = NoteText.JoinLines(blocks.Select(b => b.Text));
                    note = new Note
                    {
                        PageId = pageId,
                        Text = t,
                        Folder = remoteFolder,
                        Color = NoteColors.IsValid(remoteColor) ? remoteColor! : NoteColors.Default,
                        IsOpen = false,
                        Remote = new RemoteState { Blocks = blocks, SyncedText = t, LastEdited = edited },
                    };
                    if (DateTime.TryParse(page["created_time"]?.GetValue<string>(), out var ct)) note.CreatedAt = ct.ToUniversalTime();
                    note.UpdatedAt = Now();
                    _store.Add(note);
                    NoteAddedRemotely?.Invoke(note);
                    continue;
                }
                if (note.PendingDelete) continue;

                bool changed = false;
                if (!note.DirtyMeta)
                {
                    if (note.Folder != remoteFolder) { note.Folder = remoteFolder; changed = true; }
                    if (NoteColors.IsValid(remoteColor) && note.Color != remoteColor) { note.Color = remoteColor!; changed = true; }
                }

                if (MaybeChanged(edited, note.Remote.LastEdited))
                {
                    var blocks = await client.ListTextBlocksAsync(pageId);
                    var remoteText = NoteText.JoinLines(blocks.Select(b => b.Text));
                    note.Remote.Blocks = blocks;
                    if (remoteText != note.Remote.SyncedText)
                    {
                        if (!note.DirtyContent)
                        {
                            note.Text = remoteText;
                            changed = true;
                        }
                        note.Remote.SyncedText = remoteText;
                    }
                    note.Remote.LastEdited = edited;
                }

                if (changed)
                {
                    note.UpdatedAt = Now();
                    NoteUpdatedRemotely?.Invoke(note);
                }
            }

            // DB 목록에서 사라진 페이지: 휴지통으로 갔거나, 다른 곳으로 옮겨졌거나, 권한이 없어졌다.
            foreach (var note in _store.Data.Notes.ToList())
            {
                if (note.PageId == null || note.PendingDelete) continue;
                if (seen.Contains(NotionIds.Normalize(note.PageId))) continue;
                JsonNode? page = null;
                try { page = await client.GetPageAsync(note.PageId); }
                catch (NotionException ex) when (ex.Status == 404) { }

                if (page == null)
                {
                    note.PageId = null;
                    note.Remote = new RemoteState();
                    note.DirtyContent = note.Text.Length > 0;
                    if (note.DirtyContent) SchedulePush(TimeSpan.Zero);
                }
                else if (NotionClient.IsTrashed(page) || !InThisDataSource(page))
                {
                    RemoveRemote(note);
                }
            }
        }
    }

    /// <summary>설정 창에서 쓰는 Notion 준비 작업.</summary>
    public static class NotionSetup
    {
        public static JsonObject SchemaProperties()
        {
            var options = new JsonArray();
            for (int i = 0; i < NoteColors.Names.Length; i++)
                options.Add(new JsonObject { ["name"] = NoteColors.Names[i], ["color"] = NoteColors.NotionColors[i] });
            return new JsonObject
            {
                [NotionSchema.TitleName] = new JsonObject { ["title"] = new JsonObject() },
                [NotionSchema.FolderName] = new JsonObject { ["select"] = new JsonObject() },
                [NotionSchema.ColorName] = new JsonObject { ["select"] = new JsonObject { ["options"] = options } },
            };
        }

        public class DbInfo
        {
            public string DataSourceId { get; set; } = "";
            public string Title { get; set; } = "";
            public string? Url { get; set; }
            public string TitleProperty { get; set; } = NotionSchema.TitleName;
        }

        /// <summary>부모 페이지 안에 새 메모 DB를 만든다.</summary>
        public static async Task<DbInfo> CreateNotesDatabaseAsync(NotionClient client, string parentPageId, string title = "Sticky Notes")
        {
            var db = await client.CreateDatabaseAsync(parentPageId, title, SchemaProperties());
            var dsId = (db["data_sources"] as JsonArray)?.FirstOrDefault()?["id"]?.GetValue<string>()
                       ?? throw new NotionException(500, "no_data_source", "새 DB에서 data source를 찾지 못함");
            return await UseExistingAsync(client, dsId);
        }

        /// <summary>
        /// 붙여넣은 Notion 링크로 연결한다. DB 링크면 그 DB를 쓰고, 일반 페이지 링크면 그 안에 새 메모 DB를 만든다.
        /// </summary>
        public static async Task<(DbInfo info, bool created)> UseLinkAsync(NotionClient client, string urlOrId)
        {
            var id = NotionIds.FromUrlOrId(urlOrId)
                     ?? throw new NotionException(400, "bad_link", "링크에서 Notion ID를 찾지 못했습니다.");
            try
            {
                var db = await client.GetDatabaseAsync(id);
                var dsId = (db["data_sources"] as JsonArray)?.FirstOrDefault()?["id"]?.GetValue<string>();
                if (dsId != null) return (await UseExistingAsync(client, dsId), false);
            }
            catch (NotionException ex) when (ex.Status == 404 || ex.Status == 400) { }
            try { return (await UseExistingAsync(client, id), false); }
            catch (NotionException ex) when (ex.Status == 404 || (ex.Status == 400 && ex.Code != "bad_schema")) { }
            try { await client.GetPageAsync(id); }
            catch (NotionException ex) when (ex.Status == 404)
            {
                throw new NotionException(404, "not_shared",
                    "이 페이지를 볼 수 없습니다. Notion에서 그 페이지의 ••• → 연결 메뉴로 이 앱의 연결을 추가했는지 확인하세요.");
            }
            return (await CreateNotesDatabaseAsync(client, id), true);
        }

        /// <summary>기존 DB(data source)를 쓴다. 폴더/색상 속성이 없으면 추가한다.</summary>
        public static async Task<DbInfo> UseExistingAsync(NotionClient client, string dataSourceId)
        {
            var ds = await client.GetDataSourceAsync(dataSourceId);
            var props = ds["properties"] as JsonObject ?? new JsonObject();
            string titleProp = NotionSchema.TitleName;
            foreach (var kv in props)
                if (kv.Value?["type"]?.GetValue<string>() == "title") titleProp = kv.Key;

            var add = new JsonObject();
            var schema = SchemaProperties();
            foreach (var name in new[] { NotionSchema.FolderName, NotionSchema.ColorName })
            {
                if (props.ContainsKey(name))
                {
                    var type = props[name]?["type"]?.GetValue<string>();
                    if (type != "select")
                        throw new NotionException(400, "bad_schema", $"DB의 '{name}' 속성이 '선택(select)' 형식이 아닙니다.");
                }
                else
                {
                    add[name] = schema[name]!.DeepClone();
                }
            }
            if (add.Count > 0) await client.UpdateDataSourceAsync(dataSourceId, add);

            return new DbInfo
            {
                DataSourceId = NotionClient.Id(ds),
                Title = NotionClient.PlainText(ds["title"]) is { Length: > 0 } t ? t : "(제목 없음)",
                Url = ds["url"]?.GetValue<string>(),
                TitleProperty = titleProp,
            };
        }
    }
}

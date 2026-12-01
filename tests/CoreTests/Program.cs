using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NotionSticky.Core;

namespace CoreTests
{
    public static class Program
    {
        static int _fail;
        static void Check(bool ok, string name)
        {
            Console.WriteLine((ok ? "  OK   " : "  FAIL ") + name);
            if (!ok) _fail++;
        }

        public static async Task<int> Main()
        {
            using var fake = new FakeNotion();
            var clock = new DateTime(2026, 11, 30, 3, 0, 10, DateTimeKind.Utc);
            fake.Clock = () => clock;

            var dir = Path.Combine(Path.GetTempPath(), "ns-test-" + Guid.NewGuid().ToString("N"));
            var store = new NoteStore(Path.Combine(dir, "data.json"));
            var client = new NotionClient("secret_test", fake.BaseUrl, new HttpClientHandler { UseProxy = false }) { MinInterval = TimeSpan.Zero };
            var engine = new SyncEngine(store) { Now = () => clock };

            int updated = 0, added = 0, removed = 0;
            engine.NoteUpdatedRemotely += _ => updated++;
            engine.NoteAddedRemotely += _ => added++;
            engine.NoteRemovedRemotely += _ => removed++;

            Console.WriteLine("[연결/DB 만들기]");
            var self = await client.GetSelfAsync();
            Check(self["name"]!.GetValue<string>() == "테스트 연결", "토큰 확인 (users/me)");
            var parent = fake.AddSharedPage("공유된 페이지");
            var pages = await client.SearchAsync("", "page");
            Check(pages.Count == 1, "공유된 페이지 검색");
            var info = await NotionSetup.CreateNotesDatabaseAsync(client, parent);
            Check(info.TitleProperty == "이름" && fake.DataSources.Count == 1, "새 메모 DB 만들기");
            store.Data.Settings.DataSourceId = info.DataSourceId;
            store.Data.Settings.TitleProperty = info.TitleProperty;
            engine.SetClient(client);
            Check(engine.IsConfigured, "엔진 연결됨");

            var bad = new NotionClient("wrong", fake.BaseUrl, new HttpClientHandler { UseProxy = false });
            try { await bad.GetSelfAsync(); Check(false, "잘못된 토큰은 401"); }
            catch (NotionException e) { Check(e.Status == 401, "잘못된 토큰은 401"); }

            Console.WriteLine("[앱 → Notion]");
            var n = new Note { Text = "Hello\nWorld" };
            store.Add(n);
            engine.MarkContentChanged(n);
            await engine.RunOnceAsync(pull: false);
            Check(n.PageId != null, "새 메모가 Notion 페이지로 만들어짐");
            var p = fake.PageOf(n.PageId!);
            Check(fake.TextOf(p) == "Hello\nWorld", "본문이 같음");
            Check(p.Props["이름"] == "" && p.Props["색상"] == "노랑" && p.Props["폴더"] == null, "제목 없이 올라감, 색상/폴더 속성");
            Check(!n.DirtyContent, "보낸 뒤 dirty 해제");

            int before = fake.Requests;
            n.Text = "Hello\nThere\nWorld";
            engine.MarkContentChanged(n);
            await engine.RunOnceAsync(false);
            Check(fake.TextOf(p) == "Hello\nThere\nWorld", "가운데 줄 추가");
            Check(fake.Requests - before == 2, $"요청 수가 적음 (줄 추가 1 + 속성 1) = {fake.Requests - before}");

            n.Text = "Top\nHello\nThere\nWorld";
            engine.MarkContentChanged(n);
            await engine.RunOnceAsync(false);
            Check(fake.TextOf(p) == "Top\nHello\nThere\nWorld", "맨 앞 줄 추가");
            Check(p.Props["이름"] == "", "첫 줄을 제목으로 넣지 않음");
            n.Title = "내 제목"; engine.MarkTitleChanged(n);
            await engine.RunOnceAsync(false);
            Check(p.Props["이름"] == "내 제목" && !n.DirtyTitle, "앱 제목 → Notion 제목");
            n.Title = ""; engine.MarkTitleChanged(n);
            await engine.RunOnceAsync(false);
            Check(p.Props["이름"] == "", "제목 지우기");

            n.Text = "Top\nWorld";
            engine.MarkContentChanged(n);
            await engine.RunOnceAsync(false);
            Check(fake.TextOf(p) == "Top\nWorld", "줄 삭제");

            n.Text = "";
            engine.MarkContentChanged(n);
            await engine.RunOnceAsync(false);
            Check(fake.TextOf(p) == "" && p.Children.Count == 0, "모두 지우기");

            n.Text = new string('가', 4500) + "\n끝";
            engine.MarkContentChanged(n);
            await engine.RunOnceAsync(false);
            Check(fake.TextOf(p) == n.Text, "2000자 넘는 줄");

            n.Color = "파랑"; n.Folder = "학교";
            engine.MarkMetaChanged(n);
            await engine.RunOnceAsync(false);
            Check(p.Props["색상"] == "파랑" && p.Props["폴더"] == "학교", "앱에서 색상/폴더 변경");

            Console.WriteLine("[Notion → 앱]");
            clock = clock.AddMinutes(5);
            fake.SetProp(p, "폴더", "연구");
            updated = 0;
            await engine.RunOnceAsync(pull: true);
            Check(n.Folder == "연구" && updated == 1, "Notion에서 폴더 변경 반영");

            // 같은 분 안에 본문이 바뀌어도 잡아야 한다 (수정 시각이 분 단위)
            fake.EditLine(p, 1, "Notion에서 고침");
            await engine.RunOnceAsync(true);
            Check(n.Text.EndsWith("\nNotion에서 고침"), "같은 분 안의 Notion 본문 수정 반영");

            clock = clock.AddMinutes(10);
            int reqBefore = fake.Requests;
            await engine.RunOnceAsync(true);
            Check(fake.Requests - reqBefore == 2, $"변경 없으면 가져오기는 요청 2개 (폴더 목록 + 조회) = {fake.Requests - reqBefore}");

            clock = clock.AddMinutes(1);
            fake.EditLine(p, 1, "나중 수정");
            await engine.RunOnceAsync(true);
            Check(n.Text.EndsWith("\n나중 수정"), "나중 분의 Notion 본문 수정 반영");

            Console.WriteLine("[충돌: 양쪽이 같이 고침 → 앱이 이김]");
            clock = clock.AddMinutes(1);
            fake.EditLine(p, 1, "Notion 쪽");
            n.Text = "앱 쪽 첫 줄\n앱 쪽";
            engine.MarkContentChanged(n);
            await engine.RunOnceAsync(true);
            Check(fake.TextOf(p) == "앱 쪽 첫 줄\n앱 쪽" && n.Text == "앱 쪽 첫 줄\n앱 쪽", "앱 본문이 남음");

            Console.WriteLine("[Notion에서 새 페이지 / 삭제]");
            var ext = fake.AddPageExternally(info.DataSourceId, "외부", "Notion에서 만든 메모", "둘째 줄");
            fake.SetProp(ext, "폴더", "집");
            added = 0;
            await engine.RunOnceAsync(true);
            var en = store.FindByPage(ext.Id);
            Check(en != null && en.Text == "Notion에서 만든 메모\n둘째 줄" && en.Folder == "집" && !en.IsOpen && added == 1, "새 페이지가 앱에 추가 (닫힌 상태)");

            clock = clock.AddMinutes(3);
            fake.TrashPage(ext);
            removed = 0;
            await engine.RunOnceAsync(true);
            Check(store.FindByPage(ext.Id) == null && store.Data.Trash.Any(t => t.PageId == ext.Id) && removed == 1, "Notion에서 지우면 앱 보관함으로");

            Console.WriteLine("[앱에서 삭제]");
            var n2 = new Note { Text = "지울 메모" };
            store.Add(n2); engine.MarkContentChanged(n2);
            await engine.RunOnceAsync(false);
            var p2 = fake.PageOf(n2.PageId!);
            engine.DeleteNote(n2);
            await engine.RunOnceAsync(false);
            Check(p2.Trash && store.Find(n2.Id) == null, "Notion 페이지가 휴지통으로");

            Console.WriteLine("[오류 처리]");
            fake.Fail429Next = 1;
            n.Text += "\n429 테스트";
            engine.MarkContentChanged(n);
            await engine.RunOnceAsync(false);
            Check(fake.TextOf(p) == n.Text, "429 뒤 다시 보내서 성공");

            // Notion에서 페이지를 지웠는데 앱에서 고친 경우
            clock = clock.AddMinutes(3);
            var n3 = new Note { Text = "곧 지워질 메모" };
            store.Add(n3); engine.MarkContentChanged(n3);
            await engine.RunOnceAsync(false);
            fake.TrashPage(fake.PageOf(n3.PageId!));
            n3.Text = "고침";
            engine.MarkContentChanged(n3);
            await engine.RunOnceAsync(false);
            Check(store.Find(n3.Id) == null, "지워진 페이지에 보내면 앱에서도 보관함으로");

            Console.WriteLine("[무작위 편집 200회]");
            var rnd = new Random(7);
            var words = new[] { "a", "b", "가", "나", "", "길게 쓴 문장입니다", "x" };
            bool allOk = true;
            for (int i = 0; i < 200; i++)
            {
                var lines = NoteText.SplitLines(n.Text);
                int op = rnd.Next(4);
                if (op == 0 || lines.Count == 0) lines.Insert(rnd.Next(lines.Count + 1), words[rnd.Next(words.Length)]);
                else if (op == 1) lines.RemoveAt(rnd.Next(lines.Count));
                else if (op == 2) lines[rnd.Next(lines.Count)] = words[rnd.Next(words.Length)] + i;
                else { int c = rnd.Next(1, 4); for (int k = 0; k < c; k++) lines.Insert(rnd.Next(lines.Count + 1), "줄" + i + k); }
                n.Text = NoteText.JoinLines(lines);
                engine.MarkContentChanged(n);
                await engine.RunOnceAsync(i % 10 == 0);
                if (fake.TextOf(p) != n.Text) { allOk = false; Console.WriteLine($"   불일치 at {i}"); break; }
                // 블록 목록도 Notion과 같아야 한다
                if (!n.Remote.Blocks.Select(b => b.Id).SequenceEqual(p.Children.Select(c => c.Id))) { allOk = false; Console.WriteLine($"   블록 ID 불일치 at {i}"); break; }
            }
            Check(allOk, "무작위 편집 후 본문/블록이 Notion과 같음");

            Console.WriteLine("[기존 페이지의 제목·서식·내용 지키기]");
            clock = clock.AddMinutes(5);
            var old = fake.AddPageExternally(info.DataSourceId, "원래 제목", "굵은 글", "보통 글", "할 일", "토글", "첫째\n둘째");
            old.Children[0].Data = JsonNode.Parse("""
                {"rich_text":[
                  {"type":"text","text":{"content":"굵은"},"annotations":{"bold":true},"plain_text":"굵은"},
                  {"type":"text","text":{"content":" 글"},"plain_text":" 글"}]}
                """)!.AsObject();
            old.Children[2].Type = "to_do";
            old.Children[2].Data = JsonNode.Parse("""
                {"checked":true,"rich_text":[{"type":"text","text":{"content":"할 일"},"plain_text":"할 일"}]}
                """)!.AsObject();
            old.Children[3].HasChildren = true;
            await engine.RunOnceAsync(true);
            var o = store.FindByPage(old.Id)!;
            Check(o.Title == "원래 제목", "가져온 메모는 Notion 제목을 씀");
            bool Bold(FakeNotion.Block b) => b.Data?["rich_text"]?[0]?["annotations"]?["bold"]?.GetValue<bool>() == true;

            o.Color = "초록"; engine.MarkMetaChanged(o); await engine.RunOnceAsync(false);
            Check(old.Props["이름"] == "원래 제목" && old.Props["색상"] == "초록", "색상을 바꿔도 제목 유지");

            o.Text = o.Text.Replace("굵은 글", "굵은 새 글"); engine.MarkContentChanged(o); await engine.RunOnceAsync(false);
            Check(old.Props["이름"] == "원래 제목" && fake.TextOf(old) == o.Text, "본문을 고쳐도 제목 유지");
            Check(Bold(old.Children[0]) && old.Children[0].Data!["rich_text"]!.AsArray().Count >= 2, "고친 줄의 굵게 유지");

            var ids = old.Children.Select(c => c.Id).ToList();
            o.Text = o.Text.Replace("둘째", "둘째 고침"); engine.MarkContentChanged(o); await engine.RunOnceAsync(false);
            Check(old.Children.Select(c => c.Id).SequenceEqual(ids) && fake.TextOf(old) == o.Text, "여러 줄 블록의 한 줄 수정 → 블록 유지");

            foreach (var s in o.Styles) s.Start += "새 첫 줄\n".Length; // 앱의 입력칸처럼 서식 위치도 옮긴다
            o.Text = "새 첫 줄\n" + o.Text; engine.MarkContentChanged(o); await engine.RunOnceAsync(false);
            Check(fake.TextOf(old) == o.Text && Bold(old.Children[1]), "맨 앞에 줄을 넣어도 서식 유지");
            Check(old.Children.Skip(2).Select(c => c.Id).SequenceEqual(ids.Skip(1)), "맨 앞에 넣을 때 나머지 블록은 그대로");
            Check(old.Children[3].Type == "to_do" && old.Children[3].Data!["checked"]!.GetValue<bool>(), "체크 표시 유지");

            o.Text = o.Text.Replace("\n토글", ""); engine.MarkContentChanged(o); await engine.RunOnceAsync(false);
            Check(old.Children.Any(c => c.Id == ids[3] && c.Text == "") && fake.TextOf(old) == o.Text, "하위 내용이 있는 블록은 지우지 않고 비움");

            clock = clock.AddMinutes(3);
            fake.SetProp(p, "이름", "Notion에서 정한 제목");
            await engine.RunOnceAsync(true);
            n.Text = "바뀐 첫 줄\n" + n.Text; engine.MarkContentChanged(n); await engine.RunOnceAsync(false);
            Check(n.Title == "Notion에서 정한 제목" && p.Props["이름"] == "Notion에서 정한 제목", "Notion에서 바꾼 제목 유지");

            var bare = fake.AddPageExternally(info.DataSourceId, "제목만 있음");
            await engine.RunOnceAsync(true);
            var em = store.FindByPage(bare.Id)!;
            em.Folder = "보관"; engine.MarkMetaChanged(em); await engine.RunOnceAsync(false);
            Check(em.Title == "제목만 있음" && bare.Props["이름"] == "제목만 있음", "본문 없는 페이지의 제목 유지");

            Console.WriteLine("[폴더]");
            var ds = info.DataSourceId;
            clock = clock.AddMinutes(3);
            await engine.RunOnceAsync(true);
            Check(engine.AddFolder("새폴더") == null && engine.Folders().Contains("새폴더"), "빈 폴더 만들기");
            Check(engine.AddFolder("새폴더") != null && engine.AddFolder("  ") != null, "같은 이름·빈 이름은 거절");
            await engine.RunOnceAsync(false);
            Check(fake.OptionsOf(ds, "폴더").Contains("새폴더") && store.Data.NewFolders.Count == 0, "빈 폴더가 Notion에 생김");
            await engine.RunOnceAsync(true);
            Check(engine.Folders().Contains("새폴더"), "가져온 뒤에도 빈 폴더 유지");

            em.Folder = "새폴더"; engine.MarkMetaChanged(em); await engine.RunOnceAsync(false);
            Check(bare.Props["폴더"] == "새폴더", "메모를 폴더에 넣기");

            Check(engine.RenameFolder("새폴더", "바꾼폴더") == null && em.Folder == "바꾼폴더", "폴더 이름 바꾸기");
            var late = fake.AddPageExternally(ds, "나중 페이지", "x");
            fake.SetProp(late, "폴더", "새폴더");
            await engine.RunOnceAsync(false);
            var options = fake.OptionsOf(ds, "폴더");
            Check(bare.Props["폴더"] == "바꾼폴더" && options.Contains("바꾼폴더") && !options.Contains("새폴더"), "Notion에서도 이름이 바뀜");
            Check(late.Props["폴더"] == "바꾼폴더", "그 사이 Notion에서 넣은 페이지도 옮겨짐");
            Check(!engine.Folders().Contains("새폴더") && store.Data.RemovedFolders.Count == 0, "예전 폴더가 남지 않음");

            fake.RenameOption(ds, "폴더", "바꾼폴더", "노션폴더");
            await engine.RunOnceAsync(true);
            Check(em.Folder == "노션폴더" && engine.Folders().Contains("노션폴더") && !engine.Folders().Contains("바꾼폴더"), "Notion에서 바꾼 폴더 이름 반영");

            engine.DeleteFolder("노션폴더");
            await engine.RunOnceAsync(false);
            Check(bare.Props["폴더"] == null && !bare.Trash && em.Folder == "" && !fake.OptionsOf(ds, "폴더").Contains("노션폴더"), "폴더 삭제 → 메모는 남고 폴더 없음");

            var blank = new Note { Folder = "연구" };
            store.Add(blank); engine.MarkMetaChanged(blank); await engine.RunOnceAsync(false);
            Check(blank.PageId == null, "제목·본문 없는 메모는 Notion에 안 만듦");
            store.Data.Notes.Remove(blank);

            Console.WriteLine("[예전 데이터 옮기기]");
            Directory.CreateDirectory(dir);
            var oldPath = Path.Combine(dir, "old.json");
            File.WriteAllText(oldPath, """
                {"Version":1,"Notes":[
                  {"Id":"a","PageId":"x","Text":"첫 줄\n둘째","Folder":"집","Remote":{"SyncedText":"첫 줄\n둘째","Title":"첫 줄"}},
                  {"Id":"b","PageId":"y","Text":"본문","FixedTitle":"원래 제목"},
                  {"Id":"c","PageId":"z","Text":"","Remote":{"SyncedText":""}},
                  {"Id":"d","Text":"안 보낸 메모"}]}
                """);
            var up = new NoteStore(oldPath);
            Check(up.Find("a")!.Title == "첫 줄" && up.Find("b")!.Title == "원래 제목", "Notion에 있던 제목은 그대로");
            Check(up.Find("c")!.Title == "" && up.Find("d")!.Title == "" && up.Data.Folders.SequenceEqual(new[] { "집" }) && up.Data.Version == 3, "빈 제목·폴더 목록");

            Console.WriteLine("[저장/불러오기]");
            store.Save();
            var store2 = new NoteStore(store.FilePath);
            Check(store2.Data.Notes.Count == store.Data.Notes.Count && store2.Find(n.Id)!.Text == n.Text, "JSON 저장 후 다시 읽기");

            Console.WriteLine("[업데이트]");
            var release = """
                {"target_commitish":"abc123","assets":[{"name":"NotionSticky.exe","size":3,
                 "digest":"sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
                 "browser_download_url":"https://github.com/Junsang25/MEMO-in-Notion/releases/download/latest/NotionSticky.exe"}]}
                """;
            var latest = Updater.ParseRelease(release);
            Check(!Updater.IsNewer(Updater.CommitOf("0.1.0+abc123"), latest) && Updater.IsNewer(Updater.CommitOf("0.1.0+old"), latest)
                  && Updater.IsNewer(Updater.CommitOf("0.1.0"), latest), "버전 비교");
            try { Updater.ParseRelease(release.Replace("github.com/Junsang25", "example.com/x")); Check(false, "다른 주소는 거절"); }
            catch (InvalidDataException) { Check(true, "다른 주소는 거절"); }

            var exePath = Path.Combine(dir, "app.exe");
            var newPath = Path.Combine(dir, "download.exe");
            File.WriteAllText(exePath, "old");
            File.WriteAllText(newPath, "bad");
            try { Updater.Verify(latest, newPath); Check(false, "확인값이 다르면 거절"); }
            catch (InvalidDataException) { Check(!File.Exists(newPath), "확인값이 다르면 거절"); }
            File.WriteAllText(newPath, "abc");
            Updater.Verify(latest, newPath);
            Updater.Swap(exePath, newPath);
            Check(File.ReadAllText(exePath) == "abc" && File.ReadAllText(exePath + ".old") == "old", "파일 바꾸기");
            try { Updater.Swap(exePath, newPath); Check(false, "새 파일이 없으면 되돌림"); }
            catch (IOException) { Check(File.ReadAllText(exePath) == "abc", "새 파일이 없으면 되돌림"); }
            Updater.CleanUp(exePath);
            Check(!File.Exists(exePath + ".old"), "예전 파일 정리");

            Console.WriteLine("[굵게·글씨 색·하이라이트]");
            clock = clock.AddMinutes(5);
            var f = new Note { Text = "빨간 글\n노란 줄" };
            f.Styles.Add(new StyleSpan { Start = 0, Length = 2, Bold = true, Color = "red" });
            store.Add(f); engine.MarkContentChanged(f);
            await engine.RunOnceAsync(false);
            var fp = fake.PageOf(f.PageId!);
            JsonNode Seg(int line, int i) => fp.Children[line].Data!["rich_text"]![i]!;
            string? ColorAt(int line, int i) => Seg(line, i)["annotations"]?["color"]?.GetValue<string>();
            bool BoldAt(int line, int i) => Seg(line, i)["annotations"]?["bold"]?.GetValue<bool>() == true;
            Check(BoldAt(0, 0) && ColorAt(0, 0) == "red" && !BoldAt(0, 1), "새 메모의 서식이 Notion에 감");

            var blockIds = fp.Children.Select(c => c.Id).ToList();
            f.Styles.Add(new StyleSpan { Start = 5, Length = 2, Color = "yellow_background" });
            engine.MarkContentChanged(f); await engine.RunOnceAsync(false);
            Check(ColorAt(1, 0) == "yellow_background" && fp.Children.Select(c => c.Id).SequenceEqual(blockIds) && !f.DirtyContent,
                "글자는 그대로 두고 서식만 바꿔도 보냄");

            f.Styles.Clear();
            engine.MarkContentChanged(f); await engine.RunOnceAsync(false);
            Check(!BoldAt(0, 0) && ColorAt(0, 0) == "default" && ColorAt(1, 0) == "default", "서식 지우기");

            clock = clock.AddMinutes(3);
            fp.Children[1].Data = JsonNode.Parse("""
                {"rich_text":[{"type":"text","text":{"content":"노란 줄"},"annotations":{"bold":true,"italic":true,"color":"blue"},"plain_text":"노란 줄"}]}
                """)!.AsObject();
            fake.SetProp(fp, "색상", "노랑"); // 수정 시각을 바꾼다
            updated = 0;
            await engine.RunOnceAsync(true);
            Check(updated == 1 && TextStyles.Key(f.Styles, f.Text) == "5,4,b,blue;", "Notion에서 바꾼 서식이 앱에 옴");

            f.Styles[0].Color = "green";
            engine.MarkContentChanged(f); await engine.RunOnceAsync(false);
            Check(ColorAt(1, 0) == "green" && Seg(1, 0)["annotations"]!["italic"]!.GetValue<bool>(), "앱에 없는 서식(기울임)은 유지");

            var mixed = new RemoteBlock
            {
                Text = "@철수 안녕",
                Data = """{"rich_text":[{"type":"mention","mention":{"type":"user","user":{"id":"u"}},"plain_text":"@철수"},{"type":"text","text":{"content":" 안녕"},"plain_text":" 안녕"}]}""",
            };
            var applied = RichTextMerge.ApplyStyle(RichTextMerge.Merge(mixed, "@철수 안녕!"), "@철수 안녕!",
                new() { new StyleSpan { Start = 4, Length = 2, Bold = true } });
            Check(applied[0]!["type"]!.GetValue<string>() == "mention" && applied[0]!["plain_text"] == null &&
                  applied.Any(x => x!["text"]?["content"]?.GetValue<string>() == "안녕" && x["annotations"]?["bold"]?.GetValue<bool>() == true),
                "멘션이 있는 줄에 서식 넣기");

            var oldFile = Path.Combine(dir, "v2.json");
            File.WriteAllText(oldFile, """
                {"Version":2,"Notes":[{"Id":"a","PageId":"p","Text":"새 줄\n굵게","Remote":{"SyncedText":"굵게",
                "Blocks":[{"Id":"b","Type":"paragraph","Text":"굵게","Data":"{\"rich_text\":[{\"type\":\"text\",\"text\":{\"content\":\"굵게\"},\"annotations\":{\"bold\":true}}]}"}]}}]}
                """);
            var upgraded = new NoteStore(oldFile).Data;
            Check(upgraded.Version == 3 && TextStyles.Key(upgraded.Notes[0].Styles, upgraded.Notes[0].Text) == "4,2,b,default;" &&
                  upgraded.Notes[0].Remote.SyncedStyle == "0,2,b,default;", "예전 데이터에 Notion 서식을 가져옴");

            Console.WriteLine("[ID 읽기]");
            Check(NotionIds.FromUrlOrId("https://www.notion.so/myws/Sticky-Notes-1a2b3c4d5e6f7a8b9c0d1e2f3a4b5c6d?v=abc") == "1a2b3c4d5e6f7a8b9c0d1e2f3a4b5c6d", "Notion 링크에서 ID");

            Console.WriteLine("[링크로 연결]");
            var dbId = fake.DataSources[info.DataSourceId].DbId;
            var (li, created) = await NotionSetup.UseLinkAsync(client, "https://www.notion.so/ws/Sticky-Notes-" + dbId.Replace("-", "") + "?v=1");
            Check(!created && NotionIds.Same(li.DataSourceId, info.DataSourceId), "DB 링크 → 그 DB 사용");
            var parent2 = fake.AddSharedPage("다른 페이지");
            var (li2, created2) = await NotionSetup.UseLinkAsync(client, "https://www.notion.so/" + parent2.Replace("-", ""));
            Check(created2 && fake.DataSources.Count == 2, "페이지 링크 → 그 안에 새 DB");
            try { await NotionSetup.UseLinkAsync(client, Guid.NewGuid().ToString("N")); Check(false, "공유 안 된 링크는 안내 오류"); }
            catch (NotionException e) { Check(e.Code == "not_shared", "공유 안 된 링크는 안내 오류"); }

            Console.WriteLine(_fail == 0 ? "\n모든 테스트 통과" : $"\n실패 {_fail}개");
            return _fail == 0 ? 0 : 1;
        }
    }
}

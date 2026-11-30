using System;
using System.IO;
using System.Linq;
using System.Net.Http;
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
            Check(p.Props["이름"] == "Hello" && p.Props["색상"] == "노랑" && p.Props["폴더"] == null, "이름/색상/폴더 속성");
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
            Check(p.Props["이름"] == "Top", "제목이 첫 줄로 바뀜");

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
            Check(fake.Requests - reqBefore == 1, $"변경 없으면 가져오기는 요청 1개 = {fake.Requests - reqBefore}");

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

            Console.WriteLine("[저장/불러오기]");
            store.Save();
            var store2 = new NoteStore(store.FilePath);
            Check(store2.Data.Notes.Count == store.Data.Notes.Count && store2.Find(n.Id)!.Text == n.Text, "JSON 저장 후 다시 읽기");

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

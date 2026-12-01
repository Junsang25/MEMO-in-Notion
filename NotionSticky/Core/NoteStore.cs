using System;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace NotionSticky.Core
{
    /// <summary>메모를 이 PC의 JSON 파일에 저장한다. 인터넷이 없어도 항상 여기 먼저 저장된다.</summary>
    public class NoteStore
    {
        private static readonly JsonSerializerOptions Options = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public string FilePath { get; }
        public AppData Data { get; private set; } = new();

        public NoteStore(string filePath)
        {
            FilePath = filePath;
            Load();
        }

        public void Load()
        {
            if (!File.Exists(FilePath)) { Data = new AppData(); return; }
            try
            {
                var json = File.ReadAllText(FilePath);
                Data = JsonSerializer.Deserialize<AppData>(json, Options) ?? new AppData();
                if (Data.Version < 2) UpgradeToVersion2();
                if (Data.Version < 3) UpgradeToVersion3();
            }
            catch (Exception)
            {
                // 깨진 파일은 지우지 않고 옆에 복사해 둔다.
                try { File.Copy(FilePath, FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss")); } catch { }
                Data = new AppData();
            }
        }

        /// <summary>제목칸과 폴더 목록이 없던 버전의 데이터를 옮긴다. Notion에 있던 제목은 그대로 둔다.</summary>
        private void UpgradeToVersion2()
        {
            foreach (var n in Data.Notes.Concat(Data.Trash))
            {
                var title = n.FixedTitle ?? (n.PageId == null
                    ? ""
                    : n.Remote.Title ?? NoteText.TitleOf(n.Remote.SyncedText ?? n.Text));
                n.Title = title == NoteText.EmptyTitle ? "" : title;
                n.FixedTitle = null;
                n.Remote.Title = null;
            }
            Data.Folders = Data.Notes.Select(n => n.Folder).Where(f => f.Length > 0).Distinct().ToList();
            Data.Version = 2;
        }

        /// <summary>서식이 없던 버전의 데이터를 옮긴다. Notion에 있던 서식을 가져와야 고칠 때 지워지지 않는다.</summary>
        private void UpgradeToVersion3()
        {
            foreach (var n in Data.Notes.Concat(Data.Trash))
            {
                n.Styles = TextStyles.Align(n.Text, n.Remote.Blocks);
                var synced = NoteText.JoinLines(n.Remote.Blocks.Select(b => b.Text));
                n.Remote.SyncedStyle = TextStyles.Key(TextStyles.FromBlocks(n.Remote.Blocks), synced);
            }
            Data.Version = 3;
        }

        public void Save()
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Data, Options));
            File.Move(tmp, FilePath, true);
        }

        public Note? Find(string id) => Data.Notes.FirstOrDefault(n => n.Id == id);

        public Note? FindByPage(string pageId) =>
            Data.Notes.FirstOrDefault(n => NotionIds.Same(n.PageId, pageId));

        public void Add(Note note) => Data.Notes.Add(note);

        /// <summary>메모를 목록에서 빼고 보관함에 넣는다.</summary>
        public void MoveToTrash(Note note)
        {
            Data.Notes.Remove(note);
            note.IsOpen = false;
            Data.Trash.Insert(0, note);
            if (Data.Trash.Count > 200) Data.Trash.RemoveRange(200, Data.Trash.Count - 200);
        }
    }
}

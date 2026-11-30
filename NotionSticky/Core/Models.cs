using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace NotionSticky.Core
{
    /// <summary>메모 색상. 이름은 Notion의 "색상" 선택 속성 값과 같다.</summary>
    public static class NoteColors
    {
        public static readonly string[] Names = { "노랑", "초록", "분홍", "보라", "파랑", "회색", "차콜" };
        public static readonly string[] NotionColors = { "yellow", "green", "pink", "purple", "blue", "gray", "brown" };
        public const string Default = "노랑";

        public static bool IsValid(string? name) => name != null && Array.IndexOf(Names, name) >= 0;
    }

    /// <summary>Notion 페이지 안의 글자 블록 하나 (메모의 한 줄).</summary>
    public class RemoteBlock
    {
        public string Id { get; set; } = "";
        public string Type { get; set; } = "paragraph";
        public string Text { get; set; } = "";
        /// <summary>블록의 종류별 내용(JSON). 글자 서식(rich_text)과 체크 표시 등을 지키는 데 쓴다.</summary>
        public string? Data { get; set; }
        public bool HasChildren { get; set; }
    }

    /// <summary>마지막으로 Notion과 맞춘 상태.</summary>
    public class RemoteState
    {
        public List<RemoteBlock> Blocks { get; set; } = new();
        /// <summary>Notion에 있다고 알고 있는 본문.</summary>
        public string? SyncedText { get; set; }
        /// <summary>Notion 페이지의 last_edited_time (분 단위로 잘려서 온다).</summary>
        public string? LastEdited { get; set; }
        /// <summary>마지막으로 확인한 Notion 페이지 제목.</summary>
        public string? Title { get; set; }
    }

    public class Note
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string? PageId { get; set; }

        /// <summary>본문. 줄바꿈은 항상 "\n".</summary>
        public string Text { get; set; } = "";
        public string Color { get; set; } = NoteColors.Default;
        public string Folder { get; set; } = "";

        /// <summary>Notion에서 정한 제목. 있으면 앱이 제목을 바꾸지 않는다. 없으면 첫 줄이 제목이 된다.</summary>
        public string? FixedTitle { get; set; }

        // 창 위치/크기는 이 PC에만 저장한다.
        public double? Left { get; set; }
        public double? Top { get; set; }
        public double Width { get; set; } = 320;
        public double Height { get; set; } = 320;
        public bool IsOpen { get; set; } = true;
        public bool Pinned { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        // 동기화 상태
        public bool DirtyContent { get; set; }
        public bool DirtyMeta { get; set; }
        public bool PendingDelete { get; set; }
        public string? SyncError { get; set; }
        public RemoteState Remote { get; set; } = new();

        [JsonIgnore] public string Title => FixedTitle ?? NoteText.TitleOf(Text);
    }

    public class AppSettings
    {
        /// <summary>Windows DPAPI로 암호화한 Notion 토큰 (Base64).</summary>
        public string? TokenProtected { get; set; }
        public string? DataSourceId { get; set; }
        public string? DatabaseTitle { get; set; }
        public string? DatabaseUrl { get; set; }
        public string TitleProperty { get; set; } = NotionSchema.TitleName;
        public int PollSeconds { get; set; } = 30;
        public bool StartWithWindows { get; set; }
    }

    public class AppData
    {
        public int Version { get; set; } = 1;
        public AppSettings Settings { get; set; } = new();
        public List<Note> Notes { get; set; } = new();
        /// <summary>지운 메모 보관함 (복구용, 최근 200개).</summary>
        public List<Note> Trash { get; set; } = new();
    }

    public static class NotionSchema
    {
        public const string TitleName = "이름";
        public const string FolderName = "폴더";
        public const string ColorName = "색상";
    }

    public static class NoteText
    {
        public static string Normalize(string? text) =>
            (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

        /// <summary>"" 는 줄 0개, 그 외에는 "\n" 으로 나눈 줄들.</summary>
        public static List<string> SplitLines(string? text)
        {
            var t = Normalize(text);
            if (t.Length == 0) return new List<string>();
            return new List<string>(t.Split('\n'));
        }

        public static string JoinLines(IEnumerable<string> lines) => string.Join("\n", lines);

        public static string TitleOf(string? text)
        {
            foreach (var line in SplitLines(text))
            {
                var t = line.Trim();
                if (t.Length > 0) return t.Length > 100 ? t.Substring(0, 100) : t;
            }
            return "(빈 메모)";
        }
    }

    public static class NotionIds
    {
        /// <summary>대시를 빼고 소문자로 만든 32자리 ID.</summary>
        public static string Normalize(string? id) => (id ?? "").Replace("-", "").Trim().ToLowerInvariant();

        public static bool Same(string? a, string? b) =>
            !string.IsNullOrEmpty(a) && Normalize(a) == Normalize(b);

        /// <summary>Notion 링크나 ID 문자열에서 32자리 ID를 꺼낸다. 못 찾으면 null.</summary>
        public static string? FromUrlOrId(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            var s = input.Trim();
            int q = s.IndexOfAny(new[] { '?', '#' });
            if (q >= 0) s = s.Substring(0, q);
            s = s.Replace("-", "");
            var m = System.Text.RegularExpressions.Regex.Matches(s, "[0-9a-fA-F]{32}");
            if (m.Count == 0) return null;
            return m[m.Count - 1].Value.ToLowerInvariant();
        }
    }
}

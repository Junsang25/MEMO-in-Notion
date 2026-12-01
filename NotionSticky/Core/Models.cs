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
        /// <summary>Notion에 있다고 알고 있는 서식 (TextStyles.Key).</summary>
        public string SyncedStyle { get; set; } = "";
        /// <summary>Notion 페이지의 last_edited_time (분 단위로 잘려서 온다).</summary>
        public string? LastEdited { get; set; }
        /// <summary>예전 버전의 data.json 을 옮길 때만 읽는다.</summary>
        public string? Title { get; set; }
    }

    public class Note
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string? PageId { get; set; }

        /// <summary>본문. 줄바꿈은 항상 "\n".</summary>
        public string Text { get; set; } = "";
        /// <summary>본문의 굵게·글씨 색·하이라이트.</summary>
        public List<StyleSpan> Styles { get; set; } = new();
        public string Color { get; set; } = NoteColors.Default;
        public string Folder { get; set; } = "";

        /// <summary>제목. Notion 페이지 제목과 같다. 비어 있을 수 있다.</summary>
        public string Title { get; set; } = "";
        /// <summary>예전 버전의 data.json 을 옮길 때만 읽는다.</summary>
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
        public bool DirtyTitle { get; set; }
        public bool PendingDelete { get; set; }
        public string? SyncError { get; set; }
        public RemoteState Remote { get; set; } = new();

        /// <summary>창 이름처럼 한 줄이 꼭 필요한 곳에 쓴다. 제목이 없으면 본문 첫 줄.</summary>
        [JsonIgnore] public string DisplayTitle => Title.Trim().Length > 0 ? Title.Trim() : NoteText.TitleOf(Text);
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
        /// <summary>메모 창의 글씨체 이름. 비어 있으면 기본 글씨체.</summary>
        public string NoteFont { get; set; } = "";
        /// <summary>메모 본문의 글씨 크기. 제목은 3 더 크다.</summary>
        public double NoteFontSize { get; set; } = 15;
    }

    public class AppData
    {
        public int Version { get; set; } = 3;
        public AppSettings Settings { get; set; } = new();
        public List<Note> Notes { get; set; } = new();
        /// <summary>지운 메모 보관함 (복구용, 최근 200개).</summary>
        public List<Note> Trash { get; set; } = new();
        /// <summary>폴더 이름 목록 (빈 폴더 포함).</summary>
        public List<string> Folders { get; set; } = new();
        /// <summary>앱에서 만들었고 아직 Notion에 보내지 않은 폴더.</summary>
        public List<string> NewFolders { get; set; } = new();
        /// <summary>Notion에서 지워야 하는 폴더 → 그 폴더의 메모가 옮겨 갈 폴더 ("" 는 폴더 없음).</summary>
        public Dictionary<string, string> RemovedFolders { get; set; } = new();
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

        public const string EmptyTitle = "(빈 메모)";

        public static string TitleOf(string? text)
        {
            foreach (var line in SplitLines(text))
            {
                var t = line.Trim();
                if (t.Length > 0) return t.Length > 100 ? t.Substring(0, 100) : t;
            }
            return EmptyTitle;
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

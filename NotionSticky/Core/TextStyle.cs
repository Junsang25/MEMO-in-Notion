using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace NotionSticky.Core
{
    /// <summary>글자 일부의 서식. 위치는 본문(줄바꿈 "\n") 기준.</summary>
    public class StyleSpan
    {
        public int Start { get; set; }
        public int Length { get; set; }
        public bool Bold { get; set; }
        /// <summary>Notion 색 이름. "default", "red", "yellow_background" 등. 글씨 색과 하이라이트 중 하나만 된다.</summary>
        public string Color { get; set; } = TextStyles.Default;
    }

    /// <summary>앱이 다루는 서식(굵게, 글씨 색, 하이라이트)을 계산한다.</summary>
    public static class TextStyles
    {
        public const string Default = "default";
        public const string BackgroundSuffix = "_background";
        public static readonly string[] ColorNames =
            { "gray", "brown", "orange", "yellow", "green", "blue", "purple", "pink", "red" };

        private static readonly (bool Bold, string Color) Plain = (false, Default);

        private static (bool Bold, string Color)[] Expand(IEnumerable<StyleSpan> spans, int length)
        {
            var chars = new (bool Bold, string Color)[length];
            Array.Fill(chars, Plain);
            foreach (var s in spans)
                for (int i = Math.Max(0, s.Start); i < Math.Min(length, s.Start + s.Length); i++)
                    chars[i] = (s.Bold, string.IsNullOrEmpty(s.Color) ? Default : s.Color);
            return chars;
        }

        /// <summary>글자마다의 서식을 구간 목록으로. 줄바꿈 글자와 서식 없는 구간은 넣지 않는다.</summary>
        public static List<StyleSpan> FromChars(string text, IReadOnlyList<(bool Bold, string Color)> chars)
        {
            var result = new List<StyleSpan>();
            StyleSpan? last = null;
            for (int i = 0; i < text.Length && i < chars.Count; i++)
            {
                var c = chars[i];
                if (text[i] == '\n' || c == Plain) { last = null; continue; }
                if (last != null && last.Bold == c.Bold && last.Color == c.Color) { last.Length++; continue; }
                result.Add(last = new StyleSpan { Start = i, Length = 1, Bold = c.Bold, Color = c.Color });
            }
            return result;
        }

        public static List<StyleSpan> Normalize(IEnumerable<StyleSpan> spans, string text) =>
            FromChars(text, Expand(spans, text.Length));

        /// <summary>두 서식이 같은지 비교하는 데 쓰는 글자열.</summary>
        public static string Key(IEnumerable<StyleSpan> spans, string text)
        {
            var sb = new StringBuilder();
            foreach (var s in Normalize(spans, text))
                sb.Append(s.Start).Append(',').Append(s.Length).Append(',').Append(s.Bold ? 'b' : '-')
                  .Append(',').Append(s.Color).Append(';');
            return sb.ToString();
        }

        /// <summary>[start, start+length) 부분의 서식을 그 부분의 시작을 0으로 해서.</summary>
        public static List<StyleSpan> Slice(IEnumerable<StyleSpan> spans, int start, int length)
        {
            var result = new List<StyleSpan>();
            foreach (var s in spans)
            {
                int from = Math.Max(s.Start, start), to = Math.Min(s.Start + s.Length, start + length);
                if (from < to)
                    result.Add(new StyleSpan { Start = from - start, Length = to - from, Bold = s.Bold, Color = s.Color });
            }
            return result;
        }

        /// <summary>Notion 블록에 들어 있는 서식.</summary>
        public static List<StyleSpan> OfBlock(RemoteBlock block)
        {
            var result = new List<StyleSpan>();
            if (block.Data == null || JsonNode.Parse(block.Data)?["rich_text"] is not JsonArray rich) return result;
            int pos = 0;
            foreach (var seg in rich)
            {
                if (seg == null) continue;
                int length = RichTextMerge.TextOf(seg).Length;
                var bold = seg["annotations"]?["bold"]?.GetValue<bool>() ?? false;
                var color = seg["annotations"]?["color"]?.GetValue<string>() ?? Default;
                if (bold || color != Default)
                    result.Add(new StyleSpan { Start = pos, Length = length, Bold = bold, Color = color });
                pos += length;
            }
            return Normalize(result, block.Text);
        }

        /// <summary>블록들을 줄바꿈으로 이은 본문 전체의 서식.</summary>
        public static List<StyleSpan> FromBlocks(IEnumerable<RemoteBlock> blocks)
        {
            var result = new List<StyleSpan>();
            int offset = 0;
            foreach (var b in blocks)
            {
                foreach (var s in OfBlock(b)) { s.Start += offset; result.Add(s); }
                offset += b.Text.Length + 1;
            }
            return result;
        }

        /// <summary>본문이 블록들과 조금 다를 때: 글자가 같은 줄끼리 서식을 가져온다.</summary>
        public static List<StyleSpan> Align(string text, IReadOnlyList<RemoteBlock> blocks)
        {
            var result = new List<StyleSpan>();
            int offset = 0, next = 0;
            var lines = NoteText.SplitLines(text);
            for (int i = 0; i < lines.Count;)
            {
                int used = 1;
                for (int k = next; k < blocks.Count; k++)
                {
                    var count = Math.Max(1, NoteText.SplitLines(blocks[k].Text).Count);
                    if (i + count > lines.Count || NoteText.JoinLines(lines.GetRange(i, count)) != blocks[k].Text) continue;
                    foreach (var s in OfBlock(blocks[k])) { s.Start += offset; result.Add(s); }
                    used = count;
                    next = k + 1;
                    break;
                }
                for (int k = 0; k < used; k++) offset += lines[i + k].Length + 1;
                i += used;
            }
            return result;
        }
    }
}

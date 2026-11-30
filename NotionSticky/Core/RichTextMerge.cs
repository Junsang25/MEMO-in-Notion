using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace NotionSticky.Core
{
    /// <summary>글자를 고쳐도 Notion의 서식(굵게, 링크, 색 등)이 남도록 rich_text를 만든다.</summary>
    public static class RichTextMerge
    {
        private static JsonObject? DataOf(RemoteBlock block) =>
            block.Data == null ? null : JsonNode.Parse(block.Data) as JsonObject;

        /// <summary>기존 블록의 글자를 newText 로 바꾼 rich_text. 앞뒤로 안 바뀐 글자는 서식을 그대로 둔다.</summary>
        public static JsonArray Merge(RemoteBlock old, string newText)
        {
            if (DataOf(old)?["rich_text"] is not JsonArray source || NotionClient.PlainText(source) != old.Text)
                return NotionClient.RichText(newText);

            var a = old.Text;
            int pre = 0;
            while (pre < a.Length && pre < newText.Length && a[pre] == newText[pre]) pre++;
            if (pre > 0 && char.IsHighSurrogate(a[pre - 1])) pre--;
            int suf = 0;
            while (suf < a.Length - pre && suf < newText.Length - pre &&
                   a[a.Length - 1 - suf] == newText[newText.Length - 1 - suf]) suf++;
            if (suf > 0 && char.IsLowSurrogate(a[a.Length - suf])) suf--;

            var result = new JsonArray();
            Copy(source, 0, pre, result);
            var middle = newText.Substring(pre, newText.Length - pre - suf);
            if (middle.Length > 0)
            {
                // 새로 쓴 글자는 바로 앞 글자의 서식을 따른다.
                var style = pre > 0 || suf > 0 ? SegmentAt(source, pre > 0 ? pre - 1 : 0) : null;
                foreach (var part in NotionClient.RichText(middle))
                {
                    var item = (JsonObject)part!.DeepClone();
                    if (style?["annotations"] is JsonNode an) item["annotations"] = an.DeepClone();
                    result.Add((JsonNode)item);
                }
            }
            Copy(source, a.Length - suf, a.Length, result);
            return result.Count > 100 ? NotionClient.RichText(newText) : result;
        }

        /// <summary>기존 블록과 같은 종류·서식의 새 블록 (줄을 다른 위치로 옮겨 만들 때).</summary>
        public static JsonObject CloneBlock(RemoteBlock source)
        {
            var data = DataOf(source);
            if (data == null) return NotionClient.Paragraph(source.Text);
            foreach (var key in data.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList()) data.Remove(key);
            data.Remove("children");
            if (data["icon"] is JsonNode icon && icon["type"]?.GetValue<string>() != "emoji") data.Remove("icon");
            data["rich_text"] = Merge(source, source.Text);
            return new JsonObject { ["object"] = "block", ["type"] = source.Type, [source.Type] = data };
        }

        private static string TextOf(JsonNode seg) =>
            seg["plain_text"]?.GetValue<string>() ?? seg["text"]?["content"]?.GetValue<string>() ?? "";

        private static JsonNode? SegmentAt(JsonArray source, int index)
        {
            int pos = 0;
            foreach (var seg in source)
            {
                if (seg == null) continue;
                pos += TextOf(seg).Length;
                if (index < pos) return seg;
            }
            return null;
        }

        /// <summary>source 의 [from, to) 글자를 서식과 함께 result 에 넣는다.</summary>
        private static void Copy(JsonArray source, int from, int to, JsonArray result)
        {
            int pos = 0;
            foreach (var seg in source)
            {
                if (seg == null) continue;
                var text = TextOf(seg);
                int start = pos, end = pos + text.Length;
                pos = end;
                int s = Math.Max(start, from), e = Math.Min(end, to);
                if (s >= e) continue;

                var type = seg["type"]?.GetValue<string>() ?? "text";
                bool whole = s == start && e == end;
                var kind = seg["mention"]?["type"]?.GetValue<string>();
                bool keepAsIs = whole && (type == "equation" ||
                    (type == "mention" && (kind == "user" || kind == "date" || kind == "page" || kind == "database")));

                var item = new JsonObject();
                if (keepAsIs)
                {
                    item["type"] = type;
                    item[type] = seg[type]!.DeepClone();
                }
                else
                {
                    var content = new JsonObject { ["content"] = text.Substring(s - start, e - s) };
                    var link = seg["text"]?["link"]?["url"]?.GetValue<string>() ?? seg["href"]?.GetValue<string>();
                    if (link != null) content["link"] = new JsonObject { ["url"] = link };
                    item["type"] = "text";
                    item["text"] = content;
                }
                if (seg["annotations"] is JsonNode an) item["annotations"] = an.DeepClone();
                result.Add((JsonNode)item);
            }
        }
    }
}

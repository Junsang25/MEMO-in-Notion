using System;
using System.Collections.Generic;
using System.Windows.Media;
using NotionSticky.Core;

namespace NotionSticky
{
    /// <summary>메모 색상별 화면 색 (본문, 위쪽 막대, 글자).</summary>
    public static class NotePalette
    {
        private static readonly string[] BodyHex = { "#FFF8DB", "#EAF7E7", "#FDEBF3", "#F3ECFB", "#E8F3FD", "#F5F5F4", "#333333" };
        private static readonly string[] HeaderHex = { "#FDEEAA", "#D2EDCC", "#F8D3E4", "#E3D5F5", "#CFE5F9", "#E6E5E3", "#2A2A2A" };

        private static int Index(string color)
        {
            int i = Array.IndexOf(NoteColors.Names, color);
            return i < 0 ? 0 : i;
        }

        private static SolidColorBrush Brush(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        public static bool IsDark(string color) => color == "차콜";

        // ---------- 글씨 색과 하이라이트 (순서는 TextStyles.ColorNames) ----------

        public static readonly string[] ColorLabels = { "회색", "갈색", "주황", "노랑", "초록", "파랑", "보라", "분홍", "빨강" };

        // 색 값은 서로 겹치지 않아야 한다 (화면의 색에서 이름을 되찾는다).
        private static readonly string[] TextHex = { "#787774", "#9F6B53", "#D9730D", "#C29343", "#448361", "#337EA9", "#9065B0", "#C14C8A", "#D44C47" };
        private static readonly string[] DarkTextHex = { "#A5A5A5", "#C08B6F", "#E8914A", "#E0B34F", "#6BBF8E", "#6AAEDB", "#B794D6", "#E084B5", "#EE7B76" };
        private static readonly string[] HighlightHex = { "#E3E2E0", "#EEDFD6", "#FAD9B8", "#FBEC8C", "#CBEBD3", "#C5E2F5", "#E3D3F0", "#F7D0E4", "#FBCFCB" };
        private static readonly string[] DarkHighlightHex = { "#55544F", "#604B3E", "#7A4E26", "#75662A", "#2F5C43", "#2C5470", "#523F66", "#6B3A56", "#6E3835" };

        private static Dictionary<Color, string> Reverse(string[] light, string[] dark, string suffix)
        {
            var map = new Dictionary<Color, string>();
            for (int i = 0; i < light.Length; i++)
            {
                map[(Color)ColorConverter.ConvertFromString(light[i])] = TextStyles.ColorNames[i] + suffix;
                map[(Color)ColorConverter.ConvertFromString(dark[i])] = TextStyles.ColorNames[i] + suffix;
            }
            return map;
        }

        private static readonly Dictionary<Color, string> TextNames = Reverse(TextHex, DarkTextHex, "");
        private static readonly Dictionary<Color, string> HighlightNames =
            Reverse(HighlightHex, DarkHighlightHex, TextStyles.BackgroundSuffix);

        /// <summary>글씨 색 이름의 붓. 글씨 색이 아니면 null.</summary>
        public static SolidColorBrush? TextBrush(string name, bool dark)
        {
            int i = Array.IndexOf(TextStyles.ColorNames, name);
            return i < 0 ? null : Brush((dark ? DarkTextHex : TextHex)[i]);
        }

        /// <summary>하이라이트 이름의 붓. 하이라이트가 아니면 null.</summary>
        public static SolidColorBrush? HighlightBrush(string name, bool dark)
        {
            if (!name.EndsWith(TextStyles.BackgroundSuffix)) return null;
            int i = Array.IndexOf(TextStyles.ColorNames, name[..^TextStyles.BackgroundSuffix.Length]);
            return i < 0 ? null : Brush((dark ? DarkHighlightHex : HighlightHex)[i]);
        }

        public static string? TextColorName(Brush? brush) =>
            brush is SolidColorBrush b && TextNames.TryGetValue(b.Color, out var name) ? name : null;

        public static string? HighlightName(Brush? brush) =>
            brush is SolidColorBrush b && HighlightNames.TryGetValue(b.Color, out var name) ? name : null;

        public static SolidColorBrush Body(string color) => Brush(BodyHex[Index(color)]);
        public static SolidColorBrush Header(string color) => Brush(HeaderHex[Index(color)]);
        public static SolidColorBrush Fore(string color) => Brush(color == "차콜" ? "#F2F2F2" : "#202020");
    }
}

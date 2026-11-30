using System;
using System.Windows.Media;
using NotionSticky.Core;

namespace NotionSticky
{
    /// <summary>메모 색상별 화면 색 (본문, 위쪽 막대, 글자).</summary>
    public static class NotePalette
    {
        private static readonly string[] BodyHex = { "#FFF7D1", "#E4F9E0", "#FFE4F1", "#F2E6FF", "#E2F1FF", "#F3F2F1", "#3B3B3B" };
        private static readonly string[] HeaderHex = { "#FFEB99", "#C9F0C1", "#FFC9E2", "#E3CCFF", "#C7E3FF", "#DEDCDA", "#2A2A2A" };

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

        public static SolidColorBrush Body(string color) => Brush(BodyHex[Index(color)]);
        public static SolidColorBrush Header(string color) => Brush(HeaderHex[Index(color)]);
        public static SolidColorBrush Fore(string color) => Brush(color == "차콜" ? "#F2F2F2" : "#202020");
    }
}

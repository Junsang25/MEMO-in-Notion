using System;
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

        public static SolidColorBrush Body(string color) => Brush(BodyHex[Index(color)]);
        public static SolidColorBrush Header(string color) => Brush(HeaderHex[Index(color)]);
        public static SolidColorBrush Fore(string color) => Brush(color == "차콜" ? "#F2F2F2" : "#202020");
    }
}

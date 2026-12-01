using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace NotionSticky
{
    internal static class WindowStyling
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>Windows 11에서 창 모서리를 둥글게 한다. 이 기능이 없는 Windows에서는 아무 일도 없다.</summary>
        public static void RoundCorners(Window window)
        {
            window.SourceInitialized += (s, e) =>
            {
                int round = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 33, ref round, sizeof(int));
            };
        }
    }
}

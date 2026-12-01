using System.Drawing;
using System.Windows.Forms;

namespace NotionSticky
{
    /// <summary>트레이 메뉴를 흰 바탕의 평평한 모양으로.</summary>
    internal sealed class TrayColors : ProfessionalColorTable
    {
        private static readonly Color Hover = Color.FromArgb(242, 242, 242);
        private static readonly Color Line = Color.FromArgb(221, 221, 221);

        public override Color ToolStripDropDownBackground => Color.White;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Color.White;
    }
}

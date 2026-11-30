using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NotionSticky
{
    /// <summary>글자 하나를 묻는 작은 창 (폴더 이름 등). 목록에서 고르거나 직접 입력할 수 있다.</summary>
    public static class InputDialog
    {
        public static string? Ask(Window? owner, string title, string prompt, string initial, IEnumerable<string> choices)
        {
            var win = new Window
            {
                Title = title,
                Width = 340,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                ShowInTaskbar = false,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI, Malgun Gothic"),
            };
            if (owner != null) { win.Owner = owner; win.Topmost = owner.Topmost; }

            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });

            var box = new ComboBox { IsEditable = true, Text = initial, Padding = new Thickness(4) };
            foreach (var c in choices) box.Items.Add(c);
            box.Text = initial;
            panel.Children.Add(box);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var ok = new Button { Content = "확인", IsDefault = true, MinWidth = 70 };
            var cancel = new Button { Content = "취소", IsCancel = true, MinWidth = 70, Margin = new Thickness(6, 0, 0, 0) };
            ok.Click += (s, e) => win.DialogResult = true;
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);

            win.Content = panel;
            win.Loaded += (s, e) => { box.Focus(); Keyboard.Focus(box); };

            return win.ShowDialog() == true ? box.Text : null;
        }
    }
}

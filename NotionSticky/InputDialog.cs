using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NotionSticky
{
    /// <summary>글자 하나를 묻는 작은 창 (폴더 이름 등).</summary>
    public static class InputDialog
    {
        public static string? Ask(Window? owner, string title, string prompt, string initial)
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
                FontSize = 13,
                Background = System.Windows.Media.Brushes.White,
            };
            if (owner != null) { win.Owner = owner; win.Topmost = owner.Topmost; }

            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });

            var box = new TextBox { Text = initial, MaxLength = 100 };
            panel.Children.Add(box);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var ok = new Button { Content = "확인", IsDefault = true, MinWidth = 70, Style = (Style)Application.Current.FindResource("Primary") };
            var cancel = new Button { Content = "취소", IsCancel = true, MinWidth = 70, Margin = new Thickness(6, 0, 0, 0) };
            ok.Click += (s, e) => win.DialogResult = true;
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);

            win.Content = panel;
            win.Loaded += (s, e) => { box.Focus(); Keyboard.Focus(box); box.SelectAll(); };

            return win.ShowDialog() == true ? box.Text : null;
        }
    }
}

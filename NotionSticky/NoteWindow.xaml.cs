using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NotionSticky.Core;

namespace NotionSticky
{
    public partial class NoteWindow : Window
    {
        public Note Note { get; }
        private bool _suppress;
        private bool _silentClose;
        private bool _ready;

        private static App A => App.Instance;

        public NoteWindow(Note note)
        {
            InitializeComponent();
            WindowStyling.RoundCorners(this);
            Note = note;

            Width = Math.Max(MinWidth, note.Width);
            Height = Math.Max(MinHeight, note.Height);
            if (note.Left is double l && note.Top is double t && IsOnScreen(l, t))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = l;
                Top = t;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            Topmost = note.Pinned;
            PinButton.IsChecked = note.Pinned;
            ApplyFromModel();
            ApplyFont();

            Loaded += (s, e) =>
            {
                _ready = true;
                SaveBounds();
                Body.Focus();
                Body.CaretIndex = Body.Text.Length;
            };
            LocationChanged += (s, e) => SaveBounds();
            SizeChanged += (s, e) => SaveBounds();
            StateChanged += (s, e) =>
            {
                // 제목 막대를 두 번 눌러도 최대화되지 않게 한다 (Sticky Notes와 같게).
                if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
            };
            PreviewKeyDown += OnPreviewKeyDown;
        }

        private static bool IsOnScreen(double left, double top) =>
            left >= SystemParameters.VirtualScreenLeft - 50 &&
            top >= SystemParameters.VirtualScreenTop - 10 &&
            left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 60 &&
            top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40;

        /// <summary>Note 의 내용을 화면에 다시 그린다 (Notion에서 바뀌었을 때).</summary>
        public void ApplyFromModel()
        {
            if (TitleBox.Text != Note.Title)
            {
                _suppress = true;
                int titleCaret = TitleBox.CaretIndex;
                TitleBox.Text = Note.Title;
                TitleBox.CaretIndex = Math.Min(titleCaret, Note.Title.Length);
                _suppress = false;
            }
            UpdateTitleHint();

            var text = Note.Text.Replace("\n", "\r\n");
            if (Body.Text != text)
            {
                _suppress = true;
                int caret = Body.CaretIndex;
                Body.Text = text;
                Body.CaretIndex = Math.Min(caret, text.Length);
                _suppress = false;
            }
            ApplyColor();
            FolderLabel.Text = Note.Folder.Length > 0 ? Note.Folder : "폴더 없음";
            Title = Note.DisplayTitle;
        }

        /// <summary>설정에서 고른 글씨체와 크기를 제목과 본문에 쓴다.</summary>
        public void ApplyFont()
        {
            var s = A.Store.Data.Settings;
            // 고른 글씨체에 한글이 없으면 맑은 고딕으로 보인다.
            var family = s.NoteFont.Length == 0
                ? (FontFamily)FindResource("UiFont")
                : new FontFamily(s.NoteFont + ", Malgun Gothic");
            var size = Math.Clamp(s.NoteFontSize, 8, 48);
            Body.FontFamily = TitleBox.FontFamily = TitleHint.FontFamily = family;
            Body.FontSize = size;
            TitleBox.FontSize = TitleHint.FontSize = size + 3;
        }

        private void ApplyColor()
        {
            var fore = NotePalette.Fore(Note.Color);
            Background = NotePalette.Body(Note.Color);
            Header.Background = NotePalette.Header(Note.Color);
            Body.Foreground = fore;
            Body.CaretBrush = fore;
            NewButton.Foreground = fore;
            CloseButton.Foreground = fore;
            MenuButton.Foreground = fore;
            PinButton.Foreground = fore;
            FolderButton.Foreground = fore;
            TitleBox.Foreground = fore;
            TitleBox.CaretBrush = fore;
            TitleHint.Foreground = fore;
            Divider.Background = fore;
            Divider.Opacity = 0.15;
        }

        private void Body_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppress) return;
            Note.Text = NoteText.Normalize(Body.Text);
            Title = Note.DisplayTitle;
            A.OnNoteEdited(Note);
        }

        private void UpdateTitleHint() =>
            TitleHint.Visibility = TitleBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        private void Title_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateTitleHint();
            if (_suppress) return;
            Note.Title = TitleBox.Text;
            Title = Note.DisplayTitle;
            A.OnNoteTitleEdited(Note);
        }

        private void Title_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter && e.Key != Key.Down) return;
            Body.Focus();
            Body.CaretIndex = 0;
            e.Handled = true;
        }

        private void FolderButton_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu();
            AddFolderItems(menu.Items);
            menu.PlacementTarget = FolderButton;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void AddFolderItems(ItemCollection items)
        {
            var names = A.Folders();
            names.Insert(0, "");
            foreach (var name in names)
            {
                // TextBlock 을 쓰면 이름의 "_" 가 단축키 표시로 사라지지 않는다.
                var item = new MenuItem
                {
                    Header = new TextBlock { Text = name.Length > 0 ? name : "폴더 없음" },
                    IsCheckable = true,
                    IsChecked = Note.Folder == name,
                };
                var captured = name;
                item.Click += (s, a) => A.SetFolder(Note, captured);
                items.Add(item);
            }
            items.Add(new Separator());
            var add = new MenuItem { Header = "새 폴더…" };
            add.Click += (s, a) =>
            {
                var created = A.AskNewFolder(this);
                if (created != null) A.SetFolder(Note, created);
            };
            items.Add(add);
        }

        private void SaveBounds()
        {
            if (!_ready || WindowState != WindowState.Normal) return;
            Note.Left = Left;
            Note.Top = Top;
            Note.Width = ActualWidth;
            Note.Height = ActualHeight;
            A.SaveSoon();
        }

        private void NewButton_Click(object sender, RoutedEventArgs e) => A.NewNote(Note);

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

        private void PinButton_Click(object sender, RoutedEventArgs e)
        {
            Note.Pinned = PinButton.IsChecked == true;
            Topmost = Note.Pinned;
            A.SaveSoon();
        }

        private void MenuButton_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu();

            var colorRow = new MenuItem { Header = "색상", StaysOpenOnClick = true, IsEnabled = true };
            foreach (var name in NoteColors.Names)
            {
                var swatch = new Rectangle
                {
                    Width = 14, Height = 14, RadiusX = 4, RadiusY = 4,
                    Fill = NotePalette.Header(name),
                    Stroke = Brushes.Gray, StrokeThickness = 0.5,
                };
                var item = new MenuItem
                {
                    Header = name,
                    Icon = swatch,
                    Tag = "swatch",
                    IsCheckable = true,
                    IsChecked = Note.Color == name,
                };
                var captured = name;
                item.Click += (s, a) => SetColor(captured);
                colorRow.Items.Add(item);
            }
            menu.Items.Add(colorRow);

            var folder = new MenuItem { Header = "폴더" };
            AddFolderItems(folder.Items);
            menu.Items.Add(folder);

            menu.Items.Add(new Separator());

            var list = new MenuItem { Header = "메모 목록" };
            list.Click += (s, a) => A.ShowList();
            menu.Items.Add(list);

            var open = new MenuItem { Header = "Notion에서 열기", IsEnabled = Note.PageId != null };
            open.Click += (s, a) => OpenInNotion(Note);
            menu.Items.Add(open);

            menu.Items.Add(new Separator());

            var del = new MenuItem { Header = "메모 삭제 (Ctrl+D)" };
            del.Click += (s, a) => ConfirmDelete();
            menu.Items.Add(del);

            menu.PlacementTarget = MenuButton;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void SetColor(string name)
        {
            if (Note.Color == name) return;
            Note.Color = name;
            ApplyColor();
            A.OnNoteMetaEdited(Note);
        }

        public static void OpenInNotion(Note note)
        {
            if (note.PageId == null) return;
            try
            {
                Process.Start(new ProcessStartInfo("https://www.notion.so/" + NotionIds.Normalize(note.PageId)) { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Notion 열기 실패"); }
        }

        private void ConfirmDelete()
        {
            if (ConfirmDelete(this, Note)) A.DeleteNote(Note);
        }

        public static bool ConfirmDelete(Window owner, Note note)
        {
            var msg = note.PageId != null
                ? "이 메모를 지울까요?\nNotion 페이지도 휴지통으로 이동합니다 (Notion 휴지통에서 복구할 수 있음)."
                : "이 메모를 지울까요?";
            return MessageBox.Show(owner, msg, "메모 삭제", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            if (e.Key == Key.N) { A.NewNote(Note); e.Handled = true; }
            else if (e.Key == Key.D) { ConfirmDelete(); e.Handled = true; }
            else if (e.Key == Key.W) { Close(); e.Handled = true; }
        }

        /// <summary>앱이 닫는 경우 (Notion에서 지워짐, 앱에서 삭제). 사용자가 닫은 것으로 치지 않는다.</summary>
        public void CloseSilently()
        {
            _silentClose = true;
            Close();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (!_silentClose && !e.Cancel && !A.IsQuitting) A.OnNoteClosedByUser(Note);
        }
    }
}

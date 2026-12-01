using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NotionSticky.Core;

namespace NotionSticky
{
    public partial class ListWindow : Window
    {
        /// <summary>왼쪽 목록의 한 줄. Folder 가 null 이면 전체, "" 이면 폴더 없음.</summary>
        public class FolderItem
        {
            public string? Folder { get; init; }
            public string Label { get; init; } = "";
            /// <summary>아이콘 글꼴의 글자: 전체는 목록, 나머지는 폴더.</summary>
            public string Glyph => Folder == null ? "\uE8FD" : "\uE8B7";
            public int Count { get; init; }
        }

        public class NoteItem
        {
            public Note Note { get; init; } = null!;
            public Brush Body { get; init; } = Brushes.White;
            public Brush Header { get; init; } = Brushes.White;
            public Brush Fore { get; init; } = Brushes.Black;
            public string Heading { get; init; } = "";
            public string Preview { get; init; } = "";
            public Visibility HeadingVisibility => Heading.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            public Visibility PreviewVisibility => Preview.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            public string Info { get; init; } = "";
            public string When { get; init; } = "";
        }

        private bool _refreshing;
        private Point _dragStart;
        private NoteItem? _dragItem;
        private static App A => App.Instance;

        public ListWindow()
        {
            InitializeComponent();
            A.NotesChanged += Refresh;
            Closed += (s, e) => A.NotesChanged -= Refresh;
            SetStatus(A.Sync.Status);
            Refresh();
        }

        public void SetStatus(string s) => StatusText.Text = s;

        private void Refresh()
        {
            _refreshing = true;
            try
            {
                // 폴더 목록
                var folder = SelectedFolder;
                var notes = A.Store.Data.Notes.Where(n => !n.PendingDelete).ToList();
                var folders = new List<FolderItem>
                {
                    new() { Folder = null, Label = "전체", Count = notes.Count },
                    new() { Folder = "", Label = "폴더 없음", Count = notes.Count(n => n.Folder.Length == 0) },
                };
                folders.AddRange(A.Folders().Select(f =>
                    new FolderItem { Folder = f, Label = f, Count = notes.Count(n => n.Folder == f) }));
                FolderList.ItemsSource = folders;
                var current = folders.FirstOrDefault(f => f.Folder == folder) ?? folders[0];
                FolderList.SelectedItem = current;
                folder = current.Folder;

                // 메모 목록
                var selectedId = (NotesList.SelectedItem as NoteItem)?.Note.Id;
                var q = SearchBox.Text.Trim();
                SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

                var items = notes
                    .Where(n => folder == null || n.Folder == folder)
                    .Where(n => q.Length == 0 || n.Text.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                              || n.Folder.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                              || n.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase))
                    .OrderByDescending(n => n.UpdatedAt)
                    .Select(ToItem)
                    .ToList();
                NotesList.ItemsSource = items;
                if (selectedId != null) NotesList.SelectedItem = items.FirstOrDefault(i => i.Note.Id == selectedId);
            }
            finally { _refreshing = false; }
        }

        private static NoteItem ToItem(Note n)
        {
            var heading = n.Title.Trim();
            var preview = n.Text.Trim();
            if (heading.Length == 0 && preview.Length == 0) preview = NoteText.EmptyTitle;
            if (preview.Length > 300) preview = preview.Substring(0, 300);
            var info = new List<string>();
            if (n.Folder.Length > 0) info.Add(n.Folder);
            if (n.SyncError != null) info.Add("동기화 실패");
            else if (n.PageId == null || n.DirtyContent || n.DirtyMeta || n.DirtyTitle) info.Add("보내는 중");
            if (!n.IsOpen) info.Add("닫힘");
            var local = n.UpdatedAt.ToLocalTime();
            var when = local.Date == DateTime.Today ? local.ToString("HH:mm") : local.ToString("M월 d일");
            return new NoteItem
            {
                Note = n,
                Body = NotePalette.Body(n.Color),
                Header = NotePalette.Header(n.Color),
                Fore = NotePalette.Fore(n.Color),
                Heading = heading,
                Preview = preview,
                Info = string.Join(" · ", info),
                When = when,
            };
        }

        private Note? Selected => (NotesList.SelectedItem as NoteItem)?.Note;

        private void Filter_Changed(object sender, RoutedEventArgs e)
        {
            if (_refreshing) return;
            Refresh();
        }

        private void New_Click(object sender, RoutedEventArgs e)
        {
            var folder = SelectedFolder;
            var note = A.NewNote(null);
            if (!string.IsNullOrEmpty(folder)) A.SetFolder(note, folder);
        }

        // ---------- 폴더 ----------

        private string? SelectedFolder => (FolderList.SelectedItem as FolderItem)?.Folder;

        private void SelectFolder(string folder)
        {
            FolderList.SelectedItem = FolderList.Items.OfType<FolderItem>().FirstOrDefault(f => f.Folder == folder);
        }

        private void NewFolder_Click(object sender, RoutedEventArgs e)
        {
            var created = A.AskNewFolder(this);
            if (created == null) return;
            Refresh();
            SelectFolder(created);
        }

        private void Folder_MenuOpening(object sender, ContextMenuEventArgs e)
        {
            // "전체"와 "폴더 없음"은 바꾸거나 지울 수 없다.
            if (string.IsNullOrEmpty(SelectedFolder)) e.Handled = true;
        }

        private void RenameFolder_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedFolder is not { Length: > 0 } folder) return;
            var renamed = A.AskRenameFolder(this, folder);
            if (renamed == null) return;
            Refresh();
            SelectFolder(renamed);
        }

        private void DeleteFolder_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedFolder is { Length: > 0 } folder && A.AskDeleteFolder(this, folder)) Refresh();
        }

        // ---------- 메모를 폴더로 끌어다 놓기 ----------

        private NoteItem? NoteAt(object source) =>
            source is DependencyObject d &&
            ItemsControl.ContainerFromElement(NotesList, d) is ListBoxItem item ? item.DataContext as NoteItem : null;

        private void Notes_MouseDown(object sender, MouseButtonEventArgs e)
        {
            _dragStart = e.GetPosition(null);
            _dragItem = NoteAt(e.OriginalSource);
        }

        private void Notes_MouseMove(object sender, MouseEventArgs e)
        {
            if (_dragItem == null || e.LeftButton != MouseButtonState.Pressed) return;
            var moved = e.GetPosition(null) - _dragStart;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var id = _dragItem.Note.Id;
            _dragItem = null;
            DragDrop.DoDragDrop(NotesList, new DataObject("NotionStickyNote", id), DragDropEffects.Move);
        }

        private FolderItem? FolderAt(object source) =>
            source is DependencyObject d &&
            ItemsControl.ContainerFromElement(FolderList, d) is ListBoxItem item ? item.DataContext as FolderItem : null;

        private void Folder_DragOver(object sender, DragEventArgs e)
        {
            bool ok = e.Data.GetDataPresent("NotionStickyNote") && FolderAt(e.OriginalSource)?.Folder != null;
            e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        }

        private void Folder_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (e.Data.GetData("NotionStickyNote") is not string id) return;
            var folder = FolderAt(e.OriginalSource)?.Folder;
            var note = A.Store.Find(id);
            if (folder == null || note == null) return;
            A.SetFolder(note, folder);
            Refresh();
        }

        private void NoteMenu_Opened(object sender, RoutedEventArgs e)
        {
            MoveMenu.Items.Clear();
            if (Selected is not Note note) return;
            var names = A.Folders();
            names.Insert(0, "");
            foreach (var name in names)
            {
                var item = new MenuItem
                {
                    Header = new TextBlock { Text = name.Length > 0 ? name : "폴더 없음" },
                    IsCheckable = true,
                    IsChecked = note.Folder == name,
                };
                var captured = name;
                item.Click += (s, a) => { A.SetFolder(note, captured); Refresh(); };
                MoveMenu.Items.Add(item);
            }
        }

        private void Settings_Click(object sender, RoutedEventArgs e) => A.ShowSettings();

        private void Sync_Click(object sender, RoutedEventArgs e) => A.SyncNow();

        private void NotesList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (Selected is Note n) A.ShowNote(n);
        }

        private void NotesList_KeyDown(object sender, KeyEventArgs e)
        {
            if (Selected is not Note n) return;
            if (e.Key == Key.Enter) { A.ShowNote(n); e.Handled = true; }
            else if (e.Key == Key.Delete) { if (NoteWindow.ConfirmDelete(this, n)) A.DeleteNote(n); e.Handled = true; }
        }

        private void Open_Click(object sender, RoutedEventArgs e)
        {
            if (Selected is Note n) A.ShowNote(n);
        }

        private void OpenNotion_Click(object sender, RoutedEventArgs e)
        {
            if (Selected is Note n) NoteWindow.OpenInNotion(n);
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (Selected is Note n && NoteWindow.ConfirmDelete(this, n)) A.DeleteNote(n);
        }
    }
}

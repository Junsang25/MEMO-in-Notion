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
        private const string AllFolders = "모든 폴더";
        private const string NoFolder = "폴더 없음";

        public class NoteItem
        {
            public Note Note { get; init; } = null!;
            public Brush Body { get; init; } = Brushes.White;
            public Brush Header { get; init; } = Brushes.White;
            public Brush Fore { get; init; } = Brushes.Black;
            public string Preview { get; init; } = "";
            public string Info { get; init; } = "";
            public string When { get; init; } = "";
        }

        private bool _refreshing;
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
                var selectedFolder = FolderBox.SelectedItem as string ?? AllFolders;
                var folders = new List<string> { AllFolders, NoFolder };
                folders.AddRange(A.Folders());
                FolderBox.ItemsSource = folders;
                FolderBox.SelectedItem = folders.Contains(selectedFolder) ? selectedFolder : AllFolders;

                // 메모 목록
                var selectedId = (NotesList.SelectedItem as NoteItem)?.Note.Id;
                var q = SearchBox.Text.Trim();
                SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                var folder = FolderBox.SelectedItem as string ?? AllFolders;

                var items = A.Store.Data.Notes
                    .Where(n => !n.PendingDelete)
                    .Where(n => folder == AllFolders || (folder == NoFolder ? n.Folder.Length == 0 : n.Folder == folder))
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
            var preview = n.Text.Trim().Length == 0 ? "(빈 메모)" : n.Text.Trim();
            if (n.FixedTitle != null)
                preview = n.Text.Trim().Length == 0 ? n.FixedTitle : n.FixedTitle + "\n" + n.Text.Trim();
            if (preview.Length > 300) preview = preview.Substring(0, 300);
            var info = new List<string>();
            if (n.Folder.Length > 0) info.Add("📁 " + n.Folder);
            if (n.SyncError != null) info.Add("⚠ 동기화 실패");
            else if (n.PageId == null || n.DirtyContent || n.DirtyMeta) info.Add("보내는 중");
            if (!n.IsOpen) info.Add("닫힘");
            var local = n.UpdatedAt.ToLocalTime();
            var when = local.Date == DateTime.Today ? local.ToString("HH:mm") : local.ToString("M월 d일");
            return new NoteItem
            {
                Note = n,
                Body = NotePalette.Body(n.Color),
                Header = NotePalette.Header(n.Color),
                Fore = NotePalette.Fore(n.Color),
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
            var folder = FolderBox.SelectedItem as string;
            var note = A.NewNote(null);
            if (folder != null && folder != AllFolders && folder != NoFolder)
            {
                note.Folder = folder;
                A.OnNoteMetaEdited(note);
                foreach (var w in A.OpenWindows) if (w.Note == note) w.ApplyFromModel();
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

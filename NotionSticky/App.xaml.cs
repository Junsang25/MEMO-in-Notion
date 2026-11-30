using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using NotionSticky.Core;

namespace NotionSticky
{
    public partial class App : Application
    {
        public static App Instance => (App)Application.Current;

        public NoteStore Store { get; private set; } = null!;
        public SyncEngine Sync { get; private set; } = null!;

        /// <summary>메모 내용이나 목록이 바뀌어 저장한 뒤 알림 (목록 창 새로고침용).</summary>
        public event Action? NotesChanged;

        private readonly Dictionary<string, NoteWindow> _windows = new();
        private ListWindow? _list;
        private SettingsWindow? _settings;
        private System.Windows.Forms.NotifyIcon? _tray;
        private DispatcherTimer _tick = null!;
        private DispatcherTimer _saveTimer = null!;
        private SingleInstance? _instance;
        private NotionClient? _client;
        private bool _quitting;
        private string? _restartPath;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            _instance = new SingleInstance();
            if (!_instance.TryOwn(TimeSpan.Zero))
            {
                // 이미 켜져 있으면 그 앱의 창을 띄우고 끝낸다.
                if (_instance.AskRunningAppToShow(TimeSpan.FromSeconds(2))) { Shutdown(); return; }
                // 대답이 없으면 종료 중일 수 있다. 끝날 때까지 기다렸다가 이어서 켠다.
                if (!_instance.TryOwn(TimeSpan.FromSeconds(15)))
                {
                    MessageBox.Show("먼저 켜진 Notion Sticky가 응답하지 않습니다.\n작업 관리자에서 NotionSticky를 끝낸 뒤 다시 실행하세요.", "Notion Sticky");
                    Shutdown();
                    return;
                }
            }

            DispatcherUnhandledException += (s, a) =>
            {
                MessageBox.Show(a.Exception.Message, "Notion Sticky 오류");
                a.Handled = true;
            };

            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NotionSticky");
            if (Environment.ProcessPath is string exe) Updater.CleanUp(exe);
            Store = new NoteStore(Path.Combine(dir, "data.json"));
            Sync = new SyncEngine(Store);
            Sync.NoteUpdatedRemotely += n =>
            {
                if (_windows.TryGetValue(n.Id, out var w)) w.ApplyFromModel();
                SaveSoon();
            };
            Sync.NoteAddedRemotely += n => SaveSoon();
            Sync.NoteRemovedRemotely += n => { CloseWindowOf(n); SaveSoon(); };
            Sync.StatusChanged += s =>
            {
                if (_tray != null) _tray.Text = Trunc("Notion Sticky — " + s, 63);
                _list?.SetStatus(s);
            };
            Sync.SyncFinished += SaveSoon;

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _saveTimer.Tick += (s, a) => { _saveTimer.Stop(); SaveNow(); };

            SetupTray();
            ConnectFromSettings();

            _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _tick.Tick += (s, a) => Sync.Tick();
            _tick.Start();

            var open = Store.Data.Notes.Where(n => n.IsOpen && !n.PendingDelete).ToList();
            if (Store.Data.Notes.Count == 0) NewNote(null);
            else foreach (var n in open) ShowNote(n);
            if (open.Count == 0 && Store.Data.Notes.Count > 0) ShowList();

            if (Store.Data.Settings.TokenProtected == null) ShowSettings();

            _instance.Listen(() =>
            {
                if (_quitting) return false;
                Dispatcher.BeginInvoke(new Action(ShowFromSecondRun));
                return true;
            });
        }

        /// <summary>종료 중에는 창이 닫혀도 "메모를 닫음"으로 기록하지 않는다 (다음 실행 때 다시 열리도록).</summary>
        public bool IsQuitting => _quitting;

        protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
        {
            _quitting = true;
            SaveNow();
            base.OnSessionEnding(e);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (Store != null) SaveNow();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            _instance?.Dispose();
            // 업데이트한 경우: 이 앱이 자리를 비운 뒤에 새 exe를 켠다.
            if (_restartPath != null)
                Process.Start(new ProcessStartInfo(_restartPath) { UseShellExecute = true });
            base.OnExit(e);
        }

        private static string Trunc(string s, int max) => s.Length <= max ? s : s.Substring(0, max - 1) + "…";

        // ---------- Notion 연결 ----------

        public string? GetToken() => SecretProtector.Unprotect(Store.Data.Settings.TokenProtected);

        public void ConnectFromSettings()
        {
            _client?.Dispose();
            _client = null;
            var token = GetToken();
            if (!string.IsNullOrWhiteSpace(token)) _client = new NotionClient(token);
            Sync.SetClient(_client);
            if (_client != null) Sync.RequestSyncNow();
        }

        public void SyncNow() => Sync.RequestSyncNow();

        // ---------- 트레이 아이콘 ----------

        private void SetupTray()
        {
            _tray = new System.Windows.Forms.NotifyIcon
            {
                Icon = MakeTrayIcon(),
                Visible = true,
                Text = "Notion Sticky",
            };
            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("새 메모", null, (s, a) => NewNote(null));
            menu.Items.Add("메모 목록", null, (s, a) => ShowList());
            menu.Items.Add("지금 동기화", null, (s, a) => SyncNow());
            menu.Items.Add("설정 (Notion 연결)", null, (s, a) => ShowSettings());
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("종료", null, async (s, a) => await QuitAsync());
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (s, a) => ShowList();
        }

        private static System.Drawing.Icon MakeTrayIcon()
        {
            using var bmp = new System.Drawing.Bitmap(32, 32);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.Transparent);
                using var body = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 233, 140));
                using var head = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(240, 200, 60));
                using var pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(120, 90, 20), 2);
                g.FillRectangle(body, 3, 3, 26, 26);
                g.FillRectangle(head, 3, 3, 26, 7);
                g.DrawRectangle(pen, 3, 3, 26, 26);
                using var linePen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(150, 120, 60), 2);
                g.DrawLine(linePen, 8, 15, 24, 15);
                g.DrawLine(linePen, 8, 21, 20, 21);
            }
            return System.Drawing.Icon.FromHandle(bmp.GetHicon());
        }

        // ---------- 메모 창 ----------

        public IEnumerable<NoteWindow> OpenWindows => _windows.Values;

        public Note NewNote(Note? near)
        {
            var note = new Note { Color = near?.Color ?? NoteColors.Default, Folder = near?.Folder ?? "" };
            if (near != null && _windows.TryGetValue(near.Id, out var w))
            {
                note.Left = w.Left + 30;
                note.Top = w.Top + 30;
            }
            else if (_windows.Count > 0)
            {
                var last = _windows.Values.Last();
                note.Left = last.Left + 30;
                note.Top = last.Top + 30;
            }
            Store.Add(note);
            ShowNote(note);
            SaveSoon();
            return note;
        }

        public void ShowNote(Note note)
        {
            note.IsOpen = true;
            if (_windows.TryGetValue(note.Id, out var existing))
            {
                if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                existing.Activate();
                return;
            }
            var win = new NoteWindow(note);
            _windows[note.Id] = win;
            win.Closed += (s, a) => _windows.Remove(note.Id);
            win.Show();
            win.Activate();
        }

        /// <summary>사용자가 메모 창의 ✕ 를 눌렀을 때.</summary>
        public void OnNoteClosedByUser(Note note)
        {
            note.IsOpen = false;
            if (note.Text.Trim().Length == 0 && note.Title.Trim().Length == 0 && note.PageId == null)
                Store.Data.Notes.Remove(note); // 아무것도 안 쓴 메모는 남기지 않는다
            SaveSoon();
        }

        public void OnNoteEdited(Note note)
        {
            Sync.MarkContentChanged(note);
            SaveSoon();
        }

        public void OnNoteTitleEdited(Note note)
        {
            Sync.MarkTitleChanged(note);
            SaveSoon();
        }

        public void OnNoteMetaEdited(Note note)
        {
            Sync.MarkMetaChanged(note);
            SaveSoon();
        }

        public void DeleteNote(Note note)
        {
            Sync.DeleteNote(note);
            CloseWindowOf(note);
            SaveSoon();
        }

        private void CloseWindowOf(Note note)
        {
            if (_windows.TryGetValue(note.Id, out var w)) w.CloseSilently();
        }

        // ---------- 폴더 ----------

        public List<string> Folders() => Sync.Folders();

        /// <summary>메모를 폴더에 넣는다. "" 는 폴더 없음.</summary>
        public void SetFolder(Note note, string folder)
        {
            if (note.Folder == folder) return;
            note.Folder = folder;
            if (_windows.TryGetValue(note.Id, out var w)) w.ApplyFromModel();
            OnNoteMetaEdited(note);
        }

        /// <summary>이름을 물어 새 폴더를 만든다. 만든 폴더 이름, 안 만들었으면 null.</summary>
        public string? AskNewFolder(Window owner)
        {
            var name = InputDialog.Ask(owner, "새 폴더", "새 폴더 이름", "");
            if (name == null) return null;
            var error = Sync.AddFolder(name);
            if (error != null) { MessageBox.Show(owner, error, "새 폴더"); return null; }
            SaveSoon();
            return Sync.Folders().FirstOrDefault(f => string.Equals(f, SyncEngine.CleanSelect(name), StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>폴더 이름을 물어 바꾼다. 새 이름, 안 바꿨으면 null.</summary>
        public string? AskRenameFolder(Window owner, string folder)
        {
            var name = InputDialog.Ask(owner, "폴더 이름 바꾸기", $"'{folder}' 폴더의 새 이름", folder);
            if (name == null) return null;
            var error = Sync.RenameFolder(folder, name);
            if (error != null) { MessageBox.Show(owner, error, "폴더 이름 바꾸기"); return null; }
            AfterFolderChange();
            return SyncEngine.CleanSelect(name);
        }

        public bool AskDeleteFolder(Window owner, string folder)
        {
            var answer = MessageBox.Show(owner,
                $"'{folder}' 폴더를 지울까요?\n안의 메모는 지워지지 않고 '폴더 없음'이 됩니다.",
                "폴더 삭제", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return false;
            Sync.DeleteFolder(folder);
            AfterFolderChange();
            return true;
        }

        private void AfterFolderChange()
        {
            foreach (var w in _windows.Values) w.ApplyFromModel();
            SaveSoon();
        }

        // ---------- 다른 창 ----------

        public void ShowList()
        {
            if (_list == null)
            {
                _list = new ListWindow();
                _list.Closed += (s, a) => _list = null;
                _list.Show();
            }
            if (_list.WindowState == WindowState.Minimized) _list.WindowState = WindowState.Normal;
            _list.Activate();
        }

        /// <summary>켜져 있는 상태에서 앱을 다시 실행했을 때: 메모 목록을 맨 앞에 띄운다.</summary>
        private void ShowFromSecondRun()
        {
            if (_quitting) return;
            ShowList();
            if (_list == null) return;
            _list.Topmost = true;
            _list.Topmost = false;
            _list.Activate();
        }

        public void ShowSettings()
        {
            if (_settings == null)
            {
                _settings = new SettingsWindow();
                _settings.Closed += (s, a) => _settings = null;
                _settings.Show();
            }
            _settings.Activate();
        }

        // ---------- 저장 / 종료 ----------

        public void SaveSoon()
        {
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        public void SaveNow()
        {
            try { Store.Save(); }
            catch (Exception ex)
            {
                _tray?.ShowBalloonTip(3000, "Notion Sticky", "메모 저장 실패: " + ex.Message, System.Windows.Forms.ToolTipIcon.Error);
            }
            NotesChanged?.Invoke();
        }

        public Task RestartAsync(string exePath)
        {
            _restartPath = exePath;
            return QuitAsync();
        }

        public async Task QuitAsync()
        {
            if (_quitting) return;
            _quitting = true;
            SaveNow();

            // 아직 Notion에 못 보낸 메모가 있으면 최대 5초 동안 보내 본다.
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Sync.IsConfigured && DateTime.UtcNow < deadline)
            {
                if (Sync.IsRunning) { await Task.Delay(100); continue; }
                if (!Sync.HasPending) break;
                var run = Sync.RunOnceAsync(false);
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) break;
                await Task.WhenAny(run, Task.Delay(left));
                if (!run.IsCompleted) break;
                if (Sync.Status.StartsWith("오프라인") || Sync.Status.StartsWith("Notion 오류") || Sync.Status.StartsWith("토큰")) break;
            }

            SaveNow();
            Shutdown();
        }
    }
}

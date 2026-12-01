using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using NotionSticky.Core;

namespace NotionSticky
{
    public partial class SettingsWindow : Window
    {
        private const string IntegrationsUrl = "https://www.notion.so/profile/integrations";

        private class Target
        {
            public string Kind { get; init; } = "";   // "page" 또는 "data_source"
            public string Id { get; init; } = "";
            public string Label { get; init; } = "";
        }

        private class FontChoice
        {
            public string Name { get; init; } = "";   // 비어 있으면 기본 글씨체
            public string Label { get; init; } = "";
        }

        private static readonly double[] FontSizes = { 11, 12, 13, 14, 15, 16, 17, 18, 20, 22, 24, 28, 32 };
        private bool _fontsReady;

        private static App A => App.Instance;
        private AppSettings S => A.Store.Data.Settings;

        public SettingsWindow()
        {
            InitializeComponent();
            PollBox.Text = S.PollSeconds.ToString();
            StartupCheck.IsChecked = S.StartWithWindows;
            LoadFonts();
            UpdateCurrent();
        }

        // ---------- 메모 글씨 ----------

        private void LoadFonts()
        {
            var korean = XmlLanguage.GetLanguage("ko-kr");
            var fonts = Fonts.SystemFontFamilies
                .Select(f => new FontChoice
                {
                    Name = f.Source,
                    Label = f.FamilyNames.TryGetValue(korean, out var name) ? name : f.Source,
                })
                .OrderBy(f => f.Label, StringComparer.CurrentCulture)
                .ToList();
            fonts.Insert(0, new FontChoice { Name = "", Label = "기본" });
            FontBox.ItemsSource = fonts;
            FontBox.SelectedItem = fonts.FirstOrDefault(f => f.Name == S.NoteFont) ?? fonts[0];

            SizeBox.ItemsSource = FontSizes.Contains(S.NoteFontSize)
                ? FontSizes
                : FontSizes.Append(S.NoteFontSize).OrderBy(v => v).ToArray();
            SizeBox.SelectedItem = S.NoteFontSize;

            _fontsReady = true;
            ShowFontPreview();
        }

        private void ShowFontPreview()
        {
            FontPreview.FontFamily = S.NoteFont.Length == 0
                ? (FontFamily)FindResource("UiFont")
                : new FontFamily(S.NoteFont + ", Malgun Gothic");
            FontPreview.FontSize = Math.Clamp(S.NoteFontSize, 8, 48);
        }

        private void Font_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_fontsReady) return;
            if (FontBox.SelectedItem is FontChoice font) S.NoteFont = font.Name;
            if (SizeBox.SelectedItem is double size) S.NoteFontSize = size;
            ShowFontPreview();
            foreach (var window in A.OpenWindows) window.ApplyFont();
            A.SaveSoon();
        }

        private void UpdateCurrent()
        {
            var hasToken = A.GetToken() != null;
            if (!hasToken)
                CurrentText.Text = "아직 Notion에 연결되지 않았습니다. 메모는 이 PC에만 저장됩니다.\n아래 1~4단계를 따라 연결하세요.";
            else if (string.IsNullOrEmpty(S.DataSourceId))
                CurrentText.Text = "토큰은 저장됐지만 메모 DB가 정해지지 않았습니다. 4단계에서 DB를 정하세요.";
            else
                CurrentText.Text = $"연결됨 — 메모 DB: {S.DatabaseTitle}\n상태: {A.Sync.Status}";
            DisconnectButton.IsEnabled = hasToken;
        }

        /// <summary>입력칸의 토큰, 없으면 저장된 토큰.</summary>
        private string? CurrentToken()
        {
            var typed = TokenBox.Password.Trim();
            return typed.Length > 0 ? typed : A.GetToken();
        }

        private NotionClient? MakeClient(TextBlock output)
        {
            var token = CurrentToken();
            if (string.IsNullOrEmpty(token))
            {
                output.Text = "먼저 2단계에 토큰을 붙여넣으세요.";
                return null;
            }
            return new NotionClient(token);
        }

        private static string Explain(Exception ex) => ex switch
        {
            NotionException n when n.Status == 401 => "토큰이 맞지 않습니다. 다시 복사해서 붙여넣으세요.",
            NotionException n when n.Status == 403 => "권한이 없습니다. 연결의 기능(읽기/수정/추가)이 모두 켜져 있는지 확인하세요.",
            NotionException n => n.Message,
            HttpRequestException => "인터넷에 연결할 수 없습니다.",
            TaskCanceledException => "응답이 너무 늦습니다. 잠시 뒤 다시 해 보세요.",
            _ => ex.Message,
        };

        private async Task RunBusy(TextBlock output, string busyText, Func<Task> work)
        {
            output.Text = busyText;
            IsEnabled = false;
            Mouse.OverrideCursor = Cursors.Wait;
            try { await work(); }
            catch (Exception ex) { output.Text = "⚠ " + Explain(ex); }
            finally
            {
                IsEnabled = true;
                Mouse.OverrideCursor = null;
            }
        }

        // ---------- 1, 2 ----------

        private void OpenIntegrations_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo(IntegrationsUrl) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "브라우저 열기 실패"); }
        }

        private async void Verify_Click(object sender, RoutedEventArgs e)
        {
            using var client = MakeClient(VerifyText);
            if (client == null) return;
            await RunBusy(VerifyText, "확인 중…", async () =>
            {
                var me = await client.GetSelfAsync();
                var name = me["name"]?.GetValue<string>() ?? "연결";
                var ws = me["bot"]?["workspace_name"]?.GetValue<string>();
                VerifyText.Text = ws != null ? $"✔ '{name}' 연결 확인 (워크스페이스: {ws})" : $"✔ '{name}' 연결 확인";
            });
        }

        // ---------- 4 ----------

        private async void Load_Click(object sender, RoutedEventArgs e)
        {
            using var client = MakeClient(LoadText);
            if (client == null) return;
            await RunBusy(LoadText, "불러오는 중…", async () =>
            {
                var list = new List<Target>();
                foreach (var ds in await client.SearchAsync("", "data_source"))
                {
                    var title = NotionClient.PlainText(ds["title"]);
                    list.Add(new Target { Kind = "data_source", Id = NotionClient.Id(ds), Label = "🗂  DB · " + (title.Length > 0 ? title : "(제목 없음)") });
                }
                foreach (var p in await client.SearchAsync("", "page"))
                {
                    var parentType = p["parent"]?["type"]?.GetValue<string>();
                    if (parentType == "data_source_id" || parentType == "database_id") continue; // DB 안의 행은 빼기
                    var title = NotionClient.GetPageTitle(p);
                    list.Add(new Target { Kind = "page", Id = NotionClient.Id(p), Label = "📄  페이지 · " + (title.Length > 0 ? title : "(제목 없음)") });
                }
                TargetList.ItemsSource = list;
                LoadText.Text = list.Count == 0
                    ? "볼 수 있는 페이지가 없습니다. 3단계(페이지에 연결 추가)를 확인하세요."
                    : $"{list.Count}개를 찾았습니다. 하나를 고르세요.";
            });
        }

        private void TargetList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var t = TargetList.SelectedItem as Target;
            CreateButton.IsEnabled = t?.Kind == "page";
            UseButton.IsEnabled = t?.Kind == "data_source";
        }

        private void TargetList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (TargetList.SelectedItem is Target t)
            {
                if (t.Kind == "page") Create_Click(sender, e);
                else Use_Click(sender, e);
            }
        }

        private async void Create_Click(object sender, RoutedEventArgs e)
        {
            if (TargetList.SelectedItem is not Target t || t.Kind != "page") return;
            using var client = MakeClient(LoadText);
            if (client == null) return;
            await RunBusy(LoadText, "메모 DB 만드는 중…", async () =>
            {
                var info = await NotionSetup.CreateNotesDatabaseAsync(client, t.Id);
                Apply(info);
                LoadText.Text = "✔ 'Sticky Notes' DB를 만들고 연결했습니다.";
            });
        }

        private async void Use_Click(object sender, RoutedEventArgs e)
        {
            if (TargetList.SelectedItem is not Target t || t.Kind != "data_source") return;
            using var client = MakeClient(LoadText);
            if (client == null) return;
            await RunBusy(LoadText, "DB 확인 중…", async () =>
            {
                var info = await NotionSetup.UseExistingAsync(client, t.Id);
                if (Apply(info)) LoadText.Text = $"✔ '{info.Title}' DB에 연결했습니다.";
            });
        }

        private async void UseLink_Click(object sender, RoutedEventArgs e)
        {
            using var client = MakeClient(LoadText);
            if (client == null) return;
            var link = LinkBox.Text;
            await RunBusy(LoadText, "링크 확인 중…", async () =>
            {
                var (info, created) = await NotionSetup.UseLinkAsync(client, link);
                if (Apply(info))
                    LoadText.Text = created
                        ? "✔ 그 페이지 안에 'Sticky Notes' DB를 만들고 연결했습니다."
                        : $"✔ '{info.Title}' DB에 연결했습니다.";
            });
        }

        /// <summary>정한 DB와 토큰을 저장하고 다시 연결한다. 사용자가 취소하면 false.</summary>
        private bool Apply(NotionSetup.DbInfo info)
        {
            var token = CurrentToken()!;
            bool switching = !string.IsNullOrEmpty(S.DataSourceId) && !NotionIds.Same(S.DataSourceId, info.DataSourceId);
            if (switching)
            {
                var linked = A.Store.Data.Notes.Count(n => n.PageId != null);
                if (linked > 0)
                {
                    var r = MessageBox.Show(this,
                        $"다른 DB로 바꿉니다.\n지금 메모 {A.Store.Data.Notes.Count}개를 새 DB에 다시 올립니다.\n(예전 DB의 페이지는 그대로 남습니다.)\n\n계속할까요?",
                        "메모 DB 바꾸기", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (r != MessageBoxResult.Yes) { LoadText.Text = "취소했습니다."; return false; }
                }
                A.Sync.ResetLinks();
            }

            S.TokenProtected = SecretProtector.Protect(token);
            S.DataSourceId = info.DataSourceId;
            S.DatabaseTitle = info.Title;
            S.DatabaseUrl = info.Url;
            S.TitleProperty = info.TitleProperty;
            // 연결 전에 쓴 메모도 올라가도록
            foreach (var n in A.Store.Data.Notes.Where(n => n.PageId == null && (n.Text.Length > 0 || n.Title.Length > 0))) n.DirtyContent = true;
            A.SaveNow();
            A.ConnectFromSettings();
            TokenBox.Clear();
            UpdateCurrent();
            return true;
        }

        // ---------- 아래 버튼 ----------

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(PollBox.Text.Trim(), out var secs) || secs < 10)
            {
                MessageBox.Show(this, "확인 주기는 10 이상의 숫자로 적어 주세요.", "설정");
                return;
            }
            S.PollSeconds = secs;

            bool startup = StartupCheck.IsChecked == true;
            try
            {
                StartupHelper.Set(startup);
                S.StartWithWindows = startup;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "자동 실행 설정 실패: " + ex.Message, "설정");
            }

            var typed = TokenBox.Password.Trim();
            if (typed.Length > 0)
            {
                S.TokenProtected = SecretProtector.Protect(typed);
                TokenBox.Clear();
                A.ConnectFromSettings();
            }

            A.SaveNow();
            UpdateCurrent();
            MessageBox.Show(this, "저장했습니다.", "설정");
        }

        private void Disconnect_Click(object sender, RoutedEventArgs e)
        {
            var r = MessageBox.Show(this,
                "Notion 연결을 끊을까요?\n메모는 이 PC에 그대로 남고, Notion 페이지도 지워지지 않습니다.\n저장된 토큰만 지웁니다.",
                "연결 끊기", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
            S.TokenProtected = null;
            A.SaveNow();
            A.ConnectFromSettings();
            UpdateCurrent();
        }

        private async void Update_Click(object sender, RoutedEventArgs e)
        {
            var exe = Environment.ProcessPath;
            if (exe == null) return;
            UpdateButton.IsEnabled = false;
            try
            {
                using var http = Updater.CreateHttp();
                UpdateText.Text = "확인 중…";
                var latest = await Updater.CheckAsync(http);
                var version = Assembly.GetExecutingAssembly()
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                if (!Updater.IsNewer(Updater.CommitOf(version), latest))
                {
                    UpdateText.Text = "✔ 최신 버전입니다.";
                    return;
                }

                var answer = MessageBox.Show(this,
                    "새 버전이 있습니다. 지금 업데이트할까요?\n파일을 받은 뒤 앱이 다시 켜집니다. 메모와 설정은 그대로 남습니다.",
                    "업데이트", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes) { UpdateText.Text = ""; return; }

                var temp = Path.Combine(Path.GetTempPath(), "NotionSticky-update.exe");
                var progress = new Progress<int>(p => UpdateText.Text = $"받는 중… {p}%");
                await Updater.DownloadAsync(http, latest, temp, progress);
                Updater.Swap(exe, temp);
                await A.RestartAsync(exe);
            }
            catch (Exception ex)
            {
                UpdateText.Text = "⚠ 업데이트 실패: " + Explain(ex);
            }
            finally { UpdateButton.IsEnabled = true; }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}

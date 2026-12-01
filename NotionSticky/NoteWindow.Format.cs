using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NotionSticky.Core;

namespace NotionSticky
{
    /// <summary>메모 본문: 화면의 문서와 Note.Text / Note.Styles 를 서로 바꾸고, 서식을 넣는다.</summary>
    public partial class NoteWindow
    {
        private bool Dark => NotePalette.IsDark(Note.Color);
        /// <summary>지금 화면의 문서를 어두운 색 기준으로 그렸는지.</summary>
        private bool? _shownDark;

        private void SetupBody()
        {
            // 붙여넣기와 끌어다 놓기는 글자만 받는다 (그림, 표, 다른 글꼴은 Notion과 맞출 수 없다).
            DataObject.AddPastingHandler(Body, (s, e) =>
            {
                if (e.DataObject.GetDataPresent(DataFormats.UnicodeText)) e.FormatToApply = DataFormats.UnicodeText;
                else e.CancelCommand();
            });

            // 동기화하지 않는 서식 단축키는 끈다.
            ICommand[] unused =
            {
                EditingCommands.ToggleItalic, EditingCommands.ToggleUnderline,
                EditingCommands.IncreaseFontSize, EditingCommands.DecreaseFontSize,
                EditingCommands.ToggleBullets, EditingCommands.ToggleNumbering,
                EditingCommands.AlignLeft, EditingCommands.AlignCenter,
                EditingCommands.AlignRight, EditingCommands.AlignJustify,
                EditingCommands.IncreaseIndentation, EditingCommands.DecreaseIndentation,
                EditingCommands.ToggleSubscript, EditingCommands.ToggleSuperscript,
            };
            foreach (var command in unused)
                Body.CommandBindings.Add(new CommandBinding(command, (s, e) => e.Handled = true,
                    (s, e) => { e.CanExecute = true; e.Handled = true; }));

            Body.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None)
                {
                    // 기본 동작(줄 들여쓰기) 대신 탭 글자를 넣는다.
                    Body.Selection.Text = "\t";
                    Body.CaretPosition = Body.Selection.End;
                    e.Handled = true;
                }
                else if (e.Key == Key.H && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
                {
                    SetTextColor("yellow" + TextStyles.BackgroundSuffix);
                    e.Handled = true;
                }
            };
        }

        /// <summary>Note 의 본문과 서식을 화면에 그린다. 같으면 그대로 둔다.</summary>
        private void ShowBody()
        {
            var (text, styles) = ReadBody();
            if (_shownDark == Dark && text == Note.Text &&
                TextStyles.Key(styles, text) == TextStyles.Key(Note.Styles, Note.Text)) return;

            int caret = Offset(Body.CaretPosition);
            _suppress = true;
            var document = new FlowDocument
            {
                PagePadding = new Thickness(5, 0, 5, 0),
                FontFamily = Body.FontFamily,
                FontSize = Body.FontSize,
                Foreground = Body.Foreground,
            };
            var spans = TextStyles.Normalize(Note.Styles, Note.Text);
            int offset = 0;
            foreach (var line in Note.Text.Split('\n'))
            {
                var paragraph = new Paragraph { Margin = new Thickness(0) };
                int done = 0;
                foreach (var span in TextStyles.Slice(spans, offset, line.Length))
                {
                    if (span.Start > done) paragraph.Inlines.Add(new Run(line.Substring(done, span.Start - done)));
                    var run = new Run(line.Substring(span.Start, span.Length));
                    if (span.Bold) run.FontWeight = FontWeights.Bold;
                    if (NotePalette.TextBrush(span.Color, Dark) is Brush fore) run.Foreground = fore;
                    if (NotePalette.HighlightBrush(span.Color, Dark) is Brush back) run.Background = back;
                    paragraph.Inlines.Add(run);
                    done = span.Start + span.Length;
                }
                if (done < line.Length) paragraph.Inlines.Add(new Run(line.Substring(done)));
                document.Blocks.Add(paragraph);
                offset += line.Length + 1;
            }
            Body.Document = document;
            Body.CaretPosition = PointerAt(caret);
            _shownDark = Dark;
            _suppress = false;
        }

        /// <summary>화면의 문서에서 본문과 서식을 읽는다. 문단 하나가 한 줄.</summary>
        private (string Text, List<StyleSpan> Styles) ReadBody()
        {
            var text = new StringBuilder();
            var chars = new List<(bool Bold, string Color)>();

            void Add(string s, bool bold, string color)
            {
                foreach (var c in NoteText.Normalize(s))
                {
                    text.Append(c);
                    chars.Add((bold, color));
                }
            }

            void Walk(InlineCollection inlines)
            {
                foreach (var inline in inlines)
                {
                    if (inline is Run run) Add(run.Text, run.FontWeight.ToOpenTypeWeight() >= 600, ColorOf(run));
                    else if (inline is LineBreak) Add("\n", false, TextStyles.Default);
                    else if (inline is Span span) Walk(span.Inlines);
                }
            }

            bool first = true;
            foreach (var block in Body.Document.Blocks)
            {
                if (!first) Add("\n", false, TextStyles.Default);
                first = false;
                if (block is Paragraph p) Walk(p.Inlines);
                else Add(new TextRange(block.ContentStart, block.ContentEnd).Text, false, TextStyles.Default);
            }
            var result = text.ToString();
            return (result, TextStyles.FromChars(result, chars));
        }

        private static string ColorOf(Run run)
        {
            // 하이라이트는 바깥 묶음(Span)에 있을 수도 있다.
            for (DependencyObject? d = run; d is Inline inline; d = inline.Parent)
                if (NotePalette.HighlightName(inline.Background) is string highlight) return highlight;
            return NotePalette.TextColorName(run.Foreground) ?? TextStyles.Default;
        }

        private int Offset(TextPointer position) =>
            NoteText.Normalize(new TextRange(Body.Document.ContentStart, position).Text).Length;

        /// <summary>본문의 offset 번째 글자 위치.</summary>
        private TextPointer PointerAt(int offset)
        {
            foreach (var paragraph in Body.Document.Blocks.OfType<Paragraph>())
            {
                int length = paragraph.Inlines.OfType<Run>().Sum(r => r.Text.Length);
                if (offset <= length)
                {
                    foreach (var run in paragraph.Inlines.OfType<Run>())
                    {
                        if (offset <= run.Text.Length) return run.ContentStart.GetPositionAtOffset(offset)!;
                        offset -= run.Text.Length;
                    }
                    return paragraph.ContentEnd;
                }
                offset -= length + 1;
            }
            return Body.Document.ContentEnd;
        }

        private void Body_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppress) return;
            var (text, styles) = ReadBody();
            if (text == Note.Text && TextStyles.Key(styles, text) == TextStyles.Key(Note.Styles, text)) return;
            Note.Text = text;
            Note.Styles = styles;
            Title = Note.DisplayTitle;
            A.OnNoteEdited(Note);
        }

        // ---------- 서식 넣기 ----------

        private void Bold_Click(object sender, RoutedEventArgs e)
        {
            EditingCommands.ToggleBold.Execute(null, Body);
            Body.Focus();
        }

        private void Highlight_Click(object sender, RoutedEventArgs e) => ShowColorMenu(HighlightButton, highlight: true);

        private void TextColor_Click(object sender, RoutedEventArgs e) => ShowColorMenu(TextColorButton, highlight: false);

        private void ShowColorMenu(Button button, bool highlight)
        {
            var menu = new ContextMenu();
            var none = new MenuItem { Header = highlight ? "하이라이트 없음" : "기본 색" };
            none.Click += (s, a) => SetTextColor(TextStyles.Default);
            menu.Items.Add(none);
            menu.Items.Add(new Separator());
            for (int i = 0; i < TextStyles.ColorNames.Length; i++)
            {
                var name = highlight ? TextStyles.ColorNames[i] + TextStyles.BackgroundSuffix : TextStyles.ColorNames[i];
                var swatch = new Rectangle
                {
                    Width = 14, Height = 14, RadiusX = 4, RadiusY = 4,
                    Fill = highlight ? NotePalette.HighlightBrush(name, false) : NotePalette.TextBrush(name, false),
                    Stroke = Brushes.Gray, StrokeThickness = 0.5,
                };
                var item = new MenuItem { Header = NotePalette.ColorLabels[i], Icon = swatch };
                item.Click += (s, a) => SetTextColor(name);
                menu.Items.Add(item);
            }
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Top;
            menu.IsOpen = true;
        }

        /// <summary>선택한 글자에 색을 넣는다. 글씨 색과 하이라이트는 한 번에 하나만 (Notion과 같게).</summary>
        private void SetTextColor(string name)
        {
            var selection = Body.Selection;
            Body.BeginChange();
            selection.ApplyPropertyValue(TextElement.BackgroundProperty, NotePalette.HighlightBrush(name, Dark));
            selection.ApplyPropertyValue(TextElement.ForegroundProperty,
                NotePalette.TextBrush(name, Dark) ?? Body.Foreground);
            Body.EndChange();
            Body.Focus();
        }
    }
}

using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace TramMa
{
    public sealed partial class MainWindow
    {
        Button readReply;
        CancellationTokenSource speech;
        SpeechSettings speechSettings;
        SpeechSettings VoiceSettings
        {
            get { return speechSettings ?? (speechSettings = SpeechSettings.Load()); }
        }
        int visibleReplyStart = -1;
        int visibleReplyLength;
        int highlightedStart = -1;
        int highlightedLength;
        bool followingSpeech;

        const int RichEditGetScrollPosition = 0x04DD;
        const int RichEditSetScrollPosition = 0x04DE;

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        static extern IntPtr SendScrollPosition(IntPtr window, int message, IntPtr unused, ref Point position);

        void ShowSpeechSettings()
        {
            using (var dialog = new Form { Text = "Giọng đọc", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(495, 263), FormBorderStyle = FormBorderStyle.FixedDialog,
                ShowInTaskbar = false, MaximizeBox = false, MinimizeBox = false, Font = Font, BackColor = Paper })
            {
                var layout = Grid(3, 6, Paper);
                layout.Padding = new Padding(16, 12, 16, 12);
                Rows(layout, 37, 37, 37, 53, 30, 42);
                layout.ColumnStyles.Clear();
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
                var vietnamese = Selector("Giọng tiếng Việt", 185);
                vietnamese.Items.AddRange(new object[] { "Nữ · VAIS1000", "Nam · Trầm Vang" });
                vietnamese.SelectedIndex = VoiceSettings.VietnameseMale ? 1 : 0;
                var english = Selector("Giọng tiếng Anh", 185);
                english.Items.AddRange(new object[] { "Nữ · VCTK", "Nam · VCTK" });
                english.SelectedIndex = VoiceSettings.EnglishMale ? 1 : 0;
                var language = Selector("Ngôn ngữ câu trả lời", 185);
                language.Items.AddRange(new object[] { "Tự nhận diện", "Tiếng Việt", "Tiếng Anh" });
                language.SelectedIndex = VoiceSettings.ReplyLanguage;
                var speed = new TrackBar { Minimum = 15, Maximum = 30, Value = VoiceSettings.Speed / 5,
                    TickFrequency = 5, LargeChange = 5, Dock = DockStyle.Fill, AccessibleName = "Tốc độ đọc, mỗi nấc 5%" };
                var speedLabel = TextLabel(speed.Value * 5 + "%", 10, Ink, true);
                speed.ValueChanged += (sender, args) => speedLabel.Text = speed.Value * 5 + "%";
                Func<SpeechSettings> selection = () => new SpeechSettings { VietnameseMale = vietnamese.SelectedIndex == 1,
                    EnglishMale = english.SelectedIndex == 1, ReplyLanguage = language.SelectedIndex, Speed = speed.Value * 5 };

                layout.Controls.Add(TextLabel("Giọng tiếng Việt", 10, Ink, false), 0, 0);
                layout.Controls.Add(vietnamese, 1, 0);
                layout.Controls.Add(TextLabel("Giọng tiếng Anh", 10, Ink, false), 0, 1);
                layout.Controls.Add(english, 1, 1);
                layout.Controls.Add(TextLabel("Đọc câu trả lời", 10, Ink, false), 0, 2);
                layout.Controls.Add(language, 1, 2);
                layout.Controls.Add(TextLabel("Tốc độ đọc", 10, Ink, false), 0, 3);
                layout.Controls.Add(speed, 1, 3);
                layout.Controls.Add(speedLabel, 2, 3);

                var previewVi = Action("Nghe thử", Mint, Forest, 102);
                var previewEn = Action("Nghe thử", Mint, Forest, 102);
                previewVi.AccessibleName = "Nghe thử giọng tiếng Việt";
                previewEn.AccessibleName = "Nghe thử giọng tiếng Anh";
                bool previewing = false;
                Func<Button, Button, string, string, Task> preview = async (button, other, sample, locale) =>
                {
                    if (speech != null) { speech.Cancel(); return; }
                    previewing = true;
                    button.Text = "Dừng";
                    other.Enabled = false;
                    try { await SpeakText(dialog, sample, locale, selection()); }
                    finally
                    {
                        previewing = false;
                        if (!dialog.IsDisposed) { button.Text = "Nghe thử"; other.Enabled = true; }
                    }
                };
                previewVi.Click += async (sender, args) => await preview(previewVi, previewEn,
                    "Xin chào! Tôi là Robo, trợ lý của bạn. Đây là giọng đọc tiếng Việt.", "vi");
                previewEn.Click += async (sender, args) => await preview(previewEn, previewVi,
                    "Hello! I’m Robo, your assistant. This is the English reading voice.", "en");
                layout.Controls.Add(previewVi, 2, 0);
                layout.Controls.Add(previewEn, 2, 1);
                dialog.FormClosing += (sender, args) => { if (previewing && speech != null) speech.Cancel(); };

                var save = Action("Lưu", Mint, Forest, 102);
                var cancel = Action("Hủy", White, Forest, 102);
                cancel.DialogResult = DialogResult.Cancel;
                save.Click += (sender, args) =>
                {
                    var next = selection();
                    try { next.Save(); }
                    catch (IOException ex) { ShowSpeechError(dialog, ex); return; }
                    catch (UnauthorizedAccessException ex) { ShowSpeechError(dialog, ex); return; }
                    speechSettings = next;
                    dialog.DialogResult = DialogResult.OK;
                };
                layout.Controls.Add(cancel, 1, 5);
                cancel.Anchor = AnchorStyles.Right;
                layout.Controls.Add(save, 2, 5);
                dialog.AcceptButton = save;
                dialog.CancelButton = cancel;
                dialog.Controls.Add(layout);
                dialog.ShowDialog(this);
            }
        }

        static bool IsSpeakableReply(ChatLine line)
        {
            return line != null &&
                !String.IsNullOrWhiteSpace(line.Text) && !String.IsNullOrWhiteSpace(line.Label) &&
                !line.Label.StartsWith("Bạn", StringComparison.Ordinal) &&
                !line.Text.StartsWith("Bạn muốn làm gì hôm nay?", StringComparison.Ordinal) &&
                !line.Text.StartsWith("Hỏi về mã nguồn, nhờ giải thích lỗi", StringComparison.Ordinal);
        }

        ChatLine LastSpokenReply()
        {
            return activeChat == null ? null : activeChat.Lines.LastOrDefault(IsSpeakableReply);
        }

        void ResetSpeechTranscript()
        {
            if (speech != null) speech.Cancel();
            ClearSpeechHighlight();
            visibleReplyStart = -1;
            visibleReplyLength = 0;
        }

        void StopTranscriptSpeech()
        {
            if (followingSpeech && speech != null) speech.Cancel();
            ClearSpeechHighlight();
        }

        void ClearSpeechHighlight()
        {
            if (highlightedStart >= 0 && !IsDisposed && !transcript.IsDisposed)
            {
                int start = transcript.SelectionStart;
                int length = transcript.SelectionLength;
                var position = Point.Empty;
                SendScrollPosition(transcript.Handle, RichEditGetScrollPosition, IntPtr.Zero, ref position);
                transcript.Select(highlightedStart, highlightedLength);
                transcript.SelectionBackColor = transcript.BackColor;
                transcript.Select(start, length);
                SendScrollPosition(transcript.Handle, RichEditSetScrollPosition, IntPtr.Zero, ref position);
            }
            highlightedStart = -1;
            highlightedLength = 0;
        }

        void HighlightSpeech(int start, int length)
        {
            if (IsDisposed || transcript.IsDisposed) return;
            ClearSpeechHighlight();
            int selectionStart = transcript.SelectionStart;
            int selectionLength = transcript.SelectionLength;
            var position = Point.Empty;
            SendScrollPosition(transcript.Handle, RichEditGetScrollPosition, IntPtr.Zero, ref position);
            int sentenceTop = transcript.GetPositionFromCharIndex(start).Y;
            int pageHeight = Math.Max(1, transcript.ClientSize.Height - chatBody.Height);
            if (sentenceTop >= pageHeight)
                position.Y += pageHeight;
            else if (sentenceTop < 0)
                position.Y = Math.Max(0, position.Y + sentenceTop - 6);
            highlightedStart = start;
            highlightedLength = length;
            transcript.Select(start, length);
            transcript.SelectionBackColor = Color.FromArgb(255, 235, 153);
            transcript.Select(selectionStart, selectionLength);
            SendScrollPosition(transcript.Handle, RichEditSetScrollPosition, IntPtr.Zero, ref position);
        }

        void UpdateSpeechButton()
        {
            if (readReply == null || transcript == null) return;
            readReply.Text = speech == null ? "Đọc câu trả lời" : "Dừng đọc";
            readReply.Enabled = speech != null || LastSpokenReply() != null || transcript.SelectionLength > 0;
        }

        async Task ReadReply()
        {
            if (speech != null) { speech.Cancel(); return; }
            int start = transcript.SelectionLength > 0 ? transcript.SelectionStart : visibleReplyStart;
            int length = transcript.SelectionLength > 0 ? transcript.SelectionLength : visibleReplyLength;
            string displayed = transcript.Text;
            bool visible = start >= 0 && length > 0 && start + length <= displayed.Length;
            var latest = visible ? null : LastSpokenReply();
            string text = visible ? displayed.Substring(start, length) : (latest == null ? "" : latest.Text);
            text = CleanSpeechText(text);
            bool vietnamese = Regex.IsMatch(text.Normalize(), "[àáảãạăâđèéẻẽẹêìíỉĩịòóỏõọôơùúủũụưỳýỷỹỵằắẳẵặầấẩẫậềếểễệồốổỗộờớởỡợừứửữự]",
                RegexOptions.IgnoreCase);
            string language = VoiceSettings.ReplyLanguage == 0 ? (vietnamese ? "vi" : "en") :
                VoiceSettings.ReplyLanguage == 1 ? "vi" : "en";
            if (!visible || String.IsNullOrWhiteSpace(text))
            {
                await SpeakText(this, text, language);
                return;
            }
            // Collapse the native selection so the playback color stays visible.
            transcript.Select(start, 0);
            followingSpeech = true;
            try { await SpeakText(this, text, language, progress: (offset, count) => HighlightSpeech(start + offset, count)); }
            finally
            {
                ClearSpeechHighlight();
                followingSpeech = false;
                if (!IsDisposed) UpdateSpeechButton();
            }
        }

        internal static string CleanSpeechText(string text)
        {
            // Mask omitted markup without shifting offsets in the displayed answer.
            MatchEvaluator mask = match => Regex.Replace(match.Value, @"[^\r\n]", " ");
            text = Regex.Replace(text, @"(?m)^[ \t]*Nguồn để đối chiếu[ \t]*\r?$[\s\S]*$", mask);
            text = Regex.Replace(text, @"https?://[^\s]+", mask, RegexOptions.IgnoreCase);
            return Regex.Replace(text, @"\[\d+\]|\*\*|(?m:^[ \t]*#+[ \t]*)", mask);
        }

        async Task SpeakText(IWin32Window owner, string text, string language, SpeechSettings settings = null,
            Action<int, int> progress = null)
        {
            if (speech != null) { speech.Cancel(); return; }
            if (String.IsNullOrWhiteSpace(text)) return;
            var pending = new CancellationTokenSource();
            speech = pending;
            UpdateSpeechButton();
            try
            {
                settings = settings ?? VoiceSettings;
                bool male = language == "vi" ? settings.VietnameseMale : settings.EnglishMale;
                await PiperSpeech.Speak(text, language, male, settings.Speed, pending.Token, progress);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                var form = owner as Form;
                if (!IsDisposed && (form == null || (!form.IsDisposed && form.Visible))) ShowSpeechError(owner, ex);
            }
            finally
            {
                speech = null;
                pending.Dispose();
                if (!IsDisposed) UpdateSpeechButton();
            }
        }

        static void ShowSpeechError(IWin32Window owner, Exception ex)
        {
            MessageBox.Show(owner, ex.Message, "Giọng đọc", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    internal sealed class SpeechSettings
    {
        public bool VietnameseMale { get; set; }
        public bool EnglishMale { get; set; }
        public int Speed { get; set; }
        public int ReplyLanguage { get; set; }

        static readonly string PathToSettings = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "Robo", "speech-settings.json");

        public SpeechSettings()
        {
            EnglishMale = true;
            Speed = 100;
        }

        public static SpeechSettings Load()
        {
            try
            {
                var saved = new JavaScriptSerializer().Deserialize<SpeechSettings>(File.ReadAllText(PathToSettings));
                if (saved == null) return new SpeechSettings();
                if (saved.Speed < 75 || saved.Speed > 150 || saved.Speed % 5 != 0) saved.Speed = 100;
                if (saved.ReplyLanguage < 0 || saved.ReplyLanguage > 2) saved.ReplyLanguage = 0;
                return saved;
            }
            catch (IOException) { return new SpeechSettings(); }
            catch (UnauthorizedAccessException) { return new SpeechSettings(); }
            catch (ArgumentException) { return new SpeechSettings(); }
            catch (InvalidOperationException) { return new SpeechSettings(); }
        }

        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathToSettings));
            string staging = PathToSettings + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(staging, new JavaScriptSerializer().Serialize(this));
                if (File.Exists(PathToSettings)) File.Replace(staging, PathToSettings, null);
                else File.Move(staging, PathToSettings);
            }
            finally { File.Delete(staging); }
        }
    }
}

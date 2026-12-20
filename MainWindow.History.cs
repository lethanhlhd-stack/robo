using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TramMa
{
    public sealed partial class MainWindow
    {
        readonly ConversationStore chatStore;
        SavedChat activeChat;
        string historyError;

        void BeginConversation()
        {
            activeChat = new SavedChat { WorkspaceRoot = workspace == null ? null : workspace.Root };
        }

        void SaveConversation()
        {
            if (activeChat == null || (activeChat.Lines.Count <= 1 && activeChat.Operations.Count == 0)) return;
            activeChat.LastAppliedPath = lastAppliedPath;
            activeChat.ModelHistory = history.ToList();
            try
            {
                if (chatStore != null) chatStore.Save(activeChat);
                else activeChat.UpdatedUtc = DateTime.UtcNow;
                historyError = null;
            }
            catch (Exception ex)
            {
                historyError = "Robo chưa lưu được lịch sử trên máy. " + ex.Message;
            }
            hints.SetToolTip(historyButton, historyError ?? "Xem lại cuộc trò chuyện và thao tác đã thực hiện");
        }

        void RecordOperation(string text, bool failed = false)
        {
            if (activeChat != null)
                activeChat.Operations.Add(new ChatOperation { TimeUtc = DateTime.UtcNow, Text = text, HasError = failed });
        }

        List<SavedChat> KnownConversations()
        {
            return IncludeActiveChat(chatStore == null ? new List<SavedChat>() : chatStore.List());
        }

        List<SavedChat> IncludeActiveChat(List<SavedChat> chats)
        {
            if (activeChat != null && (activeChat.Lines.Count > 1 || activeChat.Operations.Count > 0))
            {
                chats.RemoveAll(item => String.Equals(item.Id, activeChat.Id, StringComparison.OrdinalIgnoreCase));
                chats.Add(activeChat);
            }
            return chats.OrderByDescending(chat => chat.UpdatedUtc).ToList();
        }

        List<string> RecentOperations(int maximum)
        {
            string root = workspace == null ? null : workspace.Root;
            return KnownConversations()
                .Where(chat => String.Equals(chat.WorkspaceRoot, root, StringComparison.OrdinalIgnoreCase))
                .SelectMany(chat => chat.Operations ?? new List<ChatOperation>())
                .Where(item => item != null).GroupBy(item => new { item.TimeUtc, item.Text, item.HasError })
                .Select(group => group.First()).OrderByDescending(item => item.TimeUtc).Take(maximum)
                .Select(item => FormatOperation(item, 650)).ToList();
        }

        static string FormatOperation(ChatOperation operation, int maxLength)
        {
            string text = operation.Text ?? "";
            if (text.Length > maxLength) text = text.Substring(0, maxLength) + "…";
            return operation.TimeUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm") +
                (operation.HasError ? " · Có lỗi\r\n" : "\r\n") + text;
        }

        static bool IsActionHistoryQuestion(string question)
        {
            if (question.Length > 100) return false;
            string text = PcRequest.Normalize(question);
            return Regex.IsMatch(text, @"\A(?:(?:cho toi xem|xem|robo|ban|minh|toi) )?(?:(?:vua |da )?(?:lam|thuc hien) (?:nhung )?gi(?: roi)?|lich su (?:thao tac|tac vu)|(?:cac )?thao tac (?:vua |da )?(?:lam|thuc hien))\z");
        }

        bool TryAnswerActionHistory(string question)
        {
            if (!IsActionHistoryQuestion(question)) return false;
            var operations = RecentOperations(5);
            prompt.Clear();
            AddChat("Bạn", question, Forest);
            AddChat("Robo · Lịch sử", operations.Count == 0 ? "Chưa có thao tác nào được ghi nhận trong dự án này." :
                "Các thao tác gần đây\n\n" + String.Join("\n\n", operations), Forest);
            SetStatus("Bấm Lịch sử để xem lại đầy đủ.");
            return true;
        }

        async Task<bool> PrepareChatRequest()
        {
            if (request != null || scanning || checking || preparingChat) return false;
            preparingChat = true;
            UpdateControls();
            try
            {
                await LoadRememberedWorkspace();
                if (IsDisposed || scanning || checking || request != null) return false;
                if (resumePrevious && chatStore != null)
                {
                    string root = workspace == null ? null : workspace.Root;
                    var current = activeChat;
                    var latest = await Task.Run(() => chatStore.List().FirstOrDefault(chat =>
                        String.Equals(chat.WorkspaceRoot, root, StringComparison.OrdinalIgnoreCase)));
                    if (IsDisposed || !ReferenceEquals(current, activeChat)) return false;
                    if (latest != null) RestoreConversation(latest, preserveDraft: true);
                }
                resumePrevious = false;
                return true;
            }
            finally
            {
                preparingChat = false;
                if (!IsDisposed) UpdateControls();
            }
        }

        void RestoreConversation(SavedChat saved, bool preserveDraft = false)
        {
            activeChat = saved;
            lastAppliedPath = saved.LastAppliedPath;
            history.Clear();
            var restored = (saved.ModelHistory ?? new List<Message>()).Where(message =>
                message != null && message.content != null && (message.role == "user" || message.role == "assistant")).ToList();
            for (int i = 0; i + 1 < restored.Count; i += 2)
                if (restored[i].role == "user" && restored[i + 1].role == "assistant")
                    history.AddRange(restored.GetRange(i, 2));
            if (history.Count > 12) history.RemoveRange(0, history.Count - 12);
            changes.Items.Clear();
            transcript.Clear();
            foreach (var line in saved.Lines ?? new List<ChatLine>())
                if (line != null) RenderChat(line);
            if (!preserveDraft) prompt.Clear();
            SetStatus("Đã mở lại cuộc trò chuyện.");
            UpdateControls();
        }

        async Task ShowHistory()
        {
            if (preparingChat || request != null) return;
            preparingChat = true;
            UpdateControls();
            List<SavedChat> sessions;
            try
            {
                await LoadRememberedWorkspace();
                sessions = IncludeActiveChat(chatStore == null ? new List<SavedChat>() : await Task.Run(() => chatStore.List()));
            }
            finally
            {
                preparingChat = false;
                if (!IsDisposed) UpdateControls();
            }
            if (IsDisposed) return;
            var selected = ChooseConversation(sessions);
            if (selected == null || ReferenceEquals(selected, activeChat)) return;
            try
            {
                Workspace target = String.IsNullOrEmpty(selected.WorkspaceRoot) ? null : new Workspace(selected.WorkspaceRoot);
                string oldRoot = workspace == null ? null : workspace.Root;
                string nextRoot = target == null ? null : target.Root;
                bool changed = !String.Equals(oldRoot, nextRoot, StringComparison.OrdinalIgnoreCase);
                if (changed) SetWorkspace(target);
                resumePrevious = false;
                RestoreConversation(selected);
                SaveConversation();
                if (changed && workspace != null)
                {
                    try { RememberWorkspace(); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    await Scan();
                    if (!IsDisposed) SetStatus("Đã mở lại cuộc trò chuyện.");
                }
            }
            catch (Exception ex) { SetStatus("Không mở lại được thư mục của cuộc trò chuyện. " + ex.Message, true); }
        }

        void DeleteConversation(SavedChat session)
        {
            if (chatStore != null) chatStore.Delete(session.Id);
            if (activeChat != null && String.Equals(activeChat.Id, session.Id, StringComparison.OrdinalIgnoreCase))
            {
                // ResetChat normally saves the active chat before starting a new one.
                activeChat = null;
                resumePrevious = false;
                ResetChat();
            }
            historyError = null;
            hints.SetToolTip(historyButton, "Xem lại cuộc trò chuyện và thao tác đã thực hiện");
            SetStatus("Đã xóa cuộc trò chuyện khỏi lịch sử.");
        }

        SavedChat ChooseConversation(List<SavedChat> sessions)
        {
            using (var dialog = new Form {
                Text = "Robo · Lịch sử", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(870, 540), MinimumSize = new Size(650, 420), ShowInTaskbar = false,
                MinimizeBox = false, MaximizeBox = false, BackColor = Paper, Font = Font
            })
            {
                var layout = Grid(2, 3, Paper);
                layout.Padding = new Padding(18, 12, 18, 12);
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
                layout.Controls.Add(TextLabel("Lịch sử", 18, Ink, true), 0, 0);
                var location = TextLabel("", 9, Muted, false);
                location.AutoEllipsis = true;
                layout.Controls.Add(location, 1, 0);
                var list = new ListBox {
                    Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 0), HorizontalScrollbar = true, BackColor = White,
                    AccessibleName = "Các cuộc trò chuyện đã lưu"
                };
                foreach (var session in sessions)
                {
                    var first = (session.Lines ?? new List<ChatLine>())
                        .FirstOrDefault(line => line != null && (line.Label ?? "").StartsWith("Bạn", StringComparison.Ordinal));
                    string title = first == null ? "Cuộc trò chuyện" : Regex.Replace(first.Text ?? "", @"\s+", " ").Trim();
                    if (title.Length > 45) title = title.Substring(0, 45) + "…";
                    list.Items.Add(session.UpdatedUtc.ToLocalTime().ToString("dd/MM HH:mm") + " · " + title);
                }
                layout.Controls.Add(list, 0, 1);
                var tabs = new TabControl { Dock = DockStyle.Fill, Margin = Padding.Empty };
                var conversation = new TabPage("Cuộc trò chuyện");
                var operations = new TabPage("Thao tác");
                var conversationText = Reader(false, "Cuộc trò chuyện đã lưu");
                var operationText = Reader(false, "Nhật ký thao tác");
                conversation.Controls.Add(conversationText);
                operations.Controls.Add(operationText);
                tabs.TabPages.Add(conversation);
                tabs.TabPages.Add(operations);
                layout.Controls.Add(tabs, 1, 1);

                var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
                var resume = Action("Tiếp tục chat", Coral, Ink, 132);
                resume.DialogResult = DialogResult.OK;
                var close = Action("Đóng", Line, Ink, 75);
                close.DialogResult = DialogResult.Cancel;
                close.Margin = new Padding(0, 0, 9, 0);
                var delete = Action("Xóa cuộc trò chuyện", Paper, Error, 160);
                delete.Margin = new Padding(0, 0, 12, 0);
                footer.Controls.Add(resume);
                footer.Controls.Add(close);
                footer.Controls.Add(delete);
                layout.Controls.Add(footer, 0, 2);
                layout.SetColumnSpan(footer, 2);
                dialog.Controls.Add(layout);
                dialog.CancelButton = close;
                Action render = () =>
                {
                    int at = list.SelectedIndex;
                    resume.Enabled = at >= 0;
                    delete.Enabled = at >= 0;
                    if (at < 0)
                    {
                        location.Text = historyError ?? "";
                        conversationText.Text = "Chưa có cuộc trò chuyện đã lưu.";
                        operationText.Text = "Chưa có thao tác.";
                        return;
                    }
                    var session = sessions[at];
                    location.Text = session.WorkspaceRoot ?? "Chưa mở thư mục";
                    conversationText.Text = String.Join("\r\n\r\n", (session.Lines ?? new List<ChatLine>())
                        .Where(line => line != null).Select(line => line.Label + "\r\n" + line.Text));
                    var events = (session.Operations ?? new List<ChatOperation>()).Where(item => item != null).ToList();
                    operationText.Text = events.Count == 0 ? "Cuộc trò chuyện này chưa có thao tác đã thực hiện." :
                        String.Join("\r\n\r\n", events.AsEnumerable().Reverse().Select(item => FormatOperation(item, Int32.MaxValue)));
                };
                delete.Click += (sender, args) =>
                {
                    int at = list.SelectedIndex;
                    if (at < 0) return;
                    if (MessageBox.Show(dialog, "Xóa cuộc trò chuyện đã chọn và nhật ký thao tác của nó khỏi lịch sử Robo?",
                        "Xóa cuộc trò chuyện", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                    try { DeleteConversation(sessions[at]); }
                    catch (IOException ex)
                    {
                        MessageBox.Show(dialog, "Chưa xóa xong cuộc trò chuyện. " + ex.Message,
                            "Lịch sử", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        MessageBox.Show(dialog, "Chưa xóa xong cuộc trò chuyện. " + ex.Message,
                            "Lịch sử", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    sessions.RemoveAt(at);
                    list.Items.RemoveAt(at);
                    if (sessions.Count > 0) list.SelectedIndex = Math.Min(at, sessions.Count - 1);
                    render();
                };
                list.SelectedIndexChanged += (sender, args) => render();
                if (sessions.Count > 0) list.SelectedIndex = 0;
                else render();
                return dialog.ShowDialog(this) == DialogResult.OK && list.SelectedIndex >= 0 ? sessions[list.SelectedIndex] : null;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TramMa
{
    public sealed partial class MainWindow
    {
        async Task SendPcTask(string question)
        {
            if (ExplainPreviousPcTask(question)) return;
            var earlierRequests = activeChat == null ? new List<string>() : activeChat.Lines.AsEnumerable().Reverse()
                .Where(line => line != null && line.Label == "Bạn · Tác vụ PC" && !String.IsNullOrWhiteSpace(line.Text))
                .Take(4).Select(line => line.Text).Reverse().ToList();
            var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            request = cancellation;
            prompt.Clear();
            AddChat("Bạn · Tác vụ PC", question, Forest);
            SetStatus("Đang chuẩn bị các bước thực hiện…");
            UpdateControls();
            PcRunResult result = null;
            try
            {
                var current = workspace;
                var steps = await Task.Run(() => PcTasks.PrepareBatchRequest(question, current, earlierRequests), cancellation.Token);
                if (IsDisposed) return;
                if (steps == null)
                {
                    PcPlan plan = PcTasks.ParseChain(question);
                    if (plan == null)
                    {
                        if (models.SelectedIndex < 0) await RefreshModels(duringRequest: true);
                        if (IsDisposed) return;
                        cancellation.Token.ThrowIfCancellationRequested();
                        var model = models.SelectedItem as string;
                        if (model != null)
                        {
                            var inventory = current == null ? null : await Task.Run(() => current.TaskInventory(), cancellation.Token);
                            plan = await ollama.PlanPcTask(model, question, cancellation.Token, inventory, RecentOperations(3), ReadWorkRules().Pc);
                        }
                    }
                    if (IsDisposed) return;
                    steps = PcTasks.Prepare(plan, current);
                }
                if (IsDisposed) return;
                cancellation.Token.ThrowIfCancellationRequested();
                if (steps.Count == 0)
                {
                    const string help = "Robo chưa lập được kế hoạch cho yêu cầu này. Bạn có thể nêu rõ tệp, thư mục và kết quả cần có.";
                    AddChat("Robo · Tác vụ PC", help, Forest);
                    SetStatus("Chưa có bước được hỗ trợ để thực hiện.");
                    return;
                }
                if (steps[0].Batch != null && steps[0].Batch.Changed == 0)
                {
                    const string unchanged = "Các tệp đã có tên theo thứ tự yêu cầu.";
                    AddChat("Robo · Tác vụ PC", unchanged, Forest);
                    SetStatus(unchanged);
                    return;
                }

                if (!ConfirmPcTask(steps))
                {
                    SetStatus("Đã hủy tác vụ.");
                    AddChat("Robo · Tác vụ PC", "Đã hủy tác vụ.", Forest);
                    return;
                }

                pcExecuting = true;
                SetStatus("Đang thực thi tác vụ đã duyệt…");
                UpdateControls();
                result = await Task.Run(() => PcTasks.Execute(steps, current));
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                string message = cancellation.IsCancellationRequested ? "Đã dừng chuẩn bị tác vụ." : ex.Message;
                AddChat("Robo · Tác vụ PC", message, Error);
                SetStatus(message, true);
            }
            finally
            {
                pcExecuting = false;
                request = null;
                cancellation.Dispose();
                if (!IsDisposed) UpdateControls();
            }

            if (result == null || IsDisposed) return;
            string confirmation = "Đã thực hiện " + result.Completed.Count + " bước.";
            if (result.Completed.Count > 0)
                confirmation += "\n\n" + String.Join("\n\n", result.Completed.Select((step, index) => (index + 1) + ". " + step));
            if (result.Error != null) confirmation += "\n\n" + result.Error;
            RecordOperation(confirmation, result.Error != null);
            AddChat("Robo · Tác vụ PC", confirmation, result.Error == null ? Forest : Error);
            if (workspace != null && result.Completed.Count > 0) await Scan();
            if (!IsDisposed) SetStatus(result.Error ?? "Đã thực thi tác vụ.", result.Error != null);
        }

        bool ExplainPreviousPcTask(string question)
        {
            if (!Regex.IsMatch(PcRequest.Normalize(question),
                @"\A(?:la sao|nghia la sao|sao vay|tai sao(?: vay| lai vay)?|loi gi|loi gi vay|bi gi vay)\z"))
                return false;
            var previous = activeChat == null ? null : activeChat.Lines.LastOrDefault(line =>
                line != null && line.Label == "Robo · Tác vụ PC");
            string explanation = "Bạn có thể nêu tác vụ cụ thể để Robo chuẩn bị các bước.";
            if (previous != null)
            {
                if (previous.Text == "Đã hủy tác vụ.")
                    explanation = "Cửa sổ duyệt đã đóng ở lượt trước. Tác vụ đó chưa chạy. Gửi lại yêu cầu, xem danh sách rồi bấm Thực thi nếu đúng.";
                else if ((previous.Text ?? "").Contains("Nhập phần tên đứng trước số"))
                    explanation = "Lượt trước Robo chưa tách được mẫu tên. Bạn có thể nhập Ảnh cưới n, Ảnh cưới (n) hoặc Ảnh cưới {n}, kèm đường dẫn thư mục.";
                else
                    explanation = "Kết quả của tác vụ trước\n\n" + previous.Text;
            }
            prompt.Clear();
            AddChat("Bạn", question, Forest);
            AddChat("Robo · Giải thích", explanation, Forest);
            SetStatus("Đã giải thích tác vụ trước.");
            return true;
        }

        bool ConfirmPcTask(List<PcStep> steps)
        {
            using (var dialog = new Form {
                Text = "Robo · Duyệt tác vụ PC", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(650, 400), MinimumSize = new Size(480, 320), ShowInTaskbar = false,
                MinimizeBox = false, MaximizeBox = false, BackColor = Paper, Font = Font
            })
            {
                var batchStep = steps.Count == 1 && steps[0].Batch != null ? steps[0] : null;
                int contentRow = batchStep == null ? 1 : 2;
                var layout = Grid(1, contentRow + 2, Paper);
                layout.Padding = new Padding(20, 12, 20, 12);
                if (batchStep == null) Rows(layout, 44, 0, 50);
                else Rows(layout, 44, 42, 0, 50);
                layout.Controls.Add(TextLabel("Kiểm tra các bước trước khi thực thi", 15, Ink, true), 0, 0);
                var description = new TextBox {
                    Multiline = true, ReadOnly = true, BackColor = White, ForeColor = Ink, ScrollBars = ScrollBars.Vertical,
                    Dock = DockStyle.Fill, Margin = Padding.Empty,
                    Text = String.Join("\r\n\r\n", steps.Select((step, index) =>
                        (index + 1) + ". " + (step.Batch == null ? step.Description : step.Batch.Preview).Replace("\n", "\r\n")))
                };
                layout.Controls.Add(description, 0, contentRow);
                var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 9, 0, 0) };
                var run = Action("Thực thi", Coral, Ink, 112);
                run.DialogResult = DialogResult.OK;
                var cancel = Action("Hủy", Line, Ink, 82);
                cancel.DialogResult = DialogResult.Cancel;
                cancel.Margin = new Padding(0, 0, 9, 0);
                controls.Controls.Add(run);
                controls.Controls.Add(cancel);
                layout.Controls.Add(controls, 0, contentRow + 1);
                if (batchStep != null)
                {
                    var originalPlan = batchStep.Batch;
                    var inputRow = Grid(2, 1, Paper);
                    inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 149));
                    inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                    inputRow.Controls.Add(TextLabel("Tiền tố tên mới", 10, Ink, true), 0, 0);
                    var prefix = new TextBox {
                        Text = originalPlan.Prefix, Dock = DockStyle.Top, Margin = new Padding(0, 7, 0, 0),
                        AccessibleName = "Tiền tố tên mới"
                    };
                    inputRow.Controls.Add(prefix, 1, 0);
                    layout.Controls.Add(inputRow, 0, 1);
                    prefix.TextChanged += (sender, args) =>
                    {
                        run.Enabled = false;
                        try
                        {
                            batchStep.Batch = originalPlan.WithPrefix(workspace, prefix.Text);
                            batchStep.Description = batchStep.Batch.Summary;
                            description.Text = batchStep.Batch.Preview.Replace("\n", "\r\n");
                            run.Enabled = batchStep.Batch.Changed > 0;
                        }
                        catch (IOException ex) { description.Text = ex.Message; }
                        catch (UnauthorizedAccessException ex) { description.Text = ex.Message; }
                    };
                }
                dialog.Controls.Add(layout);
                dialog.CancelButton = cancel;
                dialog.ActiveControl = cancel;
                return dialog.ShowDialog(this) == DialogResult.OK;
            }
        }
    }
}

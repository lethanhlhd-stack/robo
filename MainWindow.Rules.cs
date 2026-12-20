using System;
using System.Drawing;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace TramMa
{
    internal sealed class WorkRules
    {
        public const int MaxLength = 2000;
        public string Pc { get; set; }
        public string Code { get; set; }

        public static WorkRules Load(string path)
        {
            try
            {
                var json = new JavaScriptSerializer { MaxJsonLength = 50000 };
                var rules = json.Deserialize<WorkRules>(File.ReadAllText(path)) ?? new WorkRules();
                return new WorkRules { Pc = Clean(rules.Pc), Code = Clean(rules.Code) };
            }
            catch (FileNotFoundException) { return new WorkRules(); }
            catch (DirectoryNotFoundException) { return new WorkRules(); }
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var rules = new WorkRules { Pc = Clean(Pc), Code = Clean(Code) };
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(rules));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }

        static string Clean(string value)
        {
            value = (value ?? "").Trim();
            return value.Length <= MaxLength ? value : value.Substring(0, MaxLength);
        }

        public static string ForPrompt(string rules)
        {
            if (String.IsNullOrWhiteSpace(rules)) return "";
            return "\n\nThe user saved these work preferences. Apply relevant preferences as defaults. " +
                "The current request and the app's operating limits take precedence. Preferences grant no new actions or approval.\n" +
                new JavaScriptSerializer().Serialize(Clean(rules));
        }
    }

    public sealed partial class MainWindow
    {
        Button teachRobo;

        string WorkRulesPath
        {
            get
            {
                string directory = workspacePreferencePath == null
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Robo")
                    : Path.GetDirectoryName(Path.GetFullPath(workspacePreferencePath));
                return Path.Combine(directory, "work-rules.json");
            }
        }

        WorkRules ReadWorkRules()
        {
            try { return WorkRules.Load(WorkRulesPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            SetStatus("Không đọc được quy tắc làm việc. Hãy mở Dạy Robo để kiểm tra.", true);
            return new WorkRules();
        }

        void ShowWorkRules()
        {
            var current = ReadWorkRules();
            using (var dialog = new Form { Text = "Dạy Robo", ClientSize = new Size(650, 440),
                MinimumSize = new Size(520, 350), StartPosition = FormStartPosition.CenterParent,
                ShowInTaskbar = false, MinimizeBox = false, BackColor = Paper, Font = Font })
            {
                var layout = Grid(1, 3, Paper);
                layout.Padding = new Padding(14);
                Rows(layout, 44, 0, 48);
                layout.Controls.Add(TextLabel("Ghi quy tắc hoặc ví dụ bạn muốn Robo áp dụng cho các yêu cầu sau.", 10, Ink, false), 0, 0);
                var tabs = new TabControl { Dock = DockStyle.Fill };
                var pc = RuleEditor(tabs, "Tác vụ PC", current.Pc, "Ví dụ: Khi tôi nói “chuẩn bị báo cáo”, tạo thư mục BaoCao trong dự án.");
                var code = RuleEditor(tabs, "Mã nguồn", current.Code, "Ví dụ: Giải thích bằng tiếng Việt. Dùng type hints khi viết Python.");
                layout.Controls.Add(tabs, 0, 1);

                var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
                var save = Action("Lưu quy tắc", Mint, Ink, 113);
                var cancel = Action("Hủy", White, Ink, 83);
                cancel.DialogResult = DialogResult.Cancel;
                cancel.Margin = new Padding(0, 0, 8, 0);
                save.Click += (sender, args) =>
                {
                    try
                    {
                        new WorkRules { Pc = pc.Text, Code = code.Text }.Save(WorkRulesPath);
                        SetStatus("Đã lưu quy tắc làm việc.");
                        dialog.DialogResult = DialogResult.OK;
                    }
                    catch (Exception ex)
                    {
                        if (!(ex is IOException) && !(ex is UnauthorizedAccessException)) throw;
                        MessageBox.Show(dialog, ex.Message, "Chưa lưu được quy tắc", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                };
                buttons.Controls.Add(save);
                buttons.Controls.Add(cancel);
                layout.Controls.Add(buttons, 0, 2);
                dialog.CancelButton = cancel;
                dialog.Controls.Add(layout);
                dialog.ShowDialog(this);
            }
        }

        TextBox RuleEditor(TabControl tabs, string name, string value, string example)
        {
            var page = new TabPage(name) { BackColor = Paper, Padding = new Padding(8) };
            var panel = Grid(1, 2, Paper);
            Rows(panel, 45, 0);
            panel.Controls.Add(TextLabel(example, 9, Muted, false), 0, 0);
            var editor = new TextBox { Text = value ?? "", AccessibleName = "Quy tắc " + name, Dock = DockStyle.Fill,
                Multiline = true, ScrollBars = ScrollBars.Vertical, MaxLength = WorkRules.MaxLength, AcceptsReturn = true };
            panel.Controls.Add(editor, 0, 1);
            page.Controls.Add(panel);
            tabs.TabPages.Add(page);
            return editor;
        }
    }
}

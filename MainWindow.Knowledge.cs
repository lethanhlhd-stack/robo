using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TramMa
{
    public sealed partial class MainWindow
    {
        Button knowledgeButton;

        KnowledgeStore Knowledge()
        {
            string directory = workspacePreferencePath == null
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Robo")
                : Path.GetDirectoryName(Path.GetFullPath(workspacePreferencePath));
            return new KnowledgeStore(Path.Combine(directory, "knowledge"));
        }

        void ShowGlossary(DocumentGlossary initial)
        {
            using (var window = new Form { Text = "Kiến thức · Từ điển", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(760, 490), ShowInTaskbar = false, MinimizeBox = false,
                MinimumSize = new Size(520, 350), BackColor = Paper, ForeColor = Ink, Font = Font })
            {
                var catalog = DocumentGlossary.Catalog.Value;
                var store = Knowledge();
                var panel = Grid(1, 3, Paper);
                panel.Padding = new Padding(14);
                Rows(panel, 46, 0, 46);
                var tools = Grid(2, 1, Paper);
                tools.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 213));
                tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var dictionary = Selector("Bộ từ điển", 202);
                dictionary.Margin = Padding.Empty;
                dictionary.Anchor = AnchorStyles.Left;
                foreach (var glossary in catalog) dictionary.Items.Add(glossary.Name);
                dictionary.SelectedIndex = initial == null ? 0 : catalog.IndexOf(initial);
                tools.Controls.Add(dictionary, 0, 0);
                var query = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right,
                    AccessibleName = "Tìm từ Anh–Việt", Margin = Padding.Empty };
                Cue(query, "Tìm bằng tiếng Anh hoặc tiếng Việt…");
                tools.Controls.Add(query, 1, 0);
                panel.Controls.Add(tools, 0, 0);

                var list = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
                    AllowUserToDeleteRows = false, RowHeadersVisible = false, BackgroundColor = White, BorderStyle = BorderStyle.None,
                    AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
                    SelectionMode = DataGridViewSelectionMode.FullRowSelect, AccessibleName = "Mục từ Anh–Việt", MultiSelect = false };
                list.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
                list.AlternatingRowsDefaultCellStyle.BackColor = Paper;
                list.Columns.Add("English", "Tiếng Anh (A–Z)");
                list.Columns.Add("Vietnamese", "Tiếng Việt");
                list.Columns.Add("IPA", "Phiên âm IPA");
                list.Columns["IPA"].FillWeight = 55;
                foreach (DataGridViewColumn column in list.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
                panel.Controls.Add(list, 0, 1);

                var actions = Grid(5, 1, Paper);
                actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 91));
                actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 101));
                actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 102));
                actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 114));
                var count = TextLabel("", 9, Muted, false);
                actions.Controls.Add(count, 0, 0);
                var import = Action("Nhập tệp…", Mint, Forest, 96);
                import.Anchor = AnchorStyles.Right;
                actions.Controls.Add(import, 2, 0);
                var pronounce = Action("Đọc từ", White, Forest, 86);
                pronounce.Anchor = AnchorStyles.Right;
                actions.Controls.Add(pronounce, 1, 0);
                var edit = Action("Sửa mục từ", White, Forest, 96);
                edit.Anchor = AnchorStyles.Right;
                actions.Controls.Add(edit, 3, 0);
                var add = Action("Thêm mục từ", Accent, White, 108);
                add.Anchor = AnchorStyles.Right;
                actions.Controls.Add(add, 4, 0);
                panel.Controls.Add(actions, 0, 2);
                window.Controls.Add(panel);

                DocumentGlossary current = null;
                Func<GlossaryEntry> selected = () => list.SelectedRows.Count > 0 ? list.SelectedRows[0].Tag as GlossaryEntry : null;
                Action<string> filter = key =>
                {
                    string value = query.Text.Trim().Normalize(NormalizationForm.FormC);
                    list.Rows.Clear();
                    if (current != null)
                        foreach (var entry in current.Entries)
                            if (entry.DisplayEnglish.IndexOf(value, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                                entry.Vietnamese.IndexOf(value, StringComparison.CurrentCultureIgnoreCase) >= 0)
                            {
                                int index = list.Rows.Add(entry.DisplayEnglish, entry.Vietnamese, entry.Pronunciation);
                                list.Rows[index].Tag = entry;
                                if (entry.Key == key) list.CurrentCell = list.Rows[index].Cells[0];
                            }
                    add.Enabled = current != null;
                    import.Enabled = current != null;
                    edit.Enabled = selected() != null;
                    pronounce.Enabled = selected() != null;
                    count.Text = current == null ? "Không đọc được từ điển" : list.Rows.Count + " / " + current.Entries.Count + " mục từ";
                };
                Action<string> reload = key =>
                {
                    try { current = store.Read(catalog[dictionary.SelectedIndex]); }
                    catch (Exception ex)
                    {
                        current = null;
                        MessageBox.Show(window, ex.Message, window.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    filter(key);
                };
                Action<GlossaryEntry> save = previous =>
                {
                    string key = EditKnowledgeEntry(window, store, catalog[dictionary.SelectedIndex], previous);
                    if (key == null) return;
                    query.Clear();
                    reload(key);
                };
                dictionary.SelectedIndexChanged += (sender, args) => { query.Clear(); reload(null); };
                query.TextChanged += (sender, args) => filter(null);
                list.SelectionChanged += (sender, args) => pronounce.Enabled = edit.Enabled = selected() != null;
                pronounce.Click += async (sender, args) =>
                {
                    var entry = selected();
                    if (entry == null) return;
                    pronounce.Text = "Dừng đọc";
                    await SpeakText(window, entry.English, "en");
                    if (!pronounce.IsDisposed) pronounce.Text = "Đọc từ";
                };
                import.Click += async (sender, args) =>
                {
                    var basis = catalog[dictionary.SelectedIndex];
                    int? imported = await ImportKnowledge(window, store, basis);
                    if (window.IsDisposed || !imported.HasValue) return;
                    query.Clear();
                    reload(null);
                };
                list.CellDoubleClick += (sender, args) => { if (args.RowIndex >= 0 && selected() != null) save(selected()); };
                add.Click += (sender, args) => save(null);
                edit.Click += (sender, args) => { var entry = selected(); if (entry != null) save(entry); };
                window.Shown += (sender, args) => reload(null);
                window.ActiveControl = query;
                window.ShowDialog(this);
            }
        }

        async Task<int?> ImportKnowledge(Form owner, KnowledgeStore store, DocumentGlossary basis)
        {
            string path;
            using (var picker = new OpenFileDialog { Title = "Nhập từ vào " + basis.Name,
                Filter = "Tệp từ vựng hoặc ảnh|*.csv;*.tsv;*.txt;*.png;*.jpg;*.jpeg;*.bmp",
                CheckFileExists = true, RestoreDirectory = true })
            {
                if (picker.ShowDialog(owner) != DialogResult.OK) return null;
                path = picker.FileName;
            }
            bool image = GlossaryImport.IsImage(path);
            try
            {
                var reading = new Form { Text = image ? "Đang nhận dạng ảnh…" : "Đang đọc tệp…",
                    StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(290, 73),
                    FormBorderStyle = FormBorderStyle.FixedDialog, ControlBox = false, ShowInTaskbar = false };
                using (reading)
                {
                    var progress = new ProgressBar { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee };
                    reading.Controls.Add(progress);
                    owner.Enabled = false;
                    List<string[]> rows;
                    try
                    {
                        reading.Show(owner);
                        rows = image ? await GlossaryImport.FromImage(path) :
                            await Task.Run(() => GlossaryImport.FromText(path));
                    }
                    finally
                    {
                        owner.Enabled = true;
                        reading.Close();
                    }
                    return PreviewKnowledgeImport(owner, store, basis, rows, image);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, ex.Message, "Nhập từ", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
        }

        int? PreviewKnowledgeImport(Form owner, KnowledgeStore store, DocumentGlossary basis, List<string[]> data, bool image)
        {
            int? added = null;
            using (var window = new Form { Text = "Nhập từ · " + basis.Name, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(750, 480), MinimumSize = new Size(520, 340), ShowInTaskbar = false,
                BackColor = Paper, ForeColor = Ink, Font = Font })
            {
                var panel = Grid(1, 3, Paper);
                panel.Padding = new Padding(12);
                Rows(panel, 48, 0, 44);
                var note = TextLabel(image ?
                    "Kiểm tra lại chữ và dấu tiếng Việt nhận dạng từ ảnh. Sửa hoặc bỏ chọn dòng trước khi lưu." :
                    "Kiểm tra danh sách trước khi lưu. Robo bỏ qua từ tiếng Anh đã có.", 10, Muted, false);
                panel.Controls.Add(note, 0, 0);
                var list = new DataGridView { Dock = DockStyle.Fill, AllowUserToAddRows = true, AllowUserToDeleteRows = true,
                    RowHeadersVisible = false, BackgroundColor = White, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
                int use = list.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Use", HeaderText = "Nhập", FillWeight = 28 });
                list.Columns.Add("English", "Tiếng Anh");
                list.Columns.Add("Vietnamese", "Tiếng Việt");
                list.Columns.Add("IPA", "Phiên âm IPA");
                list.DefaultValuesNeeded += (sender, args) => args.Row.Cells[use].Value = true;
                foreach (var row in data)
                    list.Rows.Add(row[0].Length > 0 && row[1].Length > 0, row[0], row[1], row[2]);
                panel.Controls.Add(list, 0, 1);
                var actions = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
                var save = Action("Lưu vào từ điển", Accent, White, 140);
                var cancel = Action("Hủy", White, Forest, 75);
                cancel.DialogResult = DialogResult.Cancel;
                actions.Controls.Add(save);
                actions.Controls.Add(cancel);
                panel.Controls.Add(actions, 0, 2);
                window.Controls.Add(panel);
                window.CancelButton = cancel;
                save.Click += (sender, args) =>
                {
                    list.EndEdit();
                    var items = list.Rows.Cast<DataGridViewRow>()
                        .Where(row => !row.IsNewRow && true.Equals(row.Cells[0].Value))
                        .Select(row => new[] { Convert.ToString(row.Cells[1].Value), Convert.ToString(row.Cells[2].Value),
                            Convert.ToString(row.Cells[3].Value) }).ToList();
                    try
                    {
                        if (items.Count == 0) throw new IOException("Đánh dấu ít nhất một dòng cần nhập.");
                        added = store.Import(basis, items);
                        MessageBox.Show(window, "Đã thêm " + added + " mục. Bỏ qua " + (items.Count - added.Value) +
                            " mục trùng.", "Nhập từ", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        window.DialogResult = DialogResult.OK;
                    }
                    catch (Exception ex) { MessageBox.Show(window, ex.Message, "Nhập từ", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                };
                window.ShowDialog(owner);
            }
            return added;
        }

        string EditKnowledgeEntry(Form owner, KnowledgeStore store, DocumentGlossary basis, GlossaryEntry previous)
        {
            string key = null;
            using (var window = new Form { Text = previous == null ? "Thêm mục từ" : "Sửa mục từ",
                StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(550, 242),
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
                BackColor = Paper, ForeColor = Ink, Font = Font })
            {
                var panel = Grid(1, 8, Paper);
                panel.Padding = new Padding(14);
                Rows(panel, 22, 30, 22, 30, 22, 30, 0, 38);
                var labels = new[] { "Tiếng Anh · dùng | giữa các biến thể", "Nghĩa tiếng Việt", "Phiên âm IPA · tùy chọn" };
                var limits = new[] { 220, 400, 180 };
                var values = previous == null ? new[] { "", "", "" } :
                    new[] { String.Join("|", previous.EnglishTerms), previous.Vietnamese, previous.Pronunciation };
                var fields = new TextBox[labels.Length];
                for (int i = 0; i < fields.Length; i++)
                {
                    panel.Controls.Add(TextLabel(labels[i], 9, Muted, true), 0, i * 2);
                    fields[i] = new TextBox { Dock = DockStyle.Fill, Margin = Padding.Empty, Text = values[i],
                        AccessibleName = labels[i], MaxLength = limits[i] };
                    panel.Controls.Add(fields[i], 0, i * 2 + 1);
                }
                var actions = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Dock = DockStyle.Fill };
                var save = Action("Lưu", Accent, White, 90);
                var cancel = Action("Hủy", White, Forest, 82);
                cancel.DialogResult = DialogResult.Cancel;
                actions.Controls.Add(save);
                actions.Controls.Add(cancel);
                panel.Controls.Add(actions, 0, 7);
                window.Controls.Add(panel);
                window.CancelButton = cancel;
                window.AcceptButton = save;
                save.Click += (sender, args) =>
                {
                    try
                    {
                        key = store.Save(basis, previous, fields[0].Text, fields[1].Text, fields[2].Text);
                        window.DialogResult = DialogResult.OK;
                    }
                    catch (Exception ex) { MessageBox.Show(window, ex.Message, window.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                };
                window.ActiveControl = fields[0];
                window.ShowDialog(owner);
            }
            return key;
        }
    }
}

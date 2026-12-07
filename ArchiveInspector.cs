using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ArchiveInspector
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    internal sealed class ScanResult
    {
        public string Shortcut, Target, Missing, Error, NonstandardReason;
        public DateTime Created;
        public bool IsShortcut = true;
    }

    internal sealed class InspectionSource
    {
        public string Path;
        public bool IsShortcut;
        public override string ToString() { return (IsShortcut ? "[快捷方式] " : "[文件夹] ") + Path; }
    }

    internal sealed class WhitelistEntry
    {
        public string Shortcut, Category;
    }

    internal sealed class WhitelistStore
    {
        private readonly string path;
        private HashSet<string> entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public WhitelistStore(string path)
        {
            this.path = path;
            if (!File.Exists(path)) return;
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                string[] parts = line.Split(new[] { '\t' }, 2);
                if (parts.Length != 2) continue;
                try { entries.Add(Key(Encoding.UTF8.GetString(Convert.FromBase64String(parts[0])), parts[1])); }
                catch (FormatException) { }
            }
        }

        private static string Key(string shortcut, string category) { return shortcut + "\t" + category; }

        public bool Contains(string shortcut, string category) { return entries.Contains(Key(shortcut, category)); }

        public WhitelistEntry[] All()
        {
            return entries.Select(value =>
            {
                int split = value.LastIndexOf('\t');
                return new WhitelistEntry { Shortcut = value.Substring(0, split), Category = value.Substring(split + 1) };
            }).OrderBy(x => x.Shortcut, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Category).ToArray();
        }

        public void Add(string shortcut, IEnumerable<string> categories)
        {
            var next = new HashSet<string>(entries, StringComparer.OrdinalIgnoreCase);
            foreach (string category in categories) next.Add(Key(shortcut, category));
            Save(next);
            entries = next;
        }

        public void Remove(IEnumerable<WhitelistEntry> removed)
        {
            var next = new HashSet<string>(entries, StringComparer.OrdinalIgnoreCase);
            foreach (WhitelistEntry item in removed) next.Remove(Key(item.Shortcut, item.Category));
            Save(next);
            entries = next;
        }

        public ScanResult Visible(ScanResult result)
        {
            if (result == null || !string.IsNullOrEmpty(result.Error) || !string.IsNullOrEmpty(result.NonstandardReason) || string.IsNullOrEmpty(result.Missing)) return result;
            string[] remaining = result.Missing.Split(new[] { '、' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(category => !Contains(result.Shortcut, category)).ToArray();
            if (remaining.Length == 0) return null;
            return new ScanResult { Shortcut = result.Shortcut, Target = result.Target, Missing = string.Join("、", remaining), Error = result.Error, NonstandardReason = result.NonstandardReason, Created = result.Created, IsShortcut = result.IsShortcut };
        }

        private void Save(HashSet<string> values)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".tmp";
            string[] lines = values.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Select(value =>
            {
                int split = value.LastIndexOf('\t');
                string shortcut = value.Substring(0, split);
                string category = value.Substring(split + 1);
                return Convert.ToBase64String(Encoding.UTF8.GetBytes(shortcut)) + "\t" + category;
            }).ToArray();
            try
            {
                File.WriteAllLines(temporary, lines, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    internal sealed class MainForm : Form
    {
        private readonly List<InspectionSource> sources = new List<InspectionSource>();
        private readonly ListBox input = new ListBox();
        private readonly DataGridView grid = new DataGridView();
        private readonly DataGridView unreadableGrid = new DataGridView();
        private readonly DataGridView nonstandardGrid = new DataGridView();
        private readonly TabControl resultTabs = new TabControl();
        private readonly TabPage missingTab = new TabPage("缺少内容（0）");
        private readonly TabPage unreadableTab = new TabPage("无法读取（0）");
        private readonly TabPage nonstandardTab = new TabPage("非标准文件夹（0）");
        private readonly Label status = new Label();
        private readonly CheckBox demand = new CheckBox { Text = "需求", Checked = true, AutoSize = true };
        private readonly CheckBox output = new CheckBox { Text = "输出成品", Checked = true, AutoSize = true };
        private readonly CheckBox material = new CheckBox { Text = "原始素材", Checked = true, AutoSize = true };
        private readonly CheckBox project = new CheckBox { Text = "工程文件", Checked = true, AutoSize = true };
        private readonly CheckBox preparation = new CheckBox { Text = "其他筹备资料", AutoSize = true };
        private readonly CheckBox materialLink = new CheckBox { Text = "有效的素材快捷方式算作素材", Checked = true, AutoSize = true };
        private readonly Button scanButton = new Button { Text = "开始检测", Width = 105 };
        private readonly Button cancelButton = new Button { Text = "取消", Width = 75, Enabled = false };
        private readonly WhitelistStore whitelist = new WhitelistStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "归档内容检测", "白名单.txt"));
        private readonly Dictionary<string, ScanResult> lastScanned = new Dictionary<string, ScanResult>(StringComparer.OrdinalIgnoreCase);
        private CancellationTokenSource cancellation;
        private bool updatingTarget;

        public MainForm()
        {
            Text = "归档内容检测";
            Width = 1250;
            Height = 760;
            MinimumSize = new Size(900, 560);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9F);
            AllowDrop = true;
            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;

            var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
            main.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
            main.RowStyles.Add(new RowStyle(SizeType.Absolute, 99));
            main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            main.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            Controls.Add(main);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true };
            actions.Controls.Add(MakeButton("添加快捷方式", AddFiles, 118));
            actions.Controls.Add(MakeButton("导入快捷方式文件夹", AddFolder, 150));
            actions.Controls.Add(MakeButton("添加检测文件夹", AddDirectFolder, 120));
            actions.Controls.Add(MakeButton("移除选中", RemoveSelected, 90));
            actions.Controls.Add(MakeButton("清空列表", delegate { sources.Clear(); lastScanned.Clear(); RefreshInput(); RefreshResults(); }, 90));
            actions.Controls.Add(scanButton);
            actions.Controls.Add(cancelButton);
            actions.Controls.Add(MakeButton("修改目标地址", EditSelectedTarget, 105));
            actions.Controls.Add(MakeButton("复制目标地址", CopySelectedTarget, 105));
            actions.Controls.Add(MakeButton("导出结果 CSV", ExportCsv, 115));
            scanButton.Click += async (s, e) => await StartScan();
            cancelButton.Click += (s, e) => { if (cancellation != null) cancellation.Cancel(); };
            main.Controls.Add(actions, 0, 0);

            var checks = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            var line1 = new FlowLayoutPanel { Width = 1160, Height = 32, WrapContents = false };
            line1.Controls.Add(new Label { Text = "检测项目：", AutoSize = true, Margin = new Padding(0, 5, 10, 0) });
            foreach (var box in new[] { demand, output, material, project, preparation }) { box.Margin = new Padding(0, 4, 22, 0); line1.Controls.Add(box); }
            checks.Controls.Add(line1);
            var line2 = new FlowLayoutPanel { Width = 1160, Height = 30, WrapContents = false };
            line2.Controls.Add(materialLink);
            line2.Controls.Add(new Label { Text = "只勾选一项即可专项筛选；空目录、模板、缓存和历史文件不算有效内容。", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(22, 3, 0, 0) });
            checks.Controls.Add(line2);
            checks.Controls.Add(new Label { Text = "可批量拖入项目文件夹或 .lnk；文件夹仅按地址检测。右键缺项可加入白名单。", AutoSize = true, ForeColor = Color.DimGray });
            main.Controls.Add(checks, 0, 1);

            var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 340 };
            var left = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            left.Controls.Add(new Label { Text = "待检测项目（0）", Name = "InputTitle", Dock = DockStyle.Fill, Font = new Font(Font, FontStyle.Bold) }, 0, 0);
            input.Dock = DockStyle.Fill;
            input.HorizontalScrollbar = true;
            input.SelectionMode = SelectionMode.MultiExtended;
            left.Controls.Add(input, 0, 1);
            split.Panel1.Controls.Add(left);
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var resultHeader = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            resultHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            resultHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
            resultHeader.Controls.Add(new Label { Text = "检测结果（各页按来源创建时间升序）", Dock = DockStyle.Fill, Font = new Font(Font, FontStyle.Bold) }, 0, 0);
            resultHeader.Controls.Add(MakeButton("管理白名单", ManageWhitelist, 100), 1, 0);
            right.Controls.Add(resultHeader, 0, 0);
            ConfigureGrid(grid, "缺少内容");
            ConfigureGrid(unreadableGrid, "读取失败原因");
            ConfigureGrid(nonstandardGrid, "分类原因");
            missingTab.Controls.Add(grid);
            unreadableTab.Controls.Add(unreadableGrid);
            nonstandardTab.Controls.Add(nonstandardGrid);
            resultTabs.Dock = DockStyle.Fill;
            resultTabs.TabPages.Add(missingTab);
            resultTabs.TabPages.Add(unreadableTab);
            resultTabs.TabPages.Add(nonstandardTab);
            right.Controls.Add(resultTabs, 0, 1);
            split.Panel2.Controls.Add(right);
            main.Controls.Add(split, 0, 2);
            status.Text = "添加快捷方式后开始检测。";
            status.Dock = DockStyle.Fill;
            main.Controls.Add(status, 0, 3);
            EnableDropOnChildren(this);
        }

        private void EnableDropOnChildren(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                child.AllowDrop = true;
                child.DragEnter += OnDragEnter;
                child.DragDrop += OnDragDrop;
                EnableDropOnChildren(child);
            }
        }

        private void ConfigureGrid(DataGridView results, string detailHeader)
        {
            results.Dock = DockStyle.Fill;
            results.ReadOnly = false;
            results.EditMode = DataGridViewEditMode.EditProgrammatically;
            results.AllowUserToAddRows = false;
            results.AllowUserToDeleteRows = false;
            results.RowHeadersVisible = false;
            results.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            results.MultiSelect = false;
            results.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            results.Columns.Add("created", "创建时间");
            results.Columns.Add("name", "项目");
            results.Columns.Add("missing", detailHeader);
            results.Columns.Add("state", "状态");
            results.Columns.Add("target", "目标文件夹地址");
            results.Columns[0].FillWeight = 105;
            results.Columns[1].FillWeight = 185;
            results.Columns[2].FillWeight = detailHeader == "缺少内容" ? 100 : 180;
            results.Columns[3].FillWeight = 72;
            results.Columns[4].FillWeight = 260;
            for (int i = 0; i < 4; i++) results.Columns[i].ReadOnly = true;
            results.Columns[4].ReadOnly = false;
            results.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex < 0) return;
                ScanResult selected = results.Rows[e.RowIndex].Tag as ScanResult;
                if (e.ColumnIndex == 4 && selected != null && selected.IsShortcut) BeginTargetEdit(results);
                else OpenTarget(Convert.ToString(results.Rows[e.RowIndex].Cells[4].Value));
            };
            results.CellEndEdit += async (s, e) => { if (e.ColumnIndex == 4) await SaveEditedTarget(results, e.RowIndex); };
            results.CellMouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Right && e.RowIndex >= 0)
                {
                    results.ClearSelection();
                    results.Rows[e.RowIndex].Selected = true;
                    if (e.ColumnIndex >= 0) results.CurrentCell = results.Rows[e.RowIndex].Cells[e.ColumnIndex];
                }
            };
            results.KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.C) { CopySelectedTarget(s, e); e.SuppressKeyPress = true; }
            };
            var resultMenu = new ContextMenuStrip();
            resultMenu.Items.Add("复制目标文件夹地址", null, CopySelectedTarget);
            resultMenu.Items.Add("修改快捷方式目标地址", null, EditSelectedTarget);
            resultMenu.Items.Add("复制导入地址", null, (s, e) =>
            {
                ScanResult selected = SelectedResult();
                if (selected != null) CopyAddress(selected.Shortcut);
            });
            var missingMenu = new ToolStripMenuItem("复制缺项对应目录地址");
            resultMenu.Items.Add(missingMenu);
            var whitelistMenu = new ToolStripMenuItem("将缺项加入白名单");
            resultMenu.Items.Add(whitelistMenu);
            resultMenu.Opening += (s, e) =>
            {
                ScanResult selected = SelectedResult();
                if (selected == null) { e.Cancel = true; return; }
                resultMenu.Items[0].Enabled = !string.IsNullOrWhiteSpace(selected.Target);
                resultMenu.Items[1].Enabled = selected.IsShortcut;
                missingMenu.DropDownItems.Clear();
                whitelistMenu.DropDownItems.Clear();
                string[] categories = (selected.Missing ?? "").Split(new[] { '、' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string category in categories)
                {
                    string folder = Inspector.MissingFolderPath(selected.Target, category);
                    string caption = category;
                    missingMenu.DropDownItems.Add(caption, null, (sender, args) => CopyAddress(folder));
                    whitelistMenu.DropDownItems.Add("忽略此项目的" + caption, null, (sender, args) => AddToWhitelist(selected, new[] { caption }));
                }
                missingMenu.Enabled = missingMenu.DropDownItems.Count > 0 && !string.IsNullOrWhiteSpace(selected.Target);
                if (categories.Length > 1)
                {
                    whitelistMenu.DropDownItems.Add(new ToolStripSeparator());
                    whitelistMenu.DropDownItems.Add("忽略此项目当前全部缺项", null, (sender, args) => AddToWhitelist(selected, categories));
                }
                whitelistMenu.Enabled = categories.Length > 0;
            };
            results.ContextMenuStrip = resultMenu;
        }

        private Button MakeButton(string label, EventHandler action, int width)
        {
            var button = new Button { Text = label, Width = width, Height = 30, Margin = new Padding(0, 0, 8, 0) };
            button.Click += action;
            return button;
        }

        private void AddFiles(object sender, EventArgs e)
        {
            using (var dialog = new OpenFileDialog { Title = "选择归档文件夹快捷方式", Filter = "快捷方式 (*.lnk)|*.lnk", Multiselect = true })
                if (dialog.ShowDialog(this) == DialogResult.OK) AddSources(dialog.FileNames, true);
        }

        private void AddFolder(object sender, EventArgs e)
        {
            using (var dialog = new FolderBrowserDialog { Description = "选择存放归档快捷方式的文件夹", ShowNewFolderButton = false })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    try { AddSources(Directory.GetFiles(dialog.SelectedPath, "*.lnk", SearchOption.TopDirectoryOnly), true); }
                    catch (Exception ex) { MessageBox.Show(this, ex.Message, "导入失败"); }
        }

        private void AddDirectFolder(object sender, EventArgs e)
        {
            using (var dialog = new FolderBrowserDialog { Description = "选择一个要直接检测的项目文件夹", ShowNewFolderButton = false })
                if (dialog.ShowDialog(this) == DialogResult.OK) AddSources(new[] { dialog.SelectedPath }, false);
        }

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        private void OnDragDrop(object sender, DragEventArgs e)
        {
            var dropped = (string[])e.Data.GetData(DataFormats.FileDrop);
            var links = new List<string>();
            var folders = new List<string>();
            foreach (string path in dropped)
            {
                if (File.Exists(path) && path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) links.Add(path);
                else if (Directory.Exists(path)) folders.Add(path);
            }
            AddSources(links, true);
            AddSources(folders, false);
        }

        private void AddSources(IEnumerable<string> paths, bool isShortcut)
        {
            int before = sources.Count;
            foreach (string path in paths)
            {
                bool valid = isShortcut ? File.Exists(path) && path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) : Directory.Exists(path);
                if (valid && !sources.Any(x => x.IsShortcut == isShortcut && string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase)))
                    sources.Add(new InspectionSource { Path = path, IsShortcut = isShortcut });
            }
            RefreshInput();
            status.Text = "已添加 " + (sources.Count - before) + " 项；共 " + sources.Count + " 个待检测项目。";
        }

        private void RefreshInput()
        {
            input.Items.Clear();
            foreach (InspectionSource source in sources) input.Items.Add(source);
            var title = Controls.OfType<TableLayoutPanel>().First().Controls.OfType<SplitContainer>().First().Panel1.Controls.OfType<TableLayoutPanel>().First().Controls.Find("InputTitle", true).FirstOrDefault() as Label;
            if (title != null) title.Text = "待检测项目（" + sources.Count + "）";
        }

        private void RemoveSelected(object sender, EventArgs e)
        {
            foreach (InspectionSource source in input.SelectedItems.Cast<InspectionSource>().ToArray())
            {
                sources.Remove(source);
                lastScanned.Remove(source.Path);
            }
            RefreshInput();
            RefreshResults();
        }

        private async Task StartScan()
        {
            if (sources.Count == 0) { MessageBox.Show(this, "请先添加快捷方式或项目文件夹。", "提示"); return; }
            bool[] checks = { demand.Checked, output.Checked, material.Checked, project.Checked, preparation.Checked };
            if (!checks.Any(x => x)) { MessageBox.Show(this, "请至少勾选一个检测项目。", "提示"); return; }
            bool allowLink = materialLink.Checked;
            var items = sources.ToArray();
            grid.Rows.Clear();
            unreadableGrid.Rows.Clear();
            nonstandardGrid.Rows.Clear();
            UpdateResultTabs();
            scanButton.Enabled = false;
            cancelButton.Enabled = true;
            cancellation = new CancellationTokenSource();
            CancellationToken token = cancellation.Token;
            var results = new List<ScanResult>();
            try
            {
                await Task.Run(() =>
                {
                    for (int i = 0; i < items.Length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        InspectionSource source = items[i];
                        ScanResult result = Inspector.Scan(source, checks, allowLink, token);
                        if (!string.IsNullOrEmpty(result.Missing) || !string.IsNullOrEmpty(result.Error) || !string.IsNullOrEmpty(result.NonstandardReason)) results.Add(result);
                        int count = i + 1;
                        string name = Path.GetFileName(source.Path.TrimEnd('\\'));
                        Invoke((Action)(() => status.Text = "正在检测 " + count + "/" + items.Length + "：" + name));
                    }
                }, token);
            }
            catch (OperationCanceledException) { status.Text = "已取消；显示已完成的扫描结果。"; }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "检测出错"); }
            finally
            {
                lastScanned.Clear();
                foreach (ScanResult item in results) lastScanned[item.Shortcut] = item;
                RefreshResults();
                resultTabs.SelectedTab = unreadableGrid.Rows.Count > 0 ? unreadableTab : (nonstandardGrid.Rows.Count > 0 ? nonstandardTab : missingTab);
                scanButton.Enabled = true;
                cancelButton.Enabled = false;
                cancellation.Dispose();
                cancellation = null;
                status.Text = "检测完成：" + items.Length + " 个项目，" + grid.Rows.Count + " 个缺项，" + unreadableGrid.Rows.Count + " 个无法读取，" + nonstandardGrid.Rows.Count + " 个非标准文件夹。";
            }
        }

        private DataGridView ActiveGrid()
        {
            if (resultTabs.SelectedTab == unreadableTab) return unreadableGrid;
            if (resultTabs.SelectedTab == nonstandardTab) return nonstandardGrid;
            return grid;
        }

        private void RefreshResults()
        {
            grid.Rows.Clear();
            unreadableGrid.Rows.Clear();
            nonstandardGrid.Rows.Clear();
            foreach (ScanResult raw in lastScanned.Values.OrderBy(x => x.Created).ThenBy(x => x.Shortcut, StringComparer.CurrentCultureIgnoreCase))
            {
                ScanResult visible = whitelist.Visible(raw);
                if (visible != null && (!string.IsNullOrEmpty(visible.Missing) || !string.IsNullOrEmpty(visible.Error) || !string.IsNullOrEmpty(visible.NonstandardReason))) AddResult(visible);
            }
            if (grid.Rows.Count > 1) grid.Sort(grid.Columns[0], System.ComponentModel.ListSortDirection.Ascending);
            if (unreadableGrid.Rows.Count > 1) unreadableGrid.Sort(unreadableGrid.Columns[0], System.ComponentModel.ListSortDirection.Ascending);
            if (nonstandardGrid.Rows.Count > 1) nonstandardGrid.Sort(nonstandardGrid.Columns[0], System.ComponentModel.ListSortDirection.Ascending);
            UpdateResultTabs();
        }

        private void AddToWhitelist(ScanResult selected, IEnumerable<string> categories)
        {
            if (cancellation != null || updatingTarget) { status.Text = "请等待当前操作完成。"; return; }
            string[] chosen = categories.Distinct().ToArray();
            try
            {
                whitelist.Add(selected.Shortcut, chosen);
                RefreshResults();
                resultTabs.SelectedTab = missingTab;
                status.Text = "已加入白名单：" + Path.GetFileName(selected.Shortcut) + "（" + string.Join("、", chosen) + "）。";
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "保存白名单失败"); }
        }

        private void ManageWhitelist(object sender, EventArgs e)
        {
            if (cancellation != null || updatingTarget) { status.Text = "请等待当前操作完成。"; return; }
            using (var dialog = new Form { Text = "白名单管理", Width = 850, Height = 500, StartPosition = FormStartPosition.CenterParent, Font = Font })
            {
                var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true };
                list.Columns.Add("忽略的缺项", 130);
                list.Columns.Add("导入地址", 650);
                Action refresh = () =>
                {
                    list.Items.Clear();
                    foreach (WhitelistEntry entry in whitelist.All())
                    {
                        var item = new ListViewItem(new[] { entry.Category, entry.Shortcut });
                        item.Tag = entry;
                        list.Items.Add(item);
                    }
                };
                var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft };
                var close = new Button { Text = "关闭", Width = 90, Height = 30 };
                close.Click += (s, args) => dialog.Close();
                var remove = new Button { Text = "移出白名单", Width = 110, Height = 30 };
                remove.Click += (s, args) =>
                {
                    WhitelistEntry[] chosen = list.SelectedItems.Cast<ListViewItem>().Select(x => (WhitelistEntry)x.Tag).ToArray();
                    if (chosen.Length == 0) return;
                    try
                    {
                        whitelist.Remove(chosen);
                        refresh();
                        RefreshResults();
                        status.Text = "已移出白名单 " + chosen.Length + " 项；相关缺项重新显示。";
                    }
                    catch (Exception ex) { MessageBox.Show(dialog, ex.Message, "保存白名单失败"); }
                };
                buttons.Controls.Add(close);
                buttons.Controls.Add(remove);
                dialog.Controls.Add(list);
                dialog.Controls.Add(buttons);
                refresh();
                dialog.ShowDialog(this);
            }
        }

        private void AddResult(ScanResult item)
        {
            DataGridView results = !string.IsNullOrEmpty(item.Error) ? unreadableGrid : (!string.IsNullOrEmpty(item.NonstandardReason) ? nonstandardGrid : grid);
            string state = !string.IsNullOrEmpty(item.Error) ? "无法读取" : (!string.IsNullOrEmpty(item.NonstandardReason) ? "非标准" : "缺项");
            string sourceName = (item.IsShortcut ? "[快捷方式] " : "[文件夹] ") + Path.GetFileName(item.Shortcut.TrimEnd('\\'));
            int row = results.Rows.Add(item.Created.ToString("yyyy-MM-dd HH:mm:ss"), sourceName,
                !string.IsNullOrEmpty(item.Error) ? item.Error : (!string.IsNullOrEmpty(item.NonstandardReason) ? item.NonstandardReason : item.Missing),
                state, item.Target);
            results.Rows[row].Tag = item;
            results.Rows[row].Cells[3].ToolTipText = item.Error;
            results.Rows[row].Cells[4].ReadOnly = !item.IsShortcut;
            if (!string.IsNullOrEmpty(item.Error)) results.Rows[row].DefaultCellStyle.BackColor = Color.MistyRose;
        }

        private void UpdateResultTabs()
        {
            missingTab.Text = "缺少内容（" + grid.Rows.Count + "）";
            unreadableTab.Text = "无法读取（" + unreadableGrid.Rows.Count + "）";
            nonstandardTab.Text = "非标准文件夹（" + nonstandardGrid.Rows.Count + "）";
        }

        private void EditSelectedTarget(object sender, EventArgs e) { BeginTargetEdit(ActiveGrid()); }

        private void BeginTargetEdit(DataGridView results)
        {
            if (cancellation != null || updatingTarget) { status.Text = "请等待当前操作完成。"; return; }
            if (results.CurrentRow == null) { status.Text = "请先在检测结果中选择一行。"; return; }
            ScanResult selected = results.CurrentRow.Tag as ScanResult;
            if (selected == null || !selected.IsShortcut) { status.Text = "直接导入的文件夹只按地址检测；只有快捷方式的目标地址可修改。"; return; }
            results.CurrentCell = results.CurrentRow.Cells[4];
            results.BeginEdit(true);
            status.Text = "输入正确的项目文件夹地址，按 Enter 保存到原快捷方式；按 Esc 取消。";
        }

        private async Task SaveEditedTarget(DataGridView results, int rowIndex)
        {
            if (rowIndex < 0 || rowIndex >= results.Rows.Count) return;
            DataGridViewRow row = results.Rows[rowIndex];
            ScanResult original = row.Tag as ScanResult;
            if (original == null || !original.IsShortcut) return;
            string updated = Convert.ToString(row.Cells[4].Value).Trim().Trim('"');
            if (string.Equals(updated, original.Target, StringComparison.OrdinalIgnoreCase)) return;
            if (string.IsNullOrWhiteSpace(updated)) { row.Cells[4].Value = original.Target; status.Text = "目标地址不能为空。"; return; }
            updatingTarget = true;
            scanButton.Enabled = false;
            status.Text = "正在更新快捷方式并重新检测：" + Path.GetFileName(original.Shortcut);
            try
            {
                bool[] checks = { demand.Checked, output.Checked, material.Checked, project.Checked, preparation.Checked };
                bool allowLink = materialLink.Checked;
                ScanResult refreshed = await Task.Run(() =>
                {
                    Inspector.UpdateShortcutTarget(original.Shortcut, updated);
                    return Inspector.Scan(original.Shortcut, checks, allowLink, CancellationToken.None);
                });
                lastScanned[refreshed.Shortcut] = refreshed;
                RefreshResults();
                ScanResult visible = whitelist.Visible(refreshed);
                if (visible != null && (!string.IsNullOrEmpty(visible.Error) || !string.IsNullOrEmpty(visible.Missing) || !string.IsNullOrEmpty(visible.NonstandardReason)))
                    resultTabs.SelectedTab = !string.IsNullOrEmpty(visible.Error) ? unreadableTab : (!string.IsNullOrEmpty(visible.NonstandardReason) ? nonstandardTab : missingTab);
                status.Text = !string.IsNullOrEmpty(refreshed.Error) ? "地址已保存，但目标仍无法读取：" + refreshed.Error
                    : (!string.IsNullOrEmpty(refreshed.NonstandardReason) ? "地址已保存，目标被归为非标准文件夹：" + refreshed.NonstandardReason
                    : (string.IsNullOrEmpty(refreshed.Missing) ? "地址已保存，重新检测后归档齐全。" : "地址已保存，仍缺少：" + refreshed.Missing));
            }
            catch (Exception ex)
            {
                if (row.DataGridView == results) row.Cells[4].Value = original.Target;
                MessageBox.Show(this, ex.Message, "修改快捷方式失败");
                status.Text = "修改未完成，原目标地址仍保留在结果中。";
            }
            finally { updatingTarget = false; scanButton.Enabled = true; }
        }

        private void OpenTarget(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return;
            try { Process.Start("explorer.exe", "\"" + target + "\""); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "打开失败"); }
        }

        private ScanResult SelectedResult()
        {
            DataGridView results = ActiveGrid();
            return results.CurrentRow == null ? null : results.CurrentRow.Tag as ScanResult;
        }

        private void CopySelectedTarget(object sender, EventArgs e)
        {
            ScanResult selected = SelectedResult();
            if (selected == null) { status.Text = "请先在检测结果中选择一行。"; return; }
            CopyAddress(selected.Target);
        }

        private void CopyAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address)) { status.Text = "该结果没有可复制的地址。"; return; }
            try { Clipboard.SetText(address); status.Text = "已复制地址：" + address; }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "复制失败"); }
        }

        private void ExportCsv(object sender, EventArgs e)
        {
            if (grid.Rows.Count + unreadableGrid.Rows.Count + nonstandardGrid.Rows.Count == 0) { MessageBox.Show(this, "当前没有可导出的结果。", "提示"); return; }
            using (var dialog = new SaveFileDialog { Filter = "CSV 文件 (*.csv)|*.csv", FileName = "归档检测结果_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                using (var writer = new StreamWriter(dialog.FileName, false, new UTF8Encoding(true)))
                {
                    writer.WriteLine("创建时间,来源类型,项目,缺少内容,状态,目标文件夹,导入地址,分类或错误说明");
                    foreach (DataGridViewRow row in grid.Rows.Cast<DataGridViewRow>().Concat(unreadableGrid.Rows.Cast<DataGridViewRow>()).Concat(nonstandardGrid.Rows.Cast<DataGridViewRow>()).OrderBy(x => ((ScanResult)x.Tag).Created))
                    {
                        var item = (ScanResult)row.Tag;
                        string state = !string.IsNullOrEmpty(item.Error) ? "无法读取" : (!string.IsNullOrEmpty(item.NonstandardReason) ? "非标准" : "缺项");
                        writer.WriteLine(string.Join(",", new[] { item.Created.ToString("yyyy-MM-dd HH:mm:ss"), item.IsShortcut ? "快捷方式" : "文件夹", Path.GetFileName(item.Shortcut.TrimEnd('\\')), item.Missing, state, item.Target, item.Shortcut, item.Error ?? item.NonstandardReason }.Select(Csv)));
                    }
                }
                status.Text = "已导出：" + dialog.FileName;
            }
        }

        private static string Csv(string text) { return "\"" + (text ?? "").Replace("\"", "\"\"") + "\""; }
    }

    internal static class Inspector
    {
        private static readonly string[] ProjectExtensions = { ".prproj", ".aep", ".aepx", ".drp", ".veg", ".kdenlive", ".fcpbundle", ".wfp", ".mlt", ".blend", ".c4d" };
        private static readonly string[] DraftNames = { "draft_content.json", "draft_meta_info.json" };
        private static readonly string[] SkipDirectories = { "历史文件", "history", "auto-save", "autosave", ".backup", "cache", "缓存" };
        private static readonly string[] ArchiveFolders = { "筹备资料", "原始素材", "包装与图片", "AI 素材", "音频素材", "剪辑工程", "包装工程", "调色工程", "三维工程", "输出成品" };

        internal static string ClassifyNonstandard(string target, string[] rootDirectories)
        {
            int recognized = rootDirectories.Count(path => ArchiveFolders.Any(word => Path.GetFileName(path).IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0));
            string[] segments = target.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            bool demandPath = segments.Any(segment => segment.IndexOf("其他需求", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                      segment.Equals("需求文档", StringComparison.OrdinalIgnoreCase));
            bool deliveryFolder = rootDirectories.Any(path =>
            {
                string name = Path.GetFileName(path);
                return name.IndexOf("成品交付", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       name.IndexOf("成片交付", StringComparison.OrdinalIgnoreCase) >= 0;
            });
            if (recognized >= 2 || (recognized == 1 && !demandPath)) return null;
            if (demandPath || deliveryFolder) return "需求方/交付文件夹：未发现标准归档结构";
            return "无法识别归档结构：未发现标准归档文件夹";
        }

        public static void UpdateShortcutTarget(string shortcut, string target)
        {
            if (!File.Exists(shortcut) || !shortcut.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                throw new IOException("原快捷方式不存在或不是 .lnk 文件。");
            if (string.IsNullOrWhiteSpace(target) || !Path.IsPathRooted(target))
                throw new IOException("请输入完整的文件夹地址，例如 D:\\项目 或 \\\\服务器\\共享\\项目。");
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            try
            {
                dynamic link = ((dynamic)shell).CreateShortcut(shortcut);
                try
                {
                    link.TargetPath = target;
                    link.Save();
                }
                finally { if (Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link); }
            }
            finally { if (Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell); }
            string saved = ResolveShortcut(shortcut);
            if (!string.Equals(saved.TrimEnd('\\'), target.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new IOException("快捷方式保存后目标地址与输入不一致，请检查文件权限。");
        }

        public static string MissingFolderPath(string target, string category)
        {
            if (string.IsNullOrWhiteSpace(target)) return null;
            if (category == "需求") return ExistingOrExpected(ExistingOrExpected(target, "筹备资料", "01.筹备资料"), "需求", "2.需求");
            if (category == "输出成品") return ExistingOrExpected(target, "输出成品", "10.输出成品");
            if (category == "原始素材") return ExistingOrExpected(target, "原始素材", "02.原始素材");
            if (category == "工程文件") return ExistingOrExpected(target, "剪辑工程", "06.剪辑工程");
            if (category == "其他筹备资料") return ExistingOrExpected(target, "筹备资料", "01.筹备资料");
            return target;
        }

        private static string ExistingOrExpected(string parent, string keyword, string expectedName)
        {
            try
            {
                if (Directory.Exists(parent))
                {
                    string existing = Find(Directory.GetDirectories(parent), keyword);
                    if (existing != null) return existing;
                }
            }
            catch { }
            return Path.Combine(parent, expectedName);
        }

        public static ScanResult Scan(string shortcut, bool[] checks, bool allowMaterialLink, CancellationToken token)
        {
            return Scan(new InspectionSource { Path = shortcut, IsShortcut = true }, checks, allowMaterialLink, token);
        }

        public static ScanResult Scan(InspectionSource source, bool[] checks, bool allowMaterialLink, CancellationToken token)
        {
            var result = new ScanResult { Shortcut = source.Path, IsShortcut = source.IsShortcut, Created = DateTime.MinValue };
            try
            {
                try
                {
                    result.Created = source.IsShortcut
                        ? (File.Exists(source.Path) ? File.GetCreationTime(source.Path) : DateTime.MinValue)
                        : (Directory.Exists(source.Path) ? Directory.GetCreationTime(source.Path) : DateTime.MinValue);
                }
                catch { }
                result.Target = source.IsShortcut ? ResolveShortcut(source.Path) : source.Path;
                if (string.IsNullOrWhiteSpace(result.Target)) throw new IOException("没有可检测的文件夹地址。");
                FileAttributes attributes = File.GetAttributes(result.Target);
                if ((attributes & FileAttributes.Directory) == 0) throw new IOException("目标不是项目文件夹。");
                string[] roots = Directory.GetDirectories(result.Target);
                result.NonstandardReason = ClassifyNonstandard(result.Target, roots);
                if (!string.IsNullOrEmpty(result.NonstandardReason)) return result;
                string prep = Find(roots, "筹备资料");
                string raw = Find(roots, "原始素材");
                string edit = Find(roots, "剪辑工程");
                string motion = Find(roots, "包装工程");
                string grading = Find(roots, "调色工程");
                string threeD = Find(roots, "三维工程");
                string final = Find(roots, "输出成品");
                var missing = new List<string>();
                if (checks[0])
                {
                    string needs = prep == null ? null : Find(Directory.GetDirectories(prep), "需求");
                    if (needs == null || !HasFile(needs, f => IsUseful(f) && !IsShortcut(f), false, token)) missing.Add("需求");
                }
                if (checks[1] && (final == null || !HasFile(final, f => IsUseful(f) && !IsShortcut(f), true, token))) missing.Add("输出成品");
                if (checks[2] && (raw == null || !HasFile(raw, f => IsUseful(f) && (!IsShortcut(f) || (allowMaterialLink && IsValidLink(f))), false, token))) missing.Add("原始素材");
                if (checks[3] && !new[] { edit, motion, grading, threeD }.Where(p => p != null).Any(p => HasFile(p, IsProjectFile, true, token))) missing.Add("工程文件");
                if (checks[4] && (prep == null || !HasFile(prep, f => IsUseful(f) && !IsShortcut(f), false, token, "需求"))) missing.Add("其他筹备资料");
                result.Missing = string.Join("、", missing);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { result.Error = ex.Message; }
            return result;
        }

        private static string ResolveShortcut(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("快捷方式不存在。", path);
            object shell = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic link = ((dynamic)shell).CreateShortcut(path);
                try
                {
                    string target = (string)link.TargetPath;
                    if (!string.IsNullOrWhiteSpace(target)) return target;
                }
                finally { if (Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link); }
            }
            catch { /* Some network shortcuts fail in WScript but work in Explorer. */ }
            finally { if (shell != null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell); }

            object explorer = null;
            object folder = null;
            object item = null;
            object linkItem = null;
            try
            {
                explorer = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                folder = ((dynamic)explorer).NameSpace(Path.GetDirectoryName(path));
                if (folder == null) throw new IOException("无法读取快捷方式所在文件夹。");
                item = ((dynamic)folder).ParseName(Path.GetFileName(path));
                if (item == null) throw new IOException("无法读取快捷方式。");
                linkItem = ((dynamic)item).GetLink;
                string target = (string)((dynamic)linkItem).Path;
                if (string.IsNullOrWhiteSpace(target)) throw new IOException("快捷方式没有目标路径。");
                return target;
            }
            finally
            {
                foreach (object value in new[] { linkItem, item, folder, explorer })
                    if (value != null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
            }
        }

        private static string Find(IEnumerable<string> paths, string word)
        {
            return paths.FirstOrDefault(p => Path.GetFileName(p).IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static bool HasFile(string root, Func<string, bool> accept, bool skipHistory, CancellationToken token, string skipContaining = null)
        {
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                string directory = pending.Pop();
                foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    token.ThrowIfCancellationRequested();
                    FileAttributes attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        string name = Path.GetFileName(entry);
                        if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (skipHistory && SkipDirectories.Any(s => name.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                        if (skipContaining != null && name.IndexOf(skipContaining, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        pending.Push(entry);
                    }
                    else if (accept(entry)) return true;
                }
            }
            return false;
        }

        private static bool IsUseful(string path)
        {
            string name = Path.GetFileName(path);
            if (name.StartsWith("~$", StringComparison.Ordinal) || name.StartsWith(".", StringComparison.Ordinal)) return false;
            if (name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase) || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)) return false;
            if (name.IndexOf("模板", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("template", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) return false;
            return new FileInfo(path).Length > 0;
        }

        private static bool IsShortcut(string path) { return path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase); }

        private static bool IsValidLink(string path)
        {
            try
            {
                string target = ResolveShortcut(path);
                if (string.IsNullOrWhiteSpace(target)) return false;
                File.GetAttributes(target);
                return true;
            }
            catch { return false; }
        }

        private static bool IsProjectFile(string path)
        {
            if (!IsUseful(path)) return false;
            string name = Path.GetFileName(path);
            return DraftNames.Any(x => name.Equals(x, StringComparison.OrdinalIgnoreCase)) || ProjectExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        }
    }
}

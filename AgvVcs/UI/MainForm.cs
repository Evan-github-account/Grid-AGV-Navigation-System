using System.Drawing.Drawing2D;
using AgvVcs.Core;
using TaskStatus = AgvVcs.Core.TaskStatus;

namespace AgvVcs.UI;

/// <summary>Main window: map editing, simulation control, task dispatch and monitoring (replaces the original VCSApp and MapMaker).</summary>
public class MainForm : Form
{
    private World world;
    private string snapshot;
    private bool running;
    private double acc;
    private long lastLog;
    private object selected;
    private Node lastPaint;

    private readonly System.Windows.Forms.Timer timer = new() { Interval = 50 };
    private readonly MapPanel map = new();
    private readonly LegendPanel legend = new() { Dock = DockStyle.Right };
    private readonly TextBox logBox = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Bottom, Height = 170, Font = new Font("Microsoft JhengHei UI", 10) };
    private readonly ToolStripButton btnRun = new("▶ 開始");
    private readonly ToolStripLabel lblTime = new();
    private readonly TrackBar speed = new() { Minimum = 1, Maximum = 40, Value = 4, TickStyle = TickStyle.None, Width = 120 };
    private readonly ToolStripButton chkAuto = new("自動產生任務") { CheckOnClick = true };
    private readonly ToolStripButton chkPark = new("閒置自動停車") { CheckOnClick = true, Checked = true };
    private readonly ToolStripButton chkRoute = new("顯示路徑") { CheckOnClick = true, Checked = true };
    private readonly NumericUpDown newW = new() { Minimum = 4, Maximum = 80, Value = 20, Width = 50 };
    private readonly NumericUpDown newH = new() { Minimum = 4, Maximum = 60, Value = 12, Width = 50 };

    // map editing tab
    private string tool = "select";
    private readonly TextBox stName = new() { Width = 110 };
    private readonly ComboBox stFace = Combo(new[] { "上", "右", "下", "左" }, "左");
    private readonly ComboBox stLayout = Combo(new[] { "可旋轉", "不旋轉" }, "可旋轉");
    private readonly NumericUpDown stTime = new() { Minimum = 0, Maximum = 999, Value = 6, DecimalPlaces = 1, Width = 80 };
    private readonly ComboBox newFace = Combo(new[] { "上", "右", "下", "左" }, "上");
    private readonly Label lblSel = new() { AutoSize = false, Width = 400, Height = 150 };
    // task tab
    private readonly ComboBox tRack = Combo(Array.Empty<string>(), null);
    private readonly ComboBox tStation = Combo(Array.Empty<string>(), null);
    private readonly ComboBox tFace = Combo(new[] { "F1", "F2", "F3", "F4", "不指定" }, "F1");
    private readonly ComboBox tAction = Combo(new[] { "加工後自動回庫 (HookOn)", "放下後 AGV 離開 (ToIdle)", "放下並結束 (Stay)" }, "加工後自動回庫 (HookOn)", 270);
    private readonly ComboBox tPrio = Combo(Enum.GetNames<Priority>(), "Normal");
    private readonly TextBox tPtime = new() { Width = 70 };
    private readonly ComboBox tAgv = Combo(Array.Empty<string>(), null);
    private DateTime lastLists = DateTime.MinValue;
    private bool listsDirty;
    private readonly ListView taskList = MakeList(("#", 40), ("類型", 50), ("料架", 70), ("目的", 90), ("AGV", 60), ("狀態", 170));
    private readonly ListView agvList = MakeList(("AGV", 60), ("位置", 60), ("狀態", 240), ("電量", 50), ("料架", 70), ("任務", 50));
    private readonly ListView rackList = MakeList(("料架", 80), ("位置", 100), ("F1朝向", 60), ("狀態", 70));
    private readonly Dictionary<string, TextBox> paramBoxes = new();

    private static readonly Dictionary<string, Heading> HeadNames = new() { ["上"] = Heading.UP, ["右"] = Heading.RIGHT, ["下"] = Heading.DOWN, ["左"] = Heading.LEFT };

    public MainForm(string path, bool auto = false)
    {
        Text = "AGV 車隊控制系統";
        Size = new Size(1400, 880);
        WindowState = FormWindowState.Maximized;   // start maximised so the map and its labels are larger
        Font = new Font("Microsoft JhengHei UI", 10);
        StartPosition = FormStartPosition.CenterScreen;
        BuildUi();
        try { SetWorld(File.Exists(path) ? World.Load(path) : DemoMap.Create()); }
        catch (Exception e) { MessageBox.Show(e.Message, "載入失敗"); SetWorld(DemoMap.Create()); }
        timer.Tick += (_, _) => Loop();
        timer.Start();
        if (auto) { chkAuto.Checked = true; speed.Value = 12; ToggleRun(); }
    }

    // ================================================================ UI construction
    private static ComboBox Combo(string[] items, string sel, int width = 120)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width };
        c.Items.AddRange(items);
        if (sel != null) c.SelectedItem = sel;
        return c;
    }

    private static ListView MakeList(params (string, int)[] cols)
    {
        var lv = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, Dock = DockStyle.Fill };
        foreach (var (t, w) in cols) lv.Columns.Add(t, w);
        typeof(ListView).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(lv, true);
        return lv;
    }

    private void BuildUi()
    {
        var ts = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(4) };
        btnRun.Click += (_, _) => ToggleRun();
        ts.Items.Add(btnRun);
        ts.Items.Add(new ToolStripButton("單步", null, (_, _) => { world.Step(); map.Invalidate(); RefreshLists(); }));
        ts.Items.Add(new ToolStripLabel(" 速度(步/秒)"));
        ts.Items.Add(new ToolStripControlHost(speed));
        ts.Items.Add(new ToolStripSeparator());
        ts.Items.Add(new ToolStripButton("新地圖", null, (_, _) => SetWorld(new World { Map = new MapModel((int)newW.Value, (int)newH.Value, "new") })));
        ts.Items.Add(new ToolStripControlHost(newW));
        ts.Items.Add(new ToolStripLabel("x"));
        ts.Items.Add(new ToolStripControlHost(newH));
        ts.Items.Add(new ToolStripButton("展示地圖", null, (_, _) => SetWorld(DemoMap.Create())));
        ts.Items.Add(new ToolStripButton("開啟…", null, (_, _) => OpenFile()));
        ts.Items.Add(new ToolStripButton("儲存…", null, (_, _) => SaveFile()));
        ts.Items.Add(new ToolStripButton("重置模擬", null, (_, _) => { running = false; btnRun.Text = "▶ 開始"; SetWorld(World.FromJson(snapshot)); }));
        ts.Items.Add(new ToolStripSeparator());
        chkAuto.CheckedChanged += (_, _) => world.Params.AutoTasks = chkAuto.Checked;
        chkPark.CheckedChanged += (_, _) => world.Params.AutoPark = chkPark.Checked;
        chkRoute.CheckedChanged += (_, _) => map.Invalidate();
        ts.Items.AddRange(new ToolStripItem[] { chkAuto, chkPark, chkRoute });
        lblTime.Alignment = ToolStripItemAlignment.Right;
        ts.Items.Add(lblTime);

        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2 };
        map.Dock = DockStyle.Fill;
        map.Owner = this;
        map.MouseDown += MapMouseDown;
        map.MouseMove += MapMouseMove;
        split.Panel1.Controls.Add(map);
        split.Panel1.Controls.Add(logBox);
        split.Panel1.Controls.Add(legend);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildEditTab());
        tabs.TabPages.Add(BuildTaskTab());
        tabs.TabPages.Add(BuildAgvTab());
        tabs.TabPages.Add(BuildParamTab());
        split.Panel2.Controls.Add(tabs);

        Controls.Add(split);
        Controls.Add(ts);
        Shown += (_, _) =>
        {
            float k = DeviceDpi / 96f;
            legend.Width = (int)(185 * k);
            // ListView column widths are pixels; scale them with the screen DPI
            foreach (var lv in new[] { taskList, agvList, rackList })
                foreach (ColumnHeader col in lv.Columns) col.Width = (int)(col.Width * k);
            split.SplitterDistance = Math.Max(300, split.Width - (int)(470 * k));
        };
    }

    private static FlowLayoutPanel Flow() => new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(8) };

    private static TableLayoutPanel Form2(params (string label, Control c)[] rows)
    {
        var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true };
        foreach (var (l, c) in rows)
        {
            t.Controls.Add(new Label { Text = l, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3) });
            t.Controls.Add(c);
        }
        return t;
    }

    private static GroupBox Group(string text, Control inner)
    {
        var g = new GroupBox { Text = text, AutoSize = true, Padding = new Padding(6) };
        inner.Dock = DockStyle.Fill;
        g.Controls.Add(inner);
        return g;
    }

    private TabPage BuildEditTab()
    {
        var page = new TabPage("地圖編輯");
        var f = Flow();
        f.Controls.Add(new Label { Text = "工具（點擊或拖曳）：", AutoSize = true });
        var tools = new (string key, string name)[]
        {
            ("select", "選取 / 查看"), ("empty", "走道"), ("obstacle", "障礙物"), ("storage", "儲位"), ("parking", "停車位"),
            ("charger", "充電站"), ("station", "加工站"), ("rack", "料架 (新增/刪除)"),
            ("agv", "AGV (新增/刪除)"), ("move", "指定 AGV 移動到…"),
        };
        foreach (var (key, name) in tools)
        {
            var rb = new RadioButton { Text = name, AutoSize = true, Checked = key == "select" };
            rb.CheckedChanged += (_, _) => { if (rb.Checked) tool = key; };
            f.Controls.Add(rb);
        }
        var apply = new Button { Text = "套用到選取的加工站", AutoSize = true };
        apply.Click += (_, _) => ApplyStation();
        var sf = Form2(("名稱(空白=自動)", stName), ("料架面朝向", stFace), ("型式", stLayout), ("加工時間(秒,0=手動)", stTime), ("", apply));
        f.Controls.Add(Group("加工站屬性", sf));
        f.Controls.Add(Group("新增料架 / AGV", Form2(("料架F1朝向 / AGV車頭", newFace))));
        f.Controls.Add(lblSel);
        f.Controls.Add(new Label
        {
            AutoSize = true, ForeColor = Color.FromArgb(34, 34, 34), MaximumSize = new Size(420, 0),
            Text = "提示：各圖示的意思見地圖右側的「圖例」。\n在地圖上按右鍵可查看該格的型態、預約與路權。",
        });
        page.Controls.Add(f);
        return page;
    }

    private TabPage BuildTaskTab()
    {
        var page = new TabPage("任務");
        var top = Flow();
        top.Dock = DockStyle.Top;
        top.Height = 400;
        var b1 = new Button { Text = "新增搬運任務", AutoSize = true };
        b1.Click += (_, _) => Try(AddRackTask);
        var b2 = new Button { Text = "料架回庫", AutoSize = true };
        b2.Click += (_, _) => Try(() => { var r = world.FindRack(tRack.Text) ?? throw new TaskException(0, "請選擇料架"); world.Scheduler.AddTask(world.Scheduler.MakeReturnTask(r)); });
        var bp = new FlowLayoutPanel { AutoSize = true };
        bp.Controls.AddRange(new Control[] { b1, b2 });
        var pt = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        pt.Controls.Add(tPtime);
        pt.Controls.Add(new Label { AutoSize = true, Text = "空白 = 依加工站，0 = 手動完成", ForeColor = Color.FromArgb(87, 96, 106), Margin = new Padding(3, 6, 3, 3) });
        top.Controls.Add(Group("料架搬運", Form2(("料架", tRack), ("目的加工站", tStation), ("朝向站點的料面", tFace), ("到站動作", tAction), ("優先權", tPrio), ("加工時間 s", pt), ("", bp))));

        var c1 = new Button { Text = "去充電", AutoSize = true };
        c1.Click += (_, _) => Try(() => { var a = SelAgvCombo(); world.Scheduler.AddTask(new ChargeTask(world, a, world.Manager.ChargerFor(a))); });
        var c2 = new Button { Text = "回停車位", AutoSize = true };
        c2.Click += (_, _) => Try(() =>
        {
            var a = SelAgvCombo();
            var home = world.Scheduler.FindParking(a) ?? throw new TaskException(0, "找不到空的停車位");
            world.Scheduler.AddTask(new FreeMoveTask(world, a, home));
        });
        var ap = new FlowLayoutPanel { AutoSize = true, MaximumSize = new Size(420, 0) };
        ap.Controls.AddRange(new Control[] { tAgv, c1, c2 });
        ap.SetFlowBreak(c2, true);
        ap.Controls.Add(new Label { AutoSize = true, Text = "移動：選『指定 AGV 移動到…』工具後點地圖", Margin = new Padding(3, 4, 3, 3) });
        top.Controls.Add(Group("AGV 指令", ap));

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36 };
        var d1 = new Button { Text = "加工完成 → 送回", AutoSize = true };
        d1.Click += (_, _) => FinishProcessing();
        var d2 = new Button { Text = "取消任務", AutoSize = true };
        d2.Click += (_, _) => { var t = SelTask(); if (t != null) { world.Scheduler.CancelTask(t); RefreshLists(); map.Invalidate(); } };
        bottom.Controls.AddRange(new Control[] { d1, d2 });

        page.Controls.Add(taskList);
        page.Controls.Add(bottom);
        page.Controls.Add(top);
        return page;
    }

    private TabPage BuildAgvTab()
    {
        var page = new TabPage("AGV / 料架");
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36 };
        void Btn(string text, Action<Agv> act)
        {
            var b = new Button { Text = text, AutoSize = true };
            b.Click += (_, _) => { var a = SelAgvList(); if (a != null) { act(a); RefreshLists(); map.Invalidate(); } };
            bar.Controls.Add(b);
        }
        Btn("故障 / 恢復", a => { a.Fault = !a.Fault; world.Log($"{a.Name} {(a.Fault ? "故障" : "恢復")}"); });
        Btn("不接任務 / 恢復", a => a.SkipTask = !a.SkipTask);
        Btn("電量設為 30%", a => a.Energy = 30);
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 260 };
        split.Panel1.Controls.Add(agvList);
        split.Panel2.Controls.Add(rackList);
        page.Controls.Add(split);
        page.Controls.Add(bar);
        return page;
    }

    private TabPage BuildParamTab()
    {
        var page = new TabPage("參數");
        var items = new (string key, string label)[]
        {
            ("MinEnergy", "接任務最低電量 %"), ("IdleEnergy", "閒置充電電量 %"), ("WorkEnergy", "可離開充電站電量 %"),
            ("MaxEnergy", "充飽電量 %"), ("DrainPerMove", "每格耗電 %"), ("ChargePerSecond", "充電速度 %/s"),
            ("LiftSeconds", "頂升/放下預估時間 s"),
            ("MaxPath", "一次核准節點數"), ("ReRouteMin", "重算路徑等待(下限)s"), ("ReRouteMax", "重算路徑等待(上限)s"),
            ("GWeight", "A* 轉彎/擁塞權重"), ("AutoChargePeriod", "自動充電檢查週期 s"), ("AutoTaskPeriod", "自動任務間隔 s"),
            ("NoPassThroughRack", "空車不穿越儲位 (True/False)"),
        };
        var rows = items.Select(i => { var tb = new TextBox { Width = 90 }; paramBoxes[i.key] = tb; return (i.label, (Control)tb); }).ToList();
        var apply = new Button { Text = "套用參數", AutoSize = true };
        apply.Click += (_, _) => ApplyParams();
        rows.Add(("", apply));
        var f = Flow();
        f.Controls.Add(Form2(rows.ToArray()));
        page.Controls.Add(f);
        return page;
    }

    // ================================================================ world
    private void SetWorld(World w)
    {
        world = w;
        snapshot = w.ToJson();
        selected = null;
        lastLog = 0;
        map.World = w;
        chkAuto.Checked = w.Params.AutoTasks;
        chkPark.Checked = w.Params.AutoPark;
        foreach (var (k, tb) in paramBoxes) tb.Text = Convert.ToString(typeof(Params).GetProperty(k)!.GetValue(w.Params));
        logBox.Clear();
        RefreshLists();
        map.Invalidate();
    }

    private void OpenFile()
    {
        using var d = new OpenFileDialog { Filter = "AGV map (*.json)|*.json", InitialDirectory = Program.MapsDir };
        if (d.ShowDialog() != DialogResult.OK) return;
        try { SetWorld(World.Load(d.FileName)); Text = $"AGV 車隊控制系統 - {Path.GetFileName(d.FileName)}"; }
        catch (Exception e) { MessageBox.Show(e.Message, "開啟失敗"); }
    }

    private void SaveFile()
    {
        using var d = new SaveFileDialog { Filter = "AGV map (*.json)|*.json", DefaultExt = "json", InitialDirectory = Program.MapsDir };
        if (d.ShowDialog() != DialogResult.OK) return;
        world.Save(d.FileName);
        snapshot = world.ToJson();
        world.Log($"已儲存 {d.FileName}");
    }

    private void ApplyParams()
    {
        try
        {
            foreach (var (k, tb) in paramBoxes)
            {
                var prop = typeof(Params).GetProperty(k)!;
                prop.SetValue(world.Params, Convert.ChangeType(tb.Text, prop.PropertyType));
            }
            world.Log("參數已更新");
        }
        catch (Exception e) { MessageBox.Show(e.Message, "參數錯誤"); }
    }

    // ================================================================ loop
    private void ToggleRun()
    {
        running = !running;
        btnRun.Text = running ? "⏸ 暫停" : "▶ 開始";
    }

    private void Loop()
    {
        if (running)
        {
            acc += speed.Value * 0.05;
            int n = (int)acc;
            acc -= n;
            for (int i = 0; i < n; i++) world.Step();
            if (n > 0) { map.Invalidate(); listsDirty = true; }
        }
        // lists are refreshed at most every 0.2 s (wall clock)
        if (listsDirty && (DateTime.Now - lastLists).TotalSeconds >= 0.2)
        {
            listsDirty = false;
            lastLists = DateTime.Now;
            RefreshLists();
        }
        FlushLog();
        lblTime.Text = $"模擬時間 {world.Time,7:F1}s   任務 {world.Scheduler.Tasks.Count}   AGV {world.Agvs.Count}   料架 {world.Racks.Count}";
    }

    private void FlushLog()
    {
        var news = world.Logs.Where(l => l.seq > lastLog).ToList();
        if (news.Count == 0) return;
        lastLog = news[^1].seq;
        logBox.AppendText(string.Concat(news.Select(l => $"[{l.time,8:F1}s] {l.msg}\r\n")));
        if (logBox.Lines.Length > 600) logBox.Lines = logBox.Lines.Skip(logBox.Lines.Length - 500).ToArray();
        logBox.SelectionStart = logBox.TextLength;
        logBox.ScrollToCaret();
    }

    // ================================================================ lists
    private void RefreshLists()
    {
        SyncCombo(tRack, world.Racks.Select(r => r.Name));
        SyncCombo(tStation, world.Map.OfType(CellType.Station).Select(n => n.Name));
        SyncCombo(tAgv, world.Agvs.Select(a => a.Name));
        Fill(taskList, world.Scheduler.Tasks.Select(t => (t.Id.ToString(), new[] { t.Id.ToString(), t.Kind, t.Rack?.Name ?? "", t.To.Label, t.Agv?.Name ?? "-", t is RackHookTask h && h.Processing ? h.ProcessText() : t.Status.ToString() })));
        Fill(agvList, world.Agvs.Select(a => (a.Name, new[] { a.Name, $"{a.Loc.X},{a.Loc.Y}", a.DescribeState(), $"{a.Energy:F0}%", a.Dock && a.CurrentRack != null ? a.CurrentRack.Name : "", a.CurrentTask != null ? $"#{a.CurrentTask.Id}" : "" })));
        Fill(rackList, world.Racks.Select(r => (r.Name, new[] { r.Name, r.Location.Label, r.Face.ToString(), r.Status.ToString() })));
    }

    private static void SyncCombo(ComboBox c, IEnumerable<string> values)
    {
        var v = values.ToArray();
        if (c.Items.Cast<string>().SequenceEqual(v)) return;
        var cur = c.SelectedItem as string;
        c.Items.Clear();
        c.Items.AddRange(v);
        if (cur != null && v.Contains(cur)) c.SelectedItem = cur;
        else if (v.Length > 0) c.SelectedIndex = 0;
    }

    private static void Fill(ListView lv, IEnumerable<(string key, string[] vals)> rows)
    {
        var list = rows.ToList();
        string sel = lv.SelectedItems.Count > 0 ? lv.SelectedItems[0].Name : null;
        lv.BeginUpdate();
        if (lv.Items.Count != list.Count || list.Where((r, i) => lv.Items[i].Name != r.key).Any())
        {
            lv.Items.Clear();
            foreach (var (k, v) in list) lv.Items.Add(new ListViewItem(v) { Name = k });
        }
        else
        {
            for (int i = 0; i < list.Count; i++)
                for (int j = 0; j < list[i].vals.Length; j++)
                    if (lv.Items[i].SubItems[j].Text != list[i].vals[j]) lv.Items[i].SubItems[j].Text = list[i].vals[j];
        }
        if (sel != null && lv.Items.ContainsKey(sel)) lv.Items[sel]!.Selected = true;
        lv.EndUpdate();
    }

    // ================================================================ mouse
    private void MapMouseDown(object s, MouseEventArgs e)
    {
        var n = map.CellAt(e.Location);
        if (n == null) return;
        lastPaint = null;
        if (e.Button == MouseButtons.Right) SelectCell(n);
        else if (e.Button == MouseButtons.Left) ApplyTool(n, true);
    }

    private void MapMouseMove(object s, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || tool is not ("empty" or "obstacle" or "storage" or "parking")) return;
        var n = map.CellAt(e.Location);
        if (n != null && n != lastPaint) ApplyTool(n, false);
    }

    private void SelectCell(Node n)
    {
        var a = world.AgvAt(n);
        var r = world.RackAt(n);
        selected = (object)a ?? (object)r ?? n;
        map.Selected = n;
        var info = new List<string> { $"格子 ({n.X},{n.Y}) 型態: {n.Type}{(n.TaskReserve ? "  [已被任務預約]" : "")}" };
        if (n.Type == CellType.Station)
        {
            info.Add($"加工站 {n.Name} 朝向 {n.Face} 型式 {n.Layout} 加工 {n.ProcessTime}s");
            stName.Text = n.Name;
            stFace.SelectedItem = HeadNames.First(kv => kv.Value == n.Face).Key;
            stLayout.SelectedItem = n.Layout == StationLayout.Rotate ? "可旋轉" : "不旋轉";
            stTime.Value = (decimal)n.ProcessTime;
        }
        if (r != null) { info.Add($"料架 {r.Name} F1朝向 {r.Face} 狀態 {r.Status}"); tRack.SelectedItem = r.Name; }
        if (a != null)
        {
            info.Add($"{a.Name} [{a.Status}] {a.DescribeState()}");
            info.Add($"  連線 {a.Link.Text()}  模式 {a.Mode.Text()}  健康 {a.Health.Text()}  運動 {a.Motion.Describe()}  動作 {a.Action.Describe()}");
            info.Add($"  電量 {a.Energy:F0}%  車頭 {a.Heading}  任務 {a.CurrentTask?.Describe() ?? "無"}");
            tAgv.SelectedItem = a.Name;
        }
        if (n.PassList.Count > 0) info.Add("路權: " + string.Join(", ", n.PassList.Select(p => $"{p.Agv.Name}(t={p.Time})")));
        lblSel.Text = string.Join("\n", info);
        map.Invalidate();
    }

    private void ApplyTool(Node n, bool click)
    {
        lastPaint = n;
        try
        {
            switch (tool)
            {
                case "select": SelectCell(n); return;
                case "move":
                    world.Scheduler.AddTask(new FreeMoveTask(world, SelAgvCombo(), n));
                    break;
                case "rack":
                    var r = world.RackAt(n);
                    if (r != null) { if (!world.RemoveRack(r)) throw new TaskException(0, "料架任務中，無法刪除"); }
                    else if (n.Enable && n.Type != CellType.Charger) world.AddRack(n, HeadNames[newFace.Text]);
                    break;
                case "agv":
                    var a = world.AgvAt(n);
                    if (a != null) world.RemoveAgv(a);
                    else if (n.Enable)
                    {
                        int i = 1;
                        while (world.FindAgv($"AGV{i:00}") != null) i++;
                        world.AddAgv($"AGV{i:00}", n, HeadNames[newFace.Text], 90);
                    }
                    break;
                default:
                    var ct = Dirs.ParseCellType(tool);
                    if (ct == CellType.Obstacle && (world.AgvAt(n) != null || world.RackAt(n) != null)) return;
                    if (n.TaskReserve && ct != n.Type) throw new TaskException(0, "此格已被任務預約，無法修改");
                    if (ct == CellType.Station)
                    {
                        if (n.Type != CellType.Station) { n.Type = ct; n.Name = ""; }
                        WriteStation(n);
                    }
                    else if (n.Type != ct) { n.Type = ct; n.Name = ""; }
                    world.SyncChargers();
                    break;
            }
            map.Invalidate();
            RefreshLists();
        }
        catch (TaskException e) { if (click) MessageBox.Show(e.Message, "無法執行"); }
    }

    private void WriteStation(Node n)
    {
        string name = stName.Text.Trim();
        var other = name != "" ? world.Map.StationByName(name) : null;
        if (name == "" || (other != null && other != n)) name = n.Name != "" ? n.Name : world.Map.NextStationName();
        n.Name = name;
        n.Face = HeadNames[stFace.Text];
        n.Layout = stLayout.Text == "可旋轉" ? StationLayout.Rotate : StationLayout.None;
        n.ProcessTime = (double)stTime.Value;
    }

    private void ApplyStation()
    {
        if (selected is not Node { Type: CellType.Station } n)
        {
            MessageBox.Show("請先用『選取』工具點一個加工站", "提示");
            return;
        }
        WriteStation(n);
        SelectCell(n);
        RefreshLists();
    }

    // ================================================================ tasks
    private void Try(Action act)
    {
        try { act(); }
        catch (TaskException e) { MessageBox.Show(e.Message, "無法建立任務"); }
        RefreshLists();
        map.Invalidate();
    }

    private void AddRackTask()
    {
        var rack = world.FindRack(tRack.Text);
        var st = world.Map.StationByName(tStation.Text);
        if (rack == null || st == null) throw new TaskException(0, "請選擇料架與加工站");
        var face = tFace.Text == "不指定" ? RackFace.None : Enum.Parse<RackFace>(tFace.Text);
        var prio = Enum.Parse<Priority>(tPrio.Text);
        MTask t = tAction.SelectedIndex switch
        {
            0 => new RackHookTask(world, st, rack, face, prio: prio, processTime: ParseProcessTime()),
            1 => new RackMoveTask(world, st, rack, face, action: ActionArrived.ToIdle, prio: prio),
            _ => new RackMoveTask(world, st, rack, face, action: ActionArrived.Stay, prio: prio),
        };
        world.Scheduler.AddTask(t);
    }

    /// <summary>Process time box of the task tab: blank = use the station's time.</summary>
    private double? ParseProcessTime()
    {
        string txt = tPtime.Text.Trim();
        if (txt == "") return null;
        if (!double.TryParse(txt, out double v)) throw new TaskException(0, $"加工時間「{txt}」不是數字");
        return v;
    }

    private Agv SelAgvCombo() => world.FindAgv(tAgv.Text) ?? throw new TaskException(0, "請先在『任務』頁選擇 AGV");
    private Agv SelAgvList() => agvList.SelectedItems.Count > 0 ? world.FindAgv(agvList.SelectedItems[0].Name) : null;
    private MTask SelTask() => taskList.SelectedItems.Count > 0 ? world.Scheduler.Tasks.FirstOrDefault(t => t.Id.ToString() == taskList.SelectedItems[0].Name) : null;

    private void FinishProcessing()
    {
        var t = SelTask();
        if (t is not RackHookTask || t.Status != TaskStatus.ArriveDest)
        {
            MessageBox.Show("請選擇狀態為 ArriveDest 的加工任務", "提示");
            return;
        }
        if (world.Manager.FinishProcessing(t)) world.Manager.Returned.Add(t.Id);
        RefreshLists();
    }

    public bool ShowRoutes => chkRoute.Checked;
}

/// <summary>Map drawing panel (double buffered).</summary>
public class MapPanel : Panel
{
    public World World;
    public MainForm Owner;
    public Node Selected;

    private static readonly Dictionary<CellType, Color> CellColors = new()
    {
        [CellType.Empty] = Color.FromArgb(238, 243, 247),
        [CellType.Obstacle] = Color.FromArgb(58, 58, 58),
        [CellType.Storage] = Color.FromArgb(246, 210, 181),
        [CellType.Charger] = Color.FromArgb(255, 241, 168),
        [CellType.Station] = Color.FromArgb(141, 180, 238),
        [CellType.Parking] = Color.FromArgb(217, 242, 223),
    };

    private const int Ruler = 22;   // px (before screen scaling) for the coordinate ruler on each side of the map

    /// <summary>Cell coordinates around the map: x above and below, y left and right.</summary>
    private void DrawRuler(Graphics g, float s, float ox, float oy)
    {
        var m = World.Map;
        float gap = Ruler * DeviceDpi / 96f / 2;
        using var f = new Font("Arial", Math.Max(9, Math.Min(13, s * .32f)), GraphicsUnit.Pixel);
        using var b = new SolidBrush(Color.FromArgb(87, 96, 106));
        using var pen = new Pen(b.Color, 2);
        int step = s >= 18 ? 1 : s >= 10 ? 2 : 5;   // skip labels when cells are small
        float x1 = ox + m.Width * s, y1 = oy + m.Height * s;
        g.DrawRectangle(pen, ox, oy, m.Width * s, m.Height * s);
        void Text(string t, float cx, float cy)
        {
            var sz = g.MeasureString(t, f);
            g.DrawString(t, f, b, cx - sz.Width / 2, cy - sz.Height / 2);
        }
        for (int x = 0; x < m.Width; x += step)
        {
            float cx = ox + (x + .5f) * s;
            Text(x.ToString(), cx, oy - gap);
            Text(x.ToString(), cx, y1 + gap);
        }
        for (int y = 0; y < m.Height; y += step)
        {
            float cy = oy + (y + .5f) * s;
            Text(y.ToString(), ox - gap, cy);
            Text(y.ToString(), x1 + gap, cy);
        }
    }

    public MapPanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.White;
    }

    private (float s, float ox, float oy) Geo()
    {
        var m = World.Map;
        float rim = 2 * Ruler * DeviceDpi / 96f;   // room for the coordinate ruler on both sides
        float s = (float)Math.Floor(Math.Max(8, Math.Min(Math.Min((Width - rim) / m.Width, (Height - rim) / m.Height), 80)));
        return (s, (Width - s * m.Width) / 2, (Height - s * m.Height) / 2);
    }

    public Node CellAt(Point p)
    {
        if (World == null) return null;
        var (s, ox, oy) = Geo();
        return World.Map.Get((int)Math.Floor((p.X - ox) / s), (int)Math.Floor((p.Y - oy) / s));
    }

    internal static PointF Arrow(Heading h) => h switch
    {
        Heading.UP => new PointF(0, -1), Heading.RIGHT => new PointF(1, 0),
        Heading.DOWN => new PointF(0, 1), Heading.LEFT => new PointF(-1, 0), _ => new PointF(0, -1),
    };

    // ------------------------------------------------------------ shared drawing (used by the map and the legend)
    /// <summary>Font sized in pixels, at least min px so labels stay readable in small cells.</summary>
    internal static Font PxFont(float px, float min, FontStyle st = FontStyle.Regular) =>
        new("Arial", Math.Max(min, px), st, GraphicsUnit.Pixel);

    internal static void DrawCell(Graphics g, RectangleF rc, CellType t, Pen grid)
    {
        using (var b = new SolidBrush(CellColors[t])) g.FillRectangle(b, rc);
        g.DrawRectangle(grid, rc.X, rc.Y, rc.Width, rc.Height);
    }

    internal static void DrawCharger(Graphics g, RectangleF rc)
    {
        float s = rc.Width;
        var c = new PointF(rc.X + s / 2, rc.Y + s / 2);
        var bolt = new[] { new PointF(c.X + s * .05f, c.Y - s * .35f), new PointF(c.X - s * .18f, c.Y + s * .05f), new PointF(c.X, c.Y + s * .05f),
                           new PointF(c.X - s * .05f, c.Y + s * .35f), new PointF(c.X + s * .18f, c.Y - s * .05f), new PointF(c.X, c.Y - s * .05f) };
        g.FillPolygon(Brushes.Gold, bolt);
        g.DrawPolygon(Pens.DarkGoldenrod, bolt);
    }

    internal static void DrawParking(Graphics g, RectangleF rc)
    {
        using var f = PxFont(rc.Width * .42f, 11, FontStyle.Bold);
        using var b = new SolidBrush(Color.FromArgb(46, 139, 87));
        var sz = g.MeasureString("P", f);
        g.DrawString("P", f, b, rc.X + (rc.Width - sz.Width) / 2, rc.Y + (rc.Height - sz.Height) / 2);
    }

    internal static void DrawStation(Graphics g, RectangleF rc, Heading face, string name, bool noRotate)
    {
        float s = rc.Width;
        var c = new PointF(rc.X + s / 2, rc.Y + s * .6f);
        var d = Arrow(face);
        using var p = new Pen(Color.FromArgb(29, 63, 122), Math.Max(2, s / 12)) { CustomEndCap = new AdjustableArrowCap(3, 3) };
        g.DrawLine(p, c, new PointF(c.X + d.X * s * .42f, c.Y + d.Y * s * .42f));
        using var f = PxFont(s * .30f, 11, FontStyle.Bold);
        using var nb = new SolidBrush(Color.FromArgb(11, 31, 69));
        g.DrawString(name, f, nb, rc.X + 1, rc.Y);
        if (noRotate)
        {
            var sz = g.MeasureString("N", f);
            g.DrawString("N", f, nb, rc.Right - sz.Width, rc.Bottom - sz.Height);
        }
    }

    internal static void DrawRack(Graphics g, RectangleF cell, Heading face, string name, bool task, bool lifted)
    {
        float s = cell.Width, pad = s * .14f;
        var rc = new RectangleF(cell.X + pad, cell.Y + pad, s - 2 * pad, s - 2 * pad);
        var fill = task ? Color.FromArgb(210, 105, 30) : Color.FromArgb(160, 82, 45);
        using (var b = new SolidBrush(lifted ? Color.FromArgb(170, fill) : fill)) g.FillRectangle(b, rc);
        g.DrawRectangle(Pens.SaddleBrown, rc.X, rc.Y, rc.Width, rc.Height);
        var d = Arrow(face);
        var c = new PointF(rc.X + rc.Width / 2, rc.Y + rc.Height / 2);
        using var fp = new Pen(Color.FromArgb(255, 235, 59), Math.Max(2, s / 10));
        if (d.X == 0) { float y = c.Y + d.Y * rc.Height / 2; g.DrawLine(fp, c.X - s * .3f, y, c.X + s * .3f, y); }
        else { float x = c.X + d.X * rc.Width / 2; g.DrawLine(fp, x, c.Y - s * .3f, x, c.Y + s * .3f); }
        if (name != null && s >= 24)
        {
            using var f = PxFont(s * .28f, 10, FontStyle.Bold);
            var sz = g.MeasureString(name, f);
            g.DrawString(name, f, Brushes.White, c.X - sz.Width / 2, c.Y - sz.Height / 2 + s * .04f);
        }
    }

    internal static void DrawAgv(Graphics g, RectangleF cell, Color color, Heading heading, string name, bool dock, bool fault, double energy)
    {
        float s = cell.Width, rad = s * .40f;
        var c = new PointF(cell.X + s / 2, cell.Y + s / 2);
        using (var b = new SolidBrush(fault ? Color.Gray : color)) g.FillEllipse(b, c.X - rad, c.Y - rad, 2 * rad, 2 * rad);
        using (var p = new Pen(dock ? Color.FromArgb(255, 235, 59) : Color.Black, dock ? 3 : 1)) g.DrawEllipse(p, c.X - rad, c.Y - rad, 2 * rad, 2 * rad);
        var d = Arrow(heading);
        g.FillPolygon(Brushes.White, new[]
        {
            new PointF(c.X + d.X * rad, c.Y + d.Y * rad),
            new PointF(c.X - d.Y * rad * .35f + d.X * rad * .45f, c.Y + d.X * rad * .35f + d.Y * rad * .45f),
            new PointF(c.X + d.Y * rad * .35f + d.X * rad * .45f, c.Y - d.X * rad * .35f + d.Y * rad * .45f),
        });
        using (var f = PxFont(s * .34f, 11, FontStyle.Bold))
        {
            var sz = g.MeasureString(name, f);
            g.DrawString(name, f, Brushes.White, c.X - sz.Width / 2, c.Y - sz.Height / 2 + rad * .12f);
        }
        if (fault)
        {
            using var f = PxFont(s * .6f, 12, FontStyle.Bold);
            var sz = g.MeasureString("✖", f);
            g.DrawString("✖", f, Brushes.Red, c.X - sz.Width / 2, c.Y - sz.Height / 2);
            return;
        }
        float bw = s * .7f, bh = Math.Max(3, s / 12), bx = c.X - bw / 2, by = cell.Y + 1;
        g.FillRectangle(Brushes.LightGray, bx, by, bw, bh);
        var col = energy > 60 ? Color.FromArgb(46, 204, 113) : energy > 40 ? Color.FromArgb(241, 196, 15) : Color.FromArgb(231, 76, 60);
        using (var b = new SolidBrush(col)) g.FillRectangle(b, bx, by, (float)(bw * energy / 100), bh);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (World == null) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        var w = World;
        var (s, ox, oy) = Geo();
        PointF C(Node n) => new(ox + (n.X + .5f) * s, oy + (n.Y + .5f) * s);
        RectangleF R(Node n) => new(ox + n.X * s, oy + n.Y * s, s, s);
        using var grid = new Pen(Color.FromArgb(208, 215, 222));
        using var lab = PxFont(s * .30f, 11, FontStyle.Bold);
        using var reserve = new Pen(Color.FromArgb(230, 126, 34)) { DashStyle = DashStyle.Dash };

        foreach (var n in w.Map.Nodes())
        {
            var rc = R(n);
            DrawCell(g, rc, n.Type, grid);
            if (n.Type == CellType.Charger)
            {
                DrawCharger(g, rc);
                var cs = w.Chargers.FirstOrDefault(q => q.Node == n);
                if (cs != null && cs.Status != ChargeStationStatus.Idle) g.DrawString(cs.Status.ToString()[..1], lab, Brushes.Black, rc.X + 1, rc.Y);
            }
            else if (n.Type == CellType.Station)
                DrawStation(g, rc, n.Face, n.Name, n.Layout == StationLayout.None);
            else if (n.Type == CellType.Parking)
                DrawParking(g, rc);
            if (n.TaskReserve) g.DrawRectangle(reserve, rc.X + 2, rc.Y + 2, s - 4, s - 4);
        }

        if (Owner?.ShowRoutes ?? true)
        {
            foreach (var t in w.Scheduler.Tasks)
            {
                if (t.Agv == null) continue;
                if (t.Route.Count > 1)
                {
                    using var p = new Pen(t.Agv.Color, 1) { DashStyle = DashStyle.Dash };
                    g.DrawLines(p, t.Route.Select(C).ToArray());
                }
                if (t.Path.Count > 1)
                {
                    using var p = new Pen(t.Agv.Color, Math.Max(2, s / 8)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                    g.DrawLines(p, t.Path.Select(C).ToArray());
                }
                var gc = C(t.To);
                using var op = new Pen(t.Agv.Color, 2);
                g.DrawEllipse(op, gc.X - s * .12f, gc.Y - s * .12f, s * .24f, s * .24f);
            }
        }

        foreach (var r in w.Racks)
            DrawRack(g, R(r.Location), r.Face, r.Name[^3..], r.Status == RackStatus.Task, r.Agv != null);

        foreach (var a in w.Agvs)
        {
            var rc = R(a.Loc);
            DrawAgv(g, rc, a.Color, a.Heading, a.Name.Length >= 2 ? a.Name[^2..] : a.Name, a.Dock, a.Fault, a.Energy);
            // running action (or charging) written under the AGV
            string tag = a.Action.Kind.Tag() ?? (a.Charging ? "充電" : null);
            if (tag != null)
            {
                var box = new RectangleF(rc.X + s * .05f, rc.Bottom - s * .28f - 1, s * .9f, s * .28f);
                g.FillRectangle(Brushes.Black, box);
                using var tb = new SolidBrush(Color.FromArgb(255, 235, 59));
                var sz = g.MeasureString(tag, lab);
                g.DrawString(tag, lab, tb, box.X + (box.Width - sz.Width) / 2, box.Y + (box.Height - sz.Height) / 2);
            }
        }
        DrawRuler(g, s, ox, oy);

        if (Selected != null)
        {
            using var p = new Pen(Color.FromArgb(233, 30, 99), 3);
            g.DrawRectangle(p, ox + Selected.X * s, oy + Selected.Y * s, s, s);
        }
    }
}

/// <summary>Legend beside the map: draws every symbol exactly as on the map, with a description.</summary>
public class LegendPanel : Panel
{
    public LegendPanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.FromArgb(247, 249, 251);
        BorderStyle = BorderStyle.FixedSingle;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        float k = DeviceDpi / 96f;
        // Row size from the available height: 16 symbol rows + 3 section titles + the title
        float avail = Math.Max(300, ClientSize.Height) - 8 * k - 30 * k - 3 * 26 * k;
        float unit = Math.Max(22 * k, Math.Min(39 * k, avail / 16));
        float s = (float)Math.Floor(unit * .78f), gap = unit - s;
        float x0 = 8 * k, tx = x0 + s + 8 * k, y = 8 * k;
        var fam = "Microsoft JhengHei UI";
        using var fTitle = new Font(fam, 12, FontStyle.Bold);
        using var fSec = new Font(fam, 10, FontStyle.Bold);
        using var fTxt = new Font(fam, 10);
        using var fSub = new Font(fam, 9);
        using var secBrush = new SolidBrush(Color.FromArgb(29, 63, 122));
        using var subBrush = new SolidBrush(Color.FromArgb(68, 68, 68));
        using var grid = new Pen(Color.FromArgb(184, 194, 204));
        var purple = Color.FromArgb(142, 68, 173);
        var blue = Color.FromArgb(59, 130, 246);

        g.DrawString("圖例", fTitle, Brushes.Black, x0, y);
        y += 30 * k;

        void Section(string t)
        {
            y += 4 * k;
            g.DrawString(t, fSec, secBrush, x0, y);
            y += 22 * k;
        }
        void Row(string label, string sub, Action<RectangleF> draw)
        {
            var rc = new RectangleF(x0, y, s, s);
            draw(rc);
            if (sub != null)
            {
                var h1 = g.MeasureString(label, fTxt).Height;
                // Split at the symbol centre line: label above, description below, so they never overlap
                g.DrawString(label, fTxt, Brushes.Black, tx, y + s / 2 - h1 + 2);
                g.DrawString(sub, fSub, subBrush, tx, y + s / 2);
            }
            else g.DrawString(label, fTxt, Brushes.Black, tx, y + s / 2 - g.MeasureString(label, fTxt).Height / 2);
            y += s + gap;
        }
        Action<RectangleF> Cell(CellType t) => rc => MapPanel.DrawCell(g, rc, t, grid);
        float Mid(RectangleF rc) => rc.Y + rc.Height / 2;

        Section("地圖格子");
        Row("走道", "AGV 可通行", Cell(CellType.Empty));
        Row("障礙物", "不可通行", Cell(CellType.Obstacle));
        Row("儲位", "放料架", Cell(CellType.Storage));
        Row("停車位", "閒置時停這裡（可通行）", rc => { Cell(CellType.Parking)(rc); MapPanel.DrawParking(g, rc); });
        Row("充電站", "低電量自動前往", rc => { Cell(CellType.Charger)(rc); MapPanel.DrawCharger(g, rc); });
        Row("加工站", "箭頭＝料架面朝向", rc => { Cell(CellType.Station)(rc); MapPanel.DrawStation(g, rc, Heading.LEFT, "S1", false); });
        Section("物件");
        Row("料架", "黃線＝F1 面", rc => { Cell(CellType.Storage)(rc); MapPanel.DrawRack(g, rc, Heading.UP, null, false, false); });
        Row("任務中的料架", null, rc => { Cell(CellType.Storage)(rc); MapPanel.DrawRack(g, rc, Heading.UP, null, true, false); });
        Row("AGV", "三角＝車頭 上條＝電量", rc => MapPanel.DrawAgv(g, rc, blue, Heading.UP, "01", false, false, 70));
        Row("頂著料架的 AGV", "黃色外框", rc => MapPanel.DrawAgv(g, rc, blue, Heading.UP, "01", true, false, 70));
        Row("故障 AGV", null, rc => MapPanel.DrawAgv(g, rc, blue, Heading.UP, "", false, true, 70));
        Section("路徑 / 預約");
        Row("規劃路徑", "虛線", rc => { using var p = new Pen(purple, 1) { DashStyle = DashStyle.Dash }; g.DrawLine(p, rc.X, Mid(rc), rc.Right, Mid(rc)); });
        Row("已核准路段", "粗線，可以前進", rc => { using var p = new Pen(purple, Math.Max(3, s / 8)) { StartCap = LineCap.Round, EndCap = LineCap.Round }; g.DrawLine(p, rc.X + 2, Mid(rc), rc.Right - 2, Mid(rc)); });
        Row("任務目的地", "小圓圈", rc => { using var p = new Pen(purple, 2); g.DrawEllipse(p, rc.X + s * .38f, rc.Y + s * .38f, s * .24f, s * .24f); });
        Row("任務預約格", "橘色虛線框", rc => { Cell(CellType.Empty)(rc); using var p = new Pen(Color.FromArgb(230, 126, 34)) { DashStyle = DashStyle.Dash }; g.DrawRectangle(p, rc.X + 2, rc.Y + 2, s - 4, s - 4); });
        Row("選取中", null, rc => { using var p = new Pen(Color.FromArgb(233, 30, 99), 3); g.DrawRectangle(p, rc.X + 2, rc.Y + 2, s - 4, s - 4); });
    }
}

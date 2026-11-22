using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LocationDimmer
{
    public sealed class SettingsForm : Form
    {
        readonly DimmerEngine engine;
        readonly ToolTip tips = new ToolTip { AutoPopDelay = 15000 };
        readonly System.Windows.Forms.Timer refreshTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly System.Windows.Forms.Timer chartDebounce = new System.Windows.Forms.Timer { Interval = 250 };
        bool loading;
        int liveTicks;

        public TabControl Tabs { get; private set; }

        // Overview
        Label lblBig, lblState, lblSunLine, lblAdjust;
        CurveChart chartOverview;
        Button btnPause, btnDimmer, btnBrighter, btnResetAdj;
        // Location
        TextBox txtSearch, txtPlace;
        Button btnSearch, btnWinLoc;
        ListBox lstResults;
        Label lblLocStatus, lblSunInfo;
        NumericUpDown numLat, numLon;
        // Brightness
        TrackBar trkDay, trkNight;
        NumericUpDown numDay, numNight, numNightElev, numDayElev, numCloud;
        CheckBox chkSmooth, chkWeather;
        Label lblWeather;
        CurveChart chartBrightness;
        // Color
        CheckBox chkColor;
        TrackBar trkDayK, trkNightK;
        NumericUpDown numDayK, numNightK;
        Panel swDay, swNight;
        // Monitors
        TableLayoutPanel monitorList;
        readonly List<MonitorRow> monitorRows = new List<MonitorRow>();
        Label lblGammaState;
        // General
        CheckBox chkStartup, chkRestore, chkResetAdj;
        NumericUpDown numFade;

        class MonitorRow
        {
            public DisplayInfo Display;
            public CheckBox Enabled;
            public ComboBox Method;
            public NumericUpDown Min, Max;
            public Label Status;
        }

        class Item
        {
            public string Value, Text;
            public Item(string v, string t) { Value = v; Text = t; }
            public override string ToString() { return Text; }
        }

        static readonly Item[] Methods =
        {
            new Item(DimMethod.Auto, "Auto (best available)"),
            new Item(DimMethod.Ddc, "Hardware - DDC/CI (external monitor)"),
            new Item(DimMethod.Wmi, "Hardware - laptop panel (WMI)"),
            new Item(DimMethod.Gamma, "Software - gamma ramp (overlay if limited)"),
            new Item(DimMethod.Overlay, "Software - dark overlay"),
        };

        public SettingsForm(DimmerEngine engine)
        {
            this.engine = engine;
            Text = "Location Dimmer - Settings";
            Font = new Font("Segoe UI", 9f);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(700, 700);
            MinimumSize = new Size(600, 520);
            ShowInTaskbar = true;
            try { using (var bmp = IconFactory.RenderAppIcon(32)) Icon = Icon.FromHandle(bmp.GetHicon()); } catch { }

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(8) };
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            Tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(12, 4) };
            root.Controls.Add(Tabs, 0, 0);
            Tabs.TabPages.Add(BuildOverview());
            Tabs.TabPages.Add(BuildLocation());
            Tabs.TabPages.Add(BuildBrightness());
            Tabs.TabPages.Add(BuildColor());
            Tabs.TabPages.Add(BuildMonitors());
            Tabs.TabPages.Add(BuildGeneral());

            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0) };
            var btnApply = new Button { Text = "Apply", AutoSize = true, MinimumSize = new Size(88, 28) };
            var btnCancel = new Button { Text = "Cancel", AutoSize = true, MinimumSize = new Size(88, 28), DialogResult = DialogResult.Cancel };
            var btnOk = new Button { Text = "OK", AutoSize = true, MinimumSize = new Size(88, 28) };
            btnApply.Click += delegate { ApplyNow(); };
            btnOk.Click += delegate { ApplyNow(); Close(); };
            btnCancel.Click += delegate { Close(); };
            buttons.Controls.Add(btnApply); buttons.Controls.Add(btnCancel); buttons.Controls.Add(btnOk);
            root.Controls.Add(buttons, 0, 1);
            CancelButton = btnCancel;

            LoadFrom(engine.Settings);
            engine.MonitorsChanged += OnMonitorsChanged;

            chartDebounce.Tick += delegate { chartDebounce.Stop(); UpdatePreview(); };
            refreshTimer.Tick += delegate { UpdateLive(); };
            refreshTimer.Start();
            UpdatePreview();
            UpdateLive();
        }

        void OnMonitorsChanged(object sender, EventArgs e)
        {
            if (!IsDisposed) BuildMonitorRows(engine.Settings);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            engine.MonitorsChanged -= OnMonitorsChanged;
            refreshTimer.Stop(); chartDebounce.Stop();
            refreshTimer.Dispose(); chartDebounce.Dispose();
            tips.Dispose();
            base.OnFormClosed(e);
        }

        // =====================================================================
        // UI helpers
        // =====================================================================
        static TabPage Page(string title, out TableLayoutPanel body)
        {
            var tp = new TabPage(title) { UseVisualStyleBackColor = false, BackColor = SystemColors.Window, Padding = new Padding(6) };
            body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoScroll = true, Padding = new Padding(4) };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tp.Controls.Add(body);
            return tp;
        }

        static void AddRow(TableLayoutPanel body, Control c, bool fill)
        {
            body.RowStyles.Add(fill ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            if (!fill) c.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            else c.Dock = DockStyle.Fill;
            body.Controls.Add(c, 0, body.RowStyles.Count - 1);
            body.RowCount = body.RowStyles.Count;
        }

        static TableLayoutPanel Grid(int cols)
        {
            return new TableLayoutPanel { ColumnCount = cols, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = new Padding(0) };
        }

        static GroupBox Group(string title, Control content)
        {
            var g = new GroupBox { Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10, 6, 10, 8), Margin = new Padding(0, 0, 0, 10) };
            content.Dock = DockStyle.Fill; // keeps it inside the caption/border area
            g.Controls.Add(content);
            return g;
        }

        static Label L(string text)
        {
            return new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 3, 3) };
        }

        static Label Hint(string text)
        {
            return new Label { Text = text, AutoSize = true, ForeColor = Color.FromArgb(96, 102, 112), MaximumSize = new Size(600, 0), Margin = new Padding(3, 4, 3, 6), Anchor = AnchorStyles.Left };
        }

        static NumericUpDown Num(decimal min, decimal max, int decimals, decimal inc, int width)
        {
            return new NumericUpDown { Minimum = min, Maximum = max, DecimalPlaces = decimals, Increment = inc, Width = width, Anchor = AnchorStyles.Left, TextAlign = HorizontalAlignment.Right, Margin = new Padding(3, 4, 3, 3) };
        }

        static void Span(TableLayoutPanel g, Control c, int col, int row, int span)
        {
            g.Controls.Add(c, col, row);
            g.SetColumnSpan(c, span);
        }

        void Link(TrackBar t, NumericUpDown n)
        {
            t.Scroll += delegate { if (n.Value != t.Value) n.Value = t.Value; };
            n.ValueChanged += delegate
            {
                int v = (int)Math.Max(t.Minimum, Math.Min(t.Maximum, n.Value));
                if (t.Value != v) t.Value = v;
                Changed();
            };
        }

        void Changed() { if (!loading) { chartDebounce.Stop(); chartDebounce.Start(); } }

        void Post(MethodInvoker a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        // =====================================================================
        // Overview
        // =====================================================================
        TabPage BuildOverview()
        {
            TableLayoutPanel body;
            var tp = Page("Overview", out body);

            var head = Grid(2);
            lblBig = new Label { AutoSize = true, Font = new Font("Segoe UI Semilight", 30f), Margin = new Padding(0, 0, 16, 0), Text = "--", Anchor = AnchorStyles.Left };
            var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 0, 0) };
            lblState = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 10f), Margin = new Padding(0, 0, 0, 2) };
            lblSunLine = new Label { AutoSize = true, ForeColor = Color.FromArgb(80, 86, 96) };
            lblAdjust = new Label { AutoSize = true, ForeColor = Color.FromArgb(80, 86, 96) };
            stack.Controls.Add(lblState); stack.Controls.Add(lblSunLine); stack.Controls.Add(lblAdjust);
            head.Controls.Add(lblBig, 0, 0);
            head.Controls.Add(stack, 1, 0);
            AddRow(body, head, false);

            var actions = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 8) };
            btnPause = new Button { AutoSize = true, Text = "Pause dimming", MinimumSize = new Size(120, 28) };
            btnDimmer = new Button { AutoSize = true, Text = "Dimmer  -10%", MinimumSize = new Size(100, 28) };
            btnBrighter = new Button { AutoSize = true, Text = "Brighter  +10%", MinimumSize = new Size(100, 28) };
            btnResetAdj = new Button { AutoSize = true, Text = "Reset adjustment", MinimumSize = new Size(100, 28) };
            btnPause.Click += delegate { if (engine.Paused) engine.Resume(); else engine.Pause(null); UpdateLive(); };
            btnDimmer.Click += delegate { engine.Adjust(-10); UpdateLive(); };
            btnBrighter.Click += delegate { engine.Adjust(10); UpdateLive(); };
            btnResetAdj.Click += delegate { engine.ResetAdjustment(); UpdateLive(); };
            actions.Controls.AddRange(new Control[] { btnPause, btnDimmer, btnBrighter, btnResetAdj });
            AddRow(body, actions, false);

            AddRow(body, Hint("Today's curve for a clear sky. The red marker shows the current target including cloud cover. "
                + "The background shows night (blue) to day (yellow). Unsaved changes in the other tabs are previewed here."), false);

            chartOverview = new CurveChart { MinimumSize = new Size(300, 200) };
            AddRow(body, chartOverview, true);
            return tp;
        }

        // =====================================================================
        // Location
        // =====================================================================
        TabPage BuildLocation()
        {
            TableLayoutPanel body;
            var tp = Page("Location", out body);

            var g1 = Grid(2);
            g1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            g1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            txtSearch = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(3, 4, 3, 3) };
            btnSearch = new Button { Text = "Search", AutoSize = true, MinimumSize = new Size(84, 26) };
            lstResults = new ListBox { Dock = DockStyle.Fill, Height = 110, Visible = false, IntegralHeight = false };
            btnWinLoc = new Button { Text = "Use Windows location", AutoSize = true, MinimumSize = new Size(150, 26), Anchor = AnchorStyles.Left };
            lblLocStatus = new Label { AutoSize = true, ForeColor = Color.FromArgb(96, 102, 112), MaximumSize = new Size(560, 0), Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3) };
            g1.Controls.Add(txtSearch, 0, 0); g1.Controls.Add(btnSearch, 1, 0);
            Span(g1, lstResults, 0, 1, 2);
            Span(g1, btnWinLoc, 0, 2, 2);
            Span(g1, lblLocStatus, 0, 3, 2);
            tips.SetToolTip(txtSearch, "Type a city or town and press Enter");
            AddRow(body, Group("Find your location (city search via open-meteo.com)", g1), false);

            txtSearch.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DoSearch(); } };
            btnSearch.Click += delegate { DoSearch(); };
            lstResults.SelectedIndexChanged += delegate
            {
                var r = lstResults.SelectedItem as GeoResult;
                if (r != null) SetLocation(r.Latitude, r.Longitude, r.Name);
            };
            btnWinLoc.Click += delegate { DoWindowsLocation(); };

            var g2 = Grid(4);
            numLat = Num(-90, 90, 4, 0.1m, 100);
            numLon = Num(-180, 180, 4, 0.1m, 100);
            txtPlace = new TextBox { Width = 300, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(3, 4, 3, 3) };
            g2.Controls.Add(L("Latitude"), 0, 0); g2.Controls.Add(numLat, 1, 0);
            g2.Controls.Add(L("Longitude"), 2, 0); g2.Controls.Add(numLon, 3, 0);
            g2.Controls.Add(L("Place name"), 0, 1); Span(g2, txtPlace, 1, 1, 3);
            Span(g2, Hint("Decimal degrees. North and east are positive (e.g. Oslo 59.9139, 10.7522)."), 0, 2, 4);
            AddRow(body, Group("Coordinates", g2), false);
            numLat.ValueChanged += delegate { Changed(); };
            numLon.ValueChanged += delegate { Changed(); };

            lblSunInfo = new Label { AutoSize = true, Margin = new Padding(3, 4, 3, 4) };
            AddRow(body, Group("Sun today", lblSunInfo), false);
            return tp;
        }

        void SetLocation(double lat, double lon, string name)
        {
            numLat.Value = (decimal)Math.Round(Math.Max(-90, Math.Min(90, lat)), 4);
            numLon.Value = (decimal)Math.Round(Math.Max(-180, Math.Min(180, lon)), 4);
            if (!string.IsNullOrEmpty(name)) txtPlace.Text = name;
            lblLocStatus.Text = "Location set. Click Apply or OK to start dimming.";
            Changed();
        }

        void DoSearch()
        {
            string q = txtSearch.Text.Trim();
            if (q.Length < 2) { lblLocStatus.Text = "Type at least two letters."; return; }
            btnSearch.Enabled = false;
            lblLocStatus.Text = "Searching...";
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<GeoResult> res = null; string err = null;
                try { res = WebServices.SearchPlace(q); } catch (Exception ex) { err = ex.Message; }
                Post(delegate
                {
                    btnSearch.Enabled = true;
                    if (err != null) { lblLocStatus.Text = "Search failed: " + err; return; }
                    lstResults.Items.Clear();
                    foreach (var r in res) lstResults.Items.Add(r);
                    lstResults.Visible = res.Count > 0;
                    lblLocStatus.Text = res.Count == 0 ? "No places found. Try another spelling." : "Pick a place from the list.";
                    if (res.Count == 1) lstResults.SelectedIndex = 0;
                });
            });
        }

        void DoWindowsLocation()
        {
            btnWinLoc.Enabled = false;
            lblLocStatus.Text = "Asking Windows for your location (up to 20 seconds)...";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err;
                var r = WebServices.GetWindowsLocation(out err);
                Post(delegate
                {
                    btnWinLoc.Enabled = true;
                    if (r == null) { lblLocStatus.Text = err; return; }
                    SetLocation(r.Latitude, r.Longitude, txtPlace.Text.Length > 0 ? txtPlace.Text : "My location");
                });
            });
        }

        // =====================================================================
        // Brightness
        // =====================================================================
        TabPage BuildBrightness()
        {
            TableLayoutPanel body;
            var tp = Page("Brightness", out body);

            var g = Grid(4);
            trkDay = new TrackBar { Minimum = 5, Maximum = 100, TickStyle = TickStyle.None, BackColor = SystemColors.Window, Width = 300, AutoSize = false, Height = 30, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            trkNight = new TrackBar { Minimum = 5, Maximum = 100, TickStyle = TickStyle.None, BackColor = SystemColors.Window, Width = 300, AutoSize = false, Height = 30, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            numDay = Num(5, 100, 0, 1, 60); numNight = Num(5, 100, 0, 1, 60);
            g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            g.Controls.Add(L("Daytime brightness"), 0, 0); g.Controls.Add(trkDay, 1, 0); g.Controls.Add(numDay, 2, 0); g.Controls.Add(L("%"), 3, 0);
            g.Controls.Add(L("Night brightness"), 0, 1); g.Controls.Add(trkNight, 1, 1); g.Controls.Add(numNight, 2, 1); g.Controls.Add(L("%"), 3, 1);
            Link(trkDay, numDay); Link(trkNight, numNight);
            var prev = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
            var btnPrevDay = new Button { Text = "Preview day (5 s)", AutoSize = true, MinimumSize = new Size(120, 26) };
            var btnPrevNight = new Button { Text = "Preview night (5 s)", AutoSize = true, MinimumSize = new Size(120, 26) };
            btnPrevDay.Click += delegate { engine.Preview((double)numDay.Value, 5); };
            btnPrevNight.Click += delegate { engine.Preview((double)numNight.Value, 5); };
            prev.Controls.Add(btnPrevDay); prev.Controls.Add(btnPrevNight);
            Span(g, prev, 0, 2, 4);
            AddRow(body, Group("Brightness levels", g), false);

            var t = Grid(3);
            numNightElev = Num(-18, 10, 1, 0.5m, 70);
            numDayElev = Num(-10, 45, 1, 0.5m, 70);
            chkSmooth = new CheckBox { Text = "Smooth S-shaped transition (gentler at the start and end)", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
            t.Controls.Add(L("Full night level when the sun is below"), 0, 0); t.Controls.Add(numNightElev, 1, 0); t.Controls.Add(L("° elevation"), 2, 0);
            t.Controls.Add(L("Full day level when the sun is above"), 0, 1); t.Controls.Add(numDayElev, 1, 1); t.Controls.Add(L("° elevation"), 2, 1);
            Span(t, chkSmooth, 0, 2, 3);
            Span(t, Hint("0° = horizon, -0.8° = sunrise/sunset, -6° = end of civil twilight, -12° = nautical twilight. "
                + "Between the two angles the brightness moves gradually from the night level to the day level."), 0, 3, 3);
            AddRow(body, Group("Transition by sun elevation", t), false);
            numNightElev.ValueChanged += delegate { Changed(); };
            numDayElev.ValueChanged += delegate { Changed(); };
            chkSmooth.CheckedChanged += delegate { Changed(); };

            var w = Grid(3);
            chkWeather = new CheckBox { Text = "Dim more on cloudy days (live cloud cover from open-meteo.com, every 30 min)", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
            numCloud = Num(0, 100, 0, 5, 60);
            lblWeather = new Label { AutoSize = true, ForeColor = Color.FromArgb(96, 102, 112), Margin = new Padding(3, 4, 3, 3) };
            Span(w, chkWeather, 0, 0, 3);
            w.Controls.Add(L("At 100% overcast, remove"), 0, 1); w.Controls.Add(numCloud, 1, 1); w.Controls.Add(L("% of the day-night difference"), 2, 1);
            Span(w, lblWeather, 0, 2, 3);
            AddRow(body, Group("Weather", w), false);
            chkWeather.CheckedChanged += delegate { numCloud.Enabled = chkWeather.Checked; Changed(); };
            numCloud.ValueChanged += delegate { Changed(); };

            chartBrightness = new CurveChart { Height = 150 };
            AddRow(body, chartBrightness, false);
            return tp;
        }

        // =====================================================================
        // Color
        // =====================================================================
        TabPage BuildColor()
        {
            TableLayoutPanel body;
            var tp = Page("Color", out body);

            var g = Grid(5);
            chkColor = new CheckBox { Text = "Warm up the screen color as the sun goes down", AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
            trkDayK = new TrackBar { Minimum = 1900, Maximum = 6500, SmallChange = 100, LargeChange = 500, TickStyle = TickStyle.None, BackColor = SystemColors.Window, Width = 280, AutoSize = false, Height = 30, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            trkNightK = new TrackBar { Minimum = 1900, Maximum = 6500, SmallChange = 100, LargeChange = 500, TickStyle = TickStyle.None, BackColor = SystemColors.Window, Width = 280, AutoSize = false, Height = 30, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            numDayK = Num(1900, 6500, 0, 100, 70); numNightK = Num(1900, 6500, 0, 100, 70);
            swDay = new Panel { Size = new Size(26, 22), BorderStyle = BorderStyle.FixedSingle, Anchor = AnchorStyles.Left, Margin = new Padding(6, 4, 3, 3) };
            swNight = new Panel { Size = new Size(26, 22), BorderStyle = BorderStyle.FixedSingle, Anchor = AnchorStyles.Left, Margin = new Padding(6, 4, 3, 3) };
            g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Span(g, chkColor, 0, 0, 5);
            g.Controls.Add(L("Daytime"), 0, 1); g.Controls.Add(trkDayK, 1, 1); g.Controls.Add(numDayK, 2, 1); g.Controls.Add(L("K"), 3, 1); g.Controls.Add(swDay, 4, 1);
            g.Controls.Add(L("Night"), 0, 2); g.Controls.Add(trkNightK, 1, 2); g.Controls.Add(numNightK, 2, 2); g.Controls.Add(L("K"), 3, 2); g.Controls.Add(swNight, 4, 2);
            Link(trkDayK, numDayK); Link(trkNightK, numNightK);
            numDayK.ValueChanged += delegate { UpdateSwatches(); };
            numNightK.ValueChanged += delegate { UpdateSwatches(); };
            chkColor.CheckedChanged += delegate { UpdateColorEnabled(); Changed(); };

            var presets = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
            presets.Controls.Add(L("Night presets:"));
            foreach (var p in new[] { new KeyValuePair<string, int>("Mild 5000 K", 5000), new KeyValuePair<string, int>("Warm 4200 K", 4200),
                                      new KeyValuePair<string, int>("Candle 3000 K", 3000), new KeyValuePair<string, int>("Ember 2300 K", 2300) })
            {
                int k = p.Value;
                var b = new Button { Text = p.Key, AutoSize = true, MinimumSize = new Size(90, 26) };
                b.Click += delegate { numNightK.Value = k; };
                presets.Controls.Add(b);
            }
            Span(g, presets, 0, 3, 5);
            AddRow(body, Group("Color temperature", g), false);

            AddRow(body, Hint("6500 K is neutral white. Lower values remove blue light and look warmer. The color follows the same "
                + "sun-elevation transition as brightness (Brightness tab).\r\n\r\n"
                + "Applied through the graphics card gamma ramp on all monitors that are set to be dimmed. "
                + "Turn off Windows \"Night light\" when using this so the two don't fight. Not available while HDR is on."), false);
            return tp;
        }

        void UpdateSwatches()
        {
            swDay.BackColor = KelvinColor((double)numDayK.Value);
            swNight.BackColor = KelvinColor((double)numNightK.Value);
            Changed();
        }

        void UpdateColorEnabled()
        {
            bool on = chkColor.Checked;
            trkDayK.Enabled = trkNightK.Enabled = numDayK.Enabled = numNightK.Enabled = on;
        }

        static Color KelvinColor(double k)
        {
            double r, g, b;
            GammaController.KelvinToRgb(k, out r, out g, out b);
            return Color.FromArgb((int)(r * 255), (int)(g * 255), (int)(b * 255));
        }

        // =====================================================================
        // Monitors
        // =====================================================================
        TabPage BuildMonitors()
        {
            TableLayoutPanel body;
            var tp = Page("Monitors", out body);

            AddRow(body, Hint("Hardware (DDC/CI) changes the monitor's real backlight. That's the best option and also saves power. "
                + "If a monitor isn't detected, turn on \"DDC/CI\" in its on-screen menu and click Rescan. "
                + "Software methods work on any screen but only darken the picture.\r\n"
                + "Output range maps the dimmer's 0-100% onto each monitor. On first detection the top of the range is set to the "
                + "monitor's current brightness, so the daytime look stays as you had it."), false);

            monitorList = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0) };
            monitorList.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddRow(body, monitorList, false);

            var bar = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
            var btnRescan = new Button { Text = "Rescan monitors", AutoSize = true, MinimumSize = new Size(120, 28) };
            var btnIdAll = new Button { Text = "Identify all", AutoSize = true, MinimumSize = new Size(100, 28) };
            var btnUnlock = new Button { Text = "Unlock full gamma range...", AutoSize = true, MinimumSize = new Size(160, 28) };
            btnRescan.Click += delegate { engine.RefreshDisplays(); };
            btnIdAll.Click += delegate { foreach (var d in engine.Displays) new IdentifyForm(d).Show(); };
            btnUnlock.Click += delegate { UnlockGamma(); };
            tips.SetToolTip(btnUnlock, "By default Windows only lets the gamma ramp dim to about 25% brightness. This sets GdiIcmGammaRange=256 (needs admin).");
            bar.Controls.Add(btnRescan); bar.Controls.Add(btnIdAll); bar.Controls.Add(btnUnlock);
            AddRow(body, bar, false);

            lblGammaState = Hint("");
            AddRow(body, lblGammaState, false);

            BuildMonitorRows(engine.Settings);
            return tp;
        }

        void BuildMonitorRows(AppSettings s)
        {
            monitorList.SuspendLayout();
            foreach (Control c in monitorList.Controls) c.Dispose();
            monitorList.Controls.Clear();
            monitorList.RowStyles.Clear();
            monitorRows.Clear();

            int row = 0;
            foreach (var d in engine.Displays)
            {
                var ms = s.GetMonitor(d.Id) ?? new MonitorSettings { Id = d.Id, Name = d.FriendlyName };
                var r = new MonitorRow { Display = d };
                var g = Grid(4);
                g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

                r.Enabled = new CheckBox { Text = "Dim this monitor", AutoSize = true, Checked = ms.Enabled, Margin = new Padding(3, 6, 12, 3) };
                r.Method = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, Margin = new Padding(3, 4, 3, 3) };
                foreach (var it in Methods) r.Method.Items.Add(it);
                r.Method.SelectedIndex = Math.Max(0, Array.FindIndex(Methods, it => it.Value == ms.Method));
                var btnId = new Button { Text = "Identify", AutoSize = true, MinimumSize = new Size(80, 26) };
                var disp = d;
                btnId.Click += delegate { new IdentifyForm(disp).Show(); };

                g.Controls.Add(r.Enabled, 0, 0); g.Controls.Add(L("Method"), 1, 0); g.Controls.Add(r.Method, 2, 0); g.Controls.Add(btnId, 3, 0);

                var range = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
                r.Min = Num(0, 99, 0, 1, 56); r.Max = Num(1, 100, 0, 1, 56);
                r.Min.Value = ms.Min; r.Max.Value = Math.Max(1, ms.Max);
                range.Controls.Add(L("Output range"));
                range.Controls.Add(r.Min); range.Controls.Add(L("% to"));
                range.Controls.Add(r.Max); range.Controls.Add(L("%"));
                tips.SetToolTip(r.Min, "Output used when the dimmer asks for 0%. Raise it if this monitor gets too dark.");
                tips.SetToolTip(r.Max, "Output used when the dimmer asks for 100%. Lower it to tame a monitor that's brighter than the others.");
                Span(g, range, 0, 1, 4);

                r.Status = new Label { AutoSize = true, ForeColor = Color.FromArgb(70, 76, 86), Margin = new Padding(3, 2, 3, 2), MaximumSize = new Size(580, 0) };
                Span(g, r.Status, 0, 2, 4);

                r.Enabled.CheckedChanged += delegate { Changed(); };
                r.Method.SelectedIndexChanged += delegate { Changed(); };
                r.Min.ValueChanged += delegate { Changed(); };
                r.Max.ValueChanged += delegate { Changed(); };

                string title = d.DisplayLabel + "   " + d.Bounds.Width + " x " + d.Bounds.Height;
                var box = Group(title, g);
                box.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
                monitorList.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                monitorList.Controls.Add(box, 0, row++);
                monitorRows.Add(r);
            }
            monitorList.RowCount = Math.Max(1, row);
            monitorList.ResumeLayout(true);
            UpdateMonitorStatus();
        }

        void UpdateMonitorStatus()
        {
            foreach (var r in monitorRows) r.Status.Text = engine.GetStatus(r.Display);
            int range = 0;
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM"))
                    if (k != null) range = Convert.ToInt32(k.GetValue("GdiIcmGammaRange", 0));
            }
            catch { }
            lblGammaState.Text = range >= 256
                ? "Windows gamma range: unlocked (software gamma can dim all the way)."
                : "Windows gamma range: default. Gamma can dim to about 25% brightness; below that the overlay takes over automatically.";
        }

        void UnlockGamma()
        {
            if (MessageBox.Show(this, "This sets the registry value\r\n\r\nHKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\ICM\\GdiIcmGammaRange = 256\r\n\r\n"
                + "so the gamma ramp can dim below ~50%. Windows will ask for administrator permission. You may need to sign out and back in "
                + "before it takes effect.\r\n\r\nContinue?", "Unlock full gamma range", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            try
            {
                var psi = new ProcessStartInfo("reg.exe", "add \"HKLM\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\ICM\" /v GdiIcmGammaRange /t REG_DWORD /d 256 /f")
                { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
                using (var p = Process.Start(psi)) { if (p != null) p.WaitForExit(15000); }
                UpdateMonitorStatus();
            }
            catch (System.ComponentModel.Win32Exception) { /* UAC cancelled */ }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Unlock failed", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        // =====================================================================
        // General
        // =====================================================================
        TabPage BuildGeneral()
        {
            TableLayoutPanel body;
            var tp = Page("General", out body);

            var g = Grid(3);
            chkStartup = new CheckBox { Text = "Start automatically when I sign in to Windows", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
            chkRestore = new CheckBox { Text = "Restore normal (daytime) brightness when the app exits", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
            chkResetAdj = new CheckBox { Text = "Clear manual brighter/dimmer adjustments at sunrise and sunset", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
            numFade = Num(0.5m, 50, 1, 0.5m, 70);
            Span(g, chkStartup, 0, 0, 3);
            Span(g, chkRestore, 0, 1, 3);
            Span(g, chkResetAdj, 0, 2, 3);
            g.Controls.Add(L("Fade speed"), 0, 3); g.Controls.Add(numFade, 1, 3); g.Controls.Add(L("% per second"), 2, 3);
            Span(g, Hint("How quickly jumps are animated, e.g. after waking from sleep, when pausing or when you change settings. "
                + "The normal sunrise/sunset change is always gradual."), 0, 4, 3);
            AddRow(body, Group("Behavior", g), false);

            var a = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
            var version = typeof(SettingsForm).Assembly.GetName().Version;
            a.Controls.Add(new Label { AutoSize = true, Text = "Location Dimmer " + version.ToString(3), Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(3, 4, 3, 2) });
            a.Controls.Add(Hint("Sun position: NOAA solar equations, calculated locally. Weather and place search: Open-Meteo.com (free, no account). "
                + "Only your coordinates are sent, and only when weather or search is used.\r\n"
                + "Tray: left-click opens this window, right-click opens the menu."));
            var link = new LinkLabel { Text = "Open settings and log folder", AutoSize = true, Margin = new Padding(3, 2, 3, 3) };
            link.LinkClicked += delegate { try { Process.Start("explorer.exe", "\"" + Paths.DataDir + "\""); } catch { } };
            a.Controls.Add(link);
            AddRow(body, Group("About", a), false);
            return tp;
        }

        // =====================================================================
        // Load / collect / apply
        // =====================================================================
        void LoadFrom(AppSettings s)
        {
            loading = true;
            try
            {
                if (s.HasLocation)
                {
                    numLat.Value = (decimal)Math.Round(s.Latitude, 4);
                    numLon.Value = (decimal)Math.Round(s.Longitude, 4);
                }
                txtPlace.Text = s.LocationName ?? "";
                lblLocStatus.Text = s.HasLocation ? "" : "No location yet. Search for your city, or use Windows location.";

                numDay.Value = s.DayBrightness; numNight.Value = s.NightBrightness;
                numNightElev.Value = (decimal)Math.Max(-18, Math.Min(10, s.NightElevation));
                numDayElev.Value = (decimal)Math.Max(-10, Math.Min(45, s.DayElevation));
                chkSmooth.Checked = s.SmoothCurve;
                chkWeather.Checked = s.WeatherEnabled;
                numCloud.Value = s.CloudStrength; numCloud.Enabled = s.WeatherEnabled;

                chkColor.Checked = s.ColorEnabled;
                numDayK.Value = s.DayKelvin; numNightK.Value = s.NightKelvin;
                UpdateColorEnabled();
                swDay.BackColor = KelvinColor(s.DayKelvin);
                swNight.BackColor = KelvinColor(s.NightKelvin);

                chkStartup.Checked = s.StartWithWindows;
                chkRestore.Checked = s.RestoreOnExit;
                chkResetAdj.Checked = s.ResetAdjustAtSunEvents;
                numFade.Value = (decimal)Math.Max(0.5, Math.Min(50, s.FadeSpeed));
            }
            finally { loading = false; }
        }

        AppSettings Collect()
        {
            var s = engine.Settings.Clone();
            s.Latitude = (double)numLat.Value;
            s.Longitude = (double)numLon.Value;
            s.HasLocation = !(numLat.Value == 0 && numLon.Value == 0);
            s.LocationName = txtPlace.Text.Trim();
            s.DayBrightness = (int)numDay.Value;
            s.NightBrightness = (int)numNight.Value;
            s.NightElevation = (double)numNightElev.Value;
            s.DayElevation = (double)numDayElev.Value;
            s.SmoothCurve = chkSmooth.Checked;
            s.WeatherEnabled = chkWeather.Checked;
            s.CloudStrength = (int)numCloud.Value;
            s.ColorEnabled = chkColor.Checked;
            s.DayKelvin = (int)numDayK.Value;
            s.NightKelvin = (int)numNightK.Value;
            s.StartWithWindows = chkStartup.Checked;
            s.RestoreOnExit = chkRestore.Checked;
            s.ResetAdjustAtSunEvents = chkResetAdj.Checked;
            s.FadeSpeed = (double)numFade.Value;
            foreach (var r in monitorRows)
            {
                var ms = s.GetMonitor(r.Display.Id);
                if (ms == null) { ms = new MonitorSettings { Id = r.Display.Id, Name = r.Display.FriendlyName }; s.Monitors.Add(ms); }
                ms.Enabled = r.Enabled.Checked;
                ms.Method = ((Item)r.Method.SelectedItem).Value;
                ms.Min = (int)r.Min.Value;
                ms.Max = (int)r.Max.Value;
            }
            s.Sanitize();
            return s;
        }

        void ApplyNow()
        {
            var s = Collect();
            if (s.DayElevation <= s.NightElevation)
            {
                MessageBox.Show(this, "The \"full day\" angle must be higher than the \"full night\" angle.", "Check transition", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                Tabs.SelectedIndex = 2;
                return;
            }
            engine.ApplySettings(s);
            UpdateLive();
            UpdatePreview();
        }

        // =====================================================================
        // Live refresh
        // =====================================================================
        void UpdatePreview()
        {
            var s = Collect();
            chartOverview.SetData(s, engine.CloudCover);
            chartBrightness.SetData(s, engine.CloudCover);
            lblSunInfo.Text = SunInfo(s);
        }

        static string T(DateTime? t) { return t.HasValue ? t.Value.ToString("HH:mm") : "--:--"; }
        const string Deg = "°";
        const string Sep = "  ·  ";

        static string SunInfo(AppSettings s)
        {
            if (!s.HasLocation) return "Set a location to see sunrise and sunset.";
            DateTime today = DateTime.Now.Date;
            var rise = SunCalc.FindCrossing(today, s.Latitude, s.Longitude, SunCalc.SunriseElevation, true);
            var set = SunCalc.FindCrossing(today, s.Latitude, s.Longitude, SunCalc.SunriseElevation, false);
            var dimEnd = SunCalc.FindCrossing(today, s.Latitude, s.Longitude, s.DayElevation, true);
            var dimStart = SunCalc.FindCrossing(today, s.Latitude, s.Longitude, s.DayElevation, false);
            var nightStart = SunCalc.FindCrossing(today, s.Latitude, s.Longitude, s.NightElevation, false);
            var nightEnd = SunCalc.FindCrossing(today, s.Latitude, s.Longitude, s.NightElevation, true);
            double now = SunCalc.Elevation(DateTime.UtcNow, s.Latitude, s.Longitude);
            double max = SunCalc.MaxElevation(today, s.Latitude, s.Longitude);

            string dayLen;
            if (rise.HasValue && set.HasValue && set > rise) { var len = set.Value - rise.Value; dayLen = (int)len.TotalHours + " h " + len.Minutes + " min"; }
            else dayLen = max > SunCalc.SunriseElevation ? "sun up all day" : "sun stays below the horizon";

            return "Sunrise " + T(rise) + "     Sunset " + T(set) + "     Day length " + dayLen + "\r\n"
                 + "Sun now " + now.ToString("0.0", CultureInfo.CurrentCulture) + Deg + "     Highest today " + max.ToString("0.0", CultureInfo.CurrentCulture) + Deg + "\r\n"
                 + "Brightening: " + T(nightEnd) + " to " + T(dimEnd) + "     Dimming: " + T(dimStart) + " to " + T(nightStart)
                 + (max < s.DayElevation ? "\r\n(The sun never reaches the full-day angle today, so the day level isn't fully reached.)" : "");
        }

        void UpdateLive()
        {
            if (IsDisposed) return;
            liveTicks++;
            var s = engine.Settings;
            if (!engine.HasLocation)
            {
                lblBig.Text = "--";
                lblState.Text = "No location set";
                lblSunLine.Text = "Open the Location tab to choose where you are.";
                lblAdjust.Text = "";
            }
            else
            {
                lblBig.Text = Math.Round(engine.CurrentBrightness) + "%";
                string phase = engine.Phase == SunPhase.Day ? "Daytime" : engine.Phase == SunPhase.Night ? "Night" : "Twilight";
                string state = engine.Paused ? "Paused" + (engine.PausedUntil.HasValue ? " until " + engine.PausedUntil.Value.ToLocalTime().ToString("HH:mm") : "") : phase;
                lblState.Text = state + Sep + "sun at " + engine.Elevation.ToString("0.0", CultureInfo.CurrentCulture) + Deg
                    + (s.ColorEnabled ? Sep + Math.Round(engine.CurrentKelvin / 50) * 50 + " K" : "");
                lblSunLine.Text = (string.IsNullOrEmpty(s.LocationName) ? "" : s.LocationName + Sep)
                    + "Sunrise " + T(engine.Sunrise) + ", sunset " + T(engine.Sunset);
                string adj = engine.Adjustment != 0 ? "Manual adjustment " + (engine.Adjustment > 0 ? "+" : "") + engine.Adjustment + "%" : "";
                string cl = s.WeatherEnabled ? (engine.CloudCover.HasValue ? "Cloud cover " + Math.Round(engine.CloudCover.Value) + "%" : "Cloud cover unknown") : "";
                lblAdjust.Text = string.Join(Sep, new List<string>(new[] { adj, cl }).FindAll(x => x.Length > 0).ToArray());
            }
            btnPause.Text = engine.Paused ? "Resume dimming" : "Pause dimming";
            btnResetAdj.Enabled = engine.Adjustment != 0;

            if (!s.WeatherEnabled) lblWeather.Text = "Weather adjustment is off.";
            else if (engine.CloudCover.HasValue) lblWeather.Text = "Current cloud cover: " + Math.Round(engine.CloudCover.Value) + "% (updated " + engine.CloudTime.ToLocalTime().ToString("HH:mm") + ")";
            else if (!string.IsNullOrEmpty(engine.WeatherError)) lblWeather.Text = "Weather unavailable: " + engine.WeatherError;
            else lblWeather.Text = engine.HasLocation ? "Fetching cloud cover..." : "Cloud cover is fetched once a location is set.";

            UpdateMonitorStatus();
            if (liveTicks % 30 == 0) UpdatePreview(); // move the "now" marker
        }
    }

    /// <summary>Big number shown on a display for two seconds.</summary>
    sealed class IdentifyForm : Form
    {
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 2200 };

        public IdentifyForm(DisplayInfo d)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(37, 99, 235);
            ForeColor = Color.White;
            var size = new Size(Math.Min(420, d.Bounds.Width / 3), Math.Min(260, d.Bounds.Height / 3));
            Bounds = new Rectangle(d.Bounds.Left + (d.Bounds.Width - size.Width) / 2, d.Bounds.Top + (d.Bounds.Height - size.Height) / 2, size.Width, size.Height);
            var num = new Label { Text = d.Index.ToString(), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI Semibold", 72f) };
            var name = new Label { Text = d.FriendlyName, Dock = DockStyle.Bottom, Height = 40, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 13f) };
            Controls.Add(num); Controls.Add(name);
            timer.Tick += delegate { timer.Stop(); Close(); };
            timer.Start();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnFormClosed(FormClosedEventArgs e) { timer.Dispose(); base.OnFormClosed(e); }
    }
}

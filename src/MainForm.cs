using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace AntDisplay
{
    public class WindowItem
    {
        public IntPtr Handle;
        public string Title;
        public override string ToString() { return Title; }
    }

    public class MainForm : Form
    {
        private readonly SystemStats _stats = new SystemStats();
        private readonly MultiDisplayManager _mgr;
        private readonly string _baseDir;

        private CaptureRegionOverlay _overlay;
        private NotifyIcon _trayIcon;
        private Icon _appIcon;
        private bool _forceExit = false;
        private volatile bool _updatingUi = false;

        // UI Theme (VIBGYOR + Pink + Colorful)
        private UiThemeMode _uiTheme = UiThemeMode.Blue;
        private double _colorPhase = 0.0;
        private System.Windows.Forms.Timer _themeTimer;
        private System.Windows.Forms.Timer _uiRefreshTimer;

        private readonly List<RoundedPanel> _themedPanels = new List<RoundedPanel>();
        private readonly List<RoundedComboBox> _themedCombos = new List<RoundedComboBox>();
        private readonly List<RoundedFieldHost> _themedFields = new List<RoundedFieldHost>();
        private readonly List<RoundedButton> _themedAccentButtons = new List<RoundedButton>();
        private readonly List<RoundedButton> _allButtons = new List<RoundedButton>();
        private RoundedButton _tabBtnMain;
        private RoundedButton _tabBtnSync;
        private Panel _pageMain;
        private Panel _pageSync;
        private int _activeTabIndex = 0;

        private static readonly int[] AutoRefreshOptions = new[] { 0, 1, 2, 5, 10, 15, 30, 45, 60 };
        private static readonly string[] DefaultResolutions = new[]
        {
            "320x320", "240x320", "320x240", "240x240",
            "480x272", "480x320", "320x480", "480x480",
            "800x480", "1280x480", "1920x480"
        };

        // Top Bar Controls
        private RoundedPanel _topBar;
        private RoundedComboBox _cmbDisplays;
        private RoundedButton _btnScan;
        private RoundedButton _btnAddSlot;
        private RoundedButton _btnRemoveDisplay;
        private Label _lblUiTheme;
        private RoundedComboBox _cmbUiTheme;

        // Left Panel Controls
        private RoundedPanel _leftPanel;
        private Label _lblPrevTitle;
        private RoundedPanel _previewFrame;
        private PictureBox _previewBox;
        private Label _lblStatus;
        private Label _lblMetrics;
        private RoundedButton _btnConnect;
        private RoundedButton _btnStream;
        private RoundedButton _btnReset;
        private RoundedButton _btnClear;
        private RoundedButton _btnSingleFrame;
        private RoundedButton _btnRefreshUsb;
        private Label _lblBrightness;
        private TrackBar _trkBrightness;
        private Label _lblBrightnessVal;

        // Main Tab Controls
        private RoundedPanel _rightShell;
        private RoundedComboBox _cmbMode;
        private Label _lblRot;
        private RoundedComboBox _cmbRotation;
        private Label _lblFps;
        private RoundedFieldHost _numFpsHost;
        private NumericUpDown _numFps;
        private Label _lblAutoRef;
        private RoundedComboBox _cmbAutoRefresh;
        private RoundedComboBox _cmbScale;
        private CheckBox _chkCursor;
        private Panel _pnlDynamic;

        // Mode Sub-panels
        private GroupBox _grpHud;
        private RoundedComboBox _cmbHudStyle;
        private RoundedButton _btnHudAccent;
        private RoundedButton _btnHudTxt;
        private RoundedFieldHost _txtHudBgHost;
        private TextBox _txtHudBgPath;
        private RoundedButton _btnHudBrowse;
        private RoundedButton _btnHudClear;
        private TrackBar _trkHudOpacity;
        private Label _lblHudOpacity;
        private CheckBox _chkCosmicBg;
        private CheckBox _chkTextShadow;
        private RoundedComboBox _cmbSlotPrimary, _cmbSlot1, _cmbSlot2, _cmbSlot3, _cmbSlot4;
        private Label _lblHudTelemetry;

        private GroupBox _grpRegion;
        private RoundedButton _btnToggleOverlay;
        private NumericUpDown _numRegX, _numRegY, _numRegW, _numRegH;
        private Label _lblRegHint;

        private GroupBox _grpMonitor;
        private RoundedComboBox _cmbMonitor;

        private GroupBox _grpWindow;
        private RoundedComboBox _cmbWindow;
        private RoundedButton _btnRefreshWin;

        private GroupBox _grpText;
        private RoundedFieldHost _txtCustomHost;
        private TextBox _txtCustom;
        private NumericUpDown _numFontSize;
        private Label _lblTextHint;

        private GroupBox _grpImage;
        private RoundedFieldHost _txtImageHost;
        private TextBox _txtImagePath;
        private RoundedButton _btnImageBrowse;

        // Hardware & Sync Tab Controls
        private RoundedPanel _hwCard;
        private RoundedComboBox _cmbDriver;
        private RoundedButton _btnAutoDetect;
        private RoundedComboBox _cmbResolution;
        private RoundedFieldHost _txtDevicePathHost;
        private TextBox _txtDevicePath;
        private RoundedButton _btnSaveHw;
        private RoundedComboBox _cmbGpuSource;
        private RoundedComboBox _cmbGpuAdapter;
        private readonly List<string> _gpuAdapterNames = new List<string>();
        private readonly List<RoundedButton> _presetButtons = new List<RoundedButton>();
        private RoundedComboBox _cmbWireFmt;
        private RoundedComboBox _cmbBlockSize;
        private NumericUpDown _numBlockDelay;
        private CheckBox _chkPreReset;
        private CheckBox _chkPostReset;
        private CheckBox _chkPre0x70;
        private CheckBox _chkReadAck;
        private CheckBox _chkReset60;
        private CheckBox _chkVFlip;
        private Label _lblDiagReply;

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string AppID);

        public MainForm(string baseDir = null)
        {
            _baseDir = (!string.IsNullOrEmpty(baseDir) && Directory.Exists(baseDir))
                ? baseDir
                : Environment.CurrentDirectory;

            _mgr = new MultiDisplayManager(_baseDir, _stats);
            Enum.TryParse(_mgr.State.UiTheme ?? "Blue", true, out _uiTheme);

            InitializeUi();
            PopulateDisplaySelector();
            ApplyActiveDisplayToUi();
            ApplyThemeColors();

            foreach (var inst in _mgr.Instances)
            {
                inst.StartWorker();
                inst.TryConnect();
            }
            RefreshConnectionUi();

            _uiRefreshTimer = new System.Windows.Forms.Timer { Interval = 100 };
            _uiRefreshTimer.Tick += (s, e) => RefreshLivePreviewAndMetrics();
            _uiRefreshTimer.Start();

            _themeTimer = new System.Windows.Forms.Timer { Interval = 85 };
            _themeTimer.Tick += (s, e) =>
            {
                if (_uiTheme == UiThemeMode.Colorful)
                {
                    foreach (var cmb in _themedCombos)
                        if (cmb.DroppedDown) return;
                    _colorPhase = (_colorPhase + 0.015) % 1.0;
                    ApplyThemeColors();
                }
            };
            _themeTimer.Start();
        }

        private DisplayInstance Active
        {
            get
            {
                if (_mgr.Instances.Count == 0) return null;
                int idx = Math.Max(0, Math.Min(_mgr.Instances.Count - 1, _mgr.State.SelectedDisplayIndex));
                return _mgr.Instances[idx];
            }
        }

        private void InitializeUi()
        {
            Text = "AddonCaseScreens (ACS) — Universal USB & Cabinet Display Controller";
            Size = new Size(944, 710);
            MinimumSize = new Size(920, 680);
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(12, 18, 32);
            ForeColor = Color.FromArgb(241, 245, 249);
            Font = new Font("Segoe UI", 9.5f);

            string icoPath = Path.Combine(_baseDir, "assets", "app.ico");
            try { if (File.Exists(icoPath)) _appIcon = new Icon(icoPath); } catch { }
            Icon = _appIcon ?? SystemIcons.Application;

            // Top Multi-Display & Theme Bar
            _topBar = MakePanel(14, 10, 900, 44, 12);
            Controls.Add(_topBar);

            _topBar.Controls.Add(new Label { Text = "Display:", Location = new Point(12, 12), AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) });
            _cmbDisplays = MakeCombo(74, 9, 286);
            _cmbDisplays.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi || _cmbDisplays.SelectedIndex < 0) return;
                _mgr.State.SelectedDisplayIndex = _cmbDisplays.SelectedIndex;
                _mgr.SaveState();
                ApplyActiveDisplayToUi();
                RefreshConnectionUi();
            };
            _topBar.Controls.Add(_cmbDisplays);

            _btnScan = MakeButton("+ Scan", 368, 8, 68, 28, Color.FromArgb(37, 99, 235), true);
            _btnScan.Click += (s, e) =>
            {
                int added = _mgr.ScanAndAddNewDisplays();
                PopulateDisplaySelector();
                RefreshConnectionUi();
                MessageBox.Show(added > 0 ? ("Added " + added + " newly connected display(s).") : "No additional unconfigured USB/Serial/HID displays found.",
                    "Scan Displays", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            _topBar.Controls.Add(_btnScan);

            _btnAddSlot = MakeButton("+ Add", 442, 8, 60, 28, Color.FromArgb(51, 65, 85), false);
            _btnAddSlot.Click += (s, e) =>
            {
                _mgr.AddManualDisplay(DriverKind.WchWinUsb);
                _mgr.State.SelectedDisplayIndex = _mgr.Instances.Count - 1;
                PopulateDisplaySelector();
                ApplyActiveDisplayToUi();
                RefreshConnectionUi();
            };
            _topBar.Controls.Add(_btnAddSlot);

            _btnRemoveDisplay = MakeButton("Del", 508, 8, 46, 28, Color.FromArgb(127, 29, 29), false);
            _btnRemoveDisplay.Click += (s, e) =>
            {
                if (_mgr.Instances.Count <= 1) return;
                _mgr.RemoveDisplay(_mgr.State.SelectedDisplayIndex);
                PopulateDisplaySelector();
                ApplyActiveDisplayToUi();
                RefreshConnectionUi();
            };
            _topBar.Controls.Add(_btnRemoveDisplay);

            _lblUiTheme = new Label { Text = "UI Theme:", Location = new Point(576, 12), AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
            _topBar.Controls.Add(_lblUiTheme);
            _cmbUiTheme = MakeCombo(656, 9, 230);
            _cmbUiTheme.Items.AddRange(new object[]
            {
                "Violet", "Indigo", "Blue", "Green", "Yellow", "Orange", "Red", "Pink", "Colorful (VIBGYOR Cycle)"
            });
            _cmbUiTheme.SelectedIndex = (int)_uiTheme;
            _cmbUiTheme.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi || _cmbUiTheme.SelectedIndex < 0) return;
                _uiTheme = (UiThemeMode)_cmbUiTheme.SelectedIndex;
                _mgr.State.UiTheme = _uiTheme.ToString();
                _mgr.SaveState();
                ApplyThemeColors();
            };
            _topBar.Controls.Add(_cmbUiTheme);

            // Left Panel (Preview + Transport)
            _leftPanel = MakePanel(14, 62, 348, 598, 14);
            Controls.Add(_leftPanel);

            _lblPrevTitle = new Label { Text = "Live Output Preview", Location = new Point(14, 10), AutoSize = true, ForeColor = Color.Cyan, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
            _leftPanel.Controls.Add(_lblPrevTitle);

            _previewFrame = MakePanel(13, 33, 322, 322, 10);
            _previewFrame.FillColor = Color.Black;
            _previewFrame.BackColor = Color.Black;
            _leftPanel.Controls.Add(_previewFrame);

            _previewBox = new PictureBox
            {
                Location = new Point(3, 3),
                Size = new Size(316, 316),
                BackColor = Color.Black,
                SizeMode = PictureBoxSizeMode.Zoom
            };
            _previewFrame.Controls.Add(_previewBox);

            _lblStatus = new Label { Location = new Point(14, 362), Size = new Size(320, 38), Text = "Status: Disconnected", ForeColor = Color.Orange };
            _leftPanel.Controls.Add(_lblStatus);

            _lblMetrics = new Label { Location = new Point(14, 400), Size = new Size(320, 20), Text = "FPS: 0.0  |  ACK: --", ForeColor = Color.LightGray };
            _leftPanel.Controls.Add(_lblMetrics);

            _btnConnect = MakeButton("Connect USB", 14, 426, 155, 34, Color.FromArgb(37, 99, 235), true);
            _btnConnect.Click += (s, e) => ToggleConnect();
            _leftPanel.Controls.Add(_btnConnect);

            _btnStream = MakeButton("Start Display", 177, 426, 155, 34, Color.FromArgb(16, 185, 129), false);
            _btnStream.Click += (s, e) => ToggleStreaming();
            _leftPanel.Controls.Add(_btnStream);

            _btnReset = MakeButton("Send Sync Reset", 14, 468, 155, 28, Color.FromArgb(51, 65, 85), false);
            _btnReset.Click += (s, e) => { var d = Active; if (d != null && d.Transport.IsConnected) d.Transport.ResetTransfer(); };
            _leftPanel.Controls.Add(_btnReset);

            _btnClear = MakeButton("Clear Screen", 177, 468, 155, 28, Color.FromArgb(51, 65, 85), false);
            _btnClear.Click += (s, e) => { var d = Active; if (d != null && d.Transport.IsConnected) d.Transport.ClearScreen(); };
            _leftPanel.Controls.Add(_btnClear);

            _btnSingleFrame = MakeButton("1 Frame & Pause", 14, 504, 155, 30, Color.FromArgb(109, 40, 217), false);
            _btnSingleFrame.Click += (s, e) => { var d = Active; if (d != null) d.SendSingleFrameAndPause(); };
            _leftPanel.Controls.Add(_btnSingleFrame);

            _btnRefreshUsb = MakeButton("Refresh USB Now", 177, 504, 155, 30, Color.FromArgb(14, 116, 144), true);
            _btnRefreshUsb.Click += (s, e) => { var d = Active; if (d != null) d.RefreshRequested = true; };
            _leftPanel.Controls.Add(_btnRefreshUsb);

            _lblBrightness = new Label { Text = "Brightness:", Location = new Point(14, 550), AutoSize = true };
            _leftPanel.Controls.Add(_lblBrightness);
            _trkBrightness = new TrackBar { Location = new Point(88, 544), Size = new Size(194, 32), Minimum = 10, Maximum = 255, Value = 180, TickStyle = TickStyle.None };
            _trkBrightness.Scroll += (s, e) =>
            {
                var d = Active;
                if (d == null) return;
                d.Cfg.Brightness = (byte)_trkBrightness.Value;
                _lblBrightnessVal.Text = d.Cfg.Brightness.ToString();
                if (d.Transport.IsConnected) d.Transport.SetBrightness(d.Cfg.Brightness);
                _mgr.SaveState();
            };
            _leftPanel.Controls.Add(_trkBrightness);

            _lblBrightnessVal = new Label { Text = "180", Location = new Point(288, 550), AutoSize = true };
            _leftPanel.Controls.Add(_lblBrightnessVal);

            // Right Rounded Shell + Custom Themed Pill Tabs
            _rightShell = MakePanel(374, 62, 540, 598, 14);
            Controls.Add(_rightShell);

            _tabBtnMain = new RoundedButton
            {
                Text = "Display Mode & Second Screen",
                Location = new Point(10, 10),
                Size = new Size(256, 34),
                CornerRadius = 10,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            _tabBtnSync = new RoundedButton
            {
                Text = "Drivers, Resolution & USB Sync",
                Location = new Point(274, 10),
                Size = new Size(256, 34),
                CornerRadius = 10,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Regular)
            };
            _tabBtnMain.Click += (s, e) => SelectTab(0);
            _tabBtnSync.Click += (s, e) => SelectTab(1);
            _rightShell.Controls.Add(_tabBtnMain);
            _rightShell.Controls.Add(_tabBtnSync);

            _pageMain = new Panel { Location = new Point(8, 48), Size = new Size(524, 542), BackColor = Color.FromArgb(26, 36, 54), AutoScroll = true, Visible = true };
            _pageSync = new Panel { Location = new Point(8, 48), Size = new Size(524, 542), BackColor = Color.FromArgb(26, 36, 54), AutoScroll = true, Visible = false };
            _rightShell.Controls.Add(_pageMain);
            _rightShell.Controls.Add(_pageSync);

            BuildMainTab(_pageMain);
            BuildSyncTab(_pageSync);
            LayoutResponsiveUi();

            // System Tray
            _trayIcon = new NotifyIcon
            {
                Text = "AddonCaseScreens (ACS)",
                Icon = _appIcon ?? SystemIcons.Application,
                Visible = true
            };
            var ctx = new ContextMenuStrip();
            ctx.Items.Add("Open Window", null, (s, e) => { Show(); WindowState = FormWindowState.Normal; Activate(); });
            ctx.Items.Add("Start / Pause Active Display", null, (s, e) => ToggleStreaming());
            ctx.Items.Add("Exit", null, (s, e) => { _forceExit = true; Close(); });
            _trayIcon.ContextMenuStrip = ctx;
            _trayIcon.DoubleClick += (s, e) => { Show(); WindowState = FormWindowState.Normal; Activate(); };
        }

        private void BuildMainTab(Control tab)
        {
            int y = 12;
            tab.Controls.Add(new Label { Text = "Display Mode:", Location = new Point(12, y + 4), AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) });
            _cmbMode = MakeCombo(118, y, 386);
            _cmbMode.Items.AddRange(new object[]
            {
                "Theme HUD / System Stats (Image/GIF + Overlay)",
                "Second Display: Draggable Screen Region",
                "Second Display: Full Monitor",
                "Second Display: App Window",
                "Custom Text / Live Tokens",
                "Static Image / Animated GIF",
                "Diagnostic Pattern (Sync Test)"
            });
            _cmbMode.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi || Active == null) return;
                lock (Active.SyncLock) Active.RenderCfg.Mode = (DisplayMode)_cmbMode.SelectedIndex;
                UpdateModePanels();
                _mgr.SaveState();
            };
            tab.Controls.Add(_cmbMode);

            y += 36;
            _lblRot = new Label { Text = "Rotation:", Location = new Point(12, y + 4), AutoSize = true };
            tab.Controls.Add(_lblRot);
            _cmbRotation = MakeCombo(74, y, 64);
            _cmbRotation.Items.AddRange(new object[] { "0°", "90°", "180°", "270°" });
            _cmbRotation.SelectedIndexChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.RenderCfg.RotationDegrees = _cmbRotation.SelectedIndex * 90; _mgr.SaveState(); };
            tab.Controls.Add(_cmbRotation);

            _lblFps = new Label { Text = "FPS:", Location = new Point(148, y + 4), AutoSize = true };
            tab.Controls.Add(_lblFps);
            _numFps = new NumericUpDown { Minimum = 1, Maximum = 30, Value = 10 };
            _numFps.ValueChanged += (s, e) => { if (_updatingUi || Active == null) return; Active.Cfg.TargetFps = (int)_numFps.Value; _mgr.SaveState(); };
            _numFpsHost = WrapField(_numFps, 182, y, 56, 26);
            tab.Controls.Add(_numFpsHost);

            _lblAutoRef = new Label { Text = "Auto-Refresh:", Location = new Point(248, y + 4), AutoSize = true };
            tab.Controls.Add(_lblAutoRef);
            _cmbAutoRefresh = MakeCombo(342, y, 162);
            _cmbAutoRefresh.Items.AddRange(new object[] { "Off", "1 min", "2 min", "5 min", "10 min", "15 min", "30 min", "45 min", "60 min" });
            _cmbAutoRefresh.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi || Active == null || _cmbAutoRefresh.SelectedIndex < 0) return;
                Active.Cfg.AutoRefreshMinutes = AutoRefreshOptions[_cmbAutoRefresh.SelectedIndex];
                Active.LastRefreshUtc = DateTime.UtcNow;
                _mgr.SaveState();
                RefreshConnectionUi();
            };
            tab.Controls.Add(_cmbAutoRefresh);

            y += 34;
            tab.Controls.Add(new Label { Text = "Aspect:", Location = new Point(12, y + 4), AutoSize = true });
            _cmbScale = MakeCombo(74, y, 210);
            _cmbScale.Items.AddRange(new object[] { "Original (Keep Ratio)", "Crop to Fit (Fill)", "Stretch to Fit" });
            _cmbScale.SelectedIndexChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.RenderCfg.ScaleMode = (MirrorScaleMode)_cmbScale.SelectedIndex; _mgr.SaveState(); };
            tab.Controls.Add(_cmbScale);

            _chkCursor = new CheckBox { Text = "Show Mouse Cursor", Location = new Point(300, y + 2), AutoSize = true, Checked = true };
            _chkCursor.CheckedChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.RenderCfg.ShowCursor = _chkCursor.Checked; _mgr.SaveState(); };
            tab.Controls.Add(_chkCursor);

            y += 36;
            _pnlDynamic = new Panel { Location = new Point(10, y), Size = new Size(496, 420) };
            tab.Controls.Add(_pnlDynamic);

            // 0. Theme HUD Panel
            _grpHud = new GroupBox { Text = "Theme HUD / Image+GIF Overlay Settings", Dock = DockStyle.Fill, ForeColor = Color.Cyan };
            _grpHud.Controls.Add(new Label { Text = "HUD Layout:", Location = new Point(12, 28), AutoSize = true, ForeColor = ForeColor });
            _cmbHudStyle = MakeCombo(114, 24, 224);
            _cmbHudStyle.Items.AddRange(new object[] { "Cyber Slant (Favorite)", "Quad Grid (2x2 Telemetry)", "Dual Split (CPU | GPU)", "Minimal Clock + Stats", "Classic Rounded Cards" });
            _cmbHudStyle.SelectedIndexChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.RenderCfg.DashboardStyle = (HudStyle)_cmbHudStyle.SelectedIndex; _mgr.SaveState(); };
            _grpHud.Controls.Add(_cmbHudStyle);

            _btnHudAccent = MakeButton("Accent", 346, 23, 66, 26, Color.FromArgb(14, 116, 144), true);
            _btnHudAccent.Click += (s, e) => { if (Active == null) return; var cd = new ColorDialog { Color = Active.RenderCfg.AccentColor }; if (cd.ShowDialog() == DialogResult.OK) { lock (Active.SyncLock) Active.RenderCfg.AccentColor = cd.Color; _mgr.SaveState(); } };
            _grpHud.Controls.Add(_btnHudAccent);

            _btnHudTxt = MakeButton("Text", 418, 23, 62, 26, Color.FromArgb(51, 65, 85), false);
            _btnHudTxt.Click += (s, e) => { if (Active == null) return; var cd = new ColorDialog { Color = Active.RenderCfg.TextColor }; if (cd.ShowDialog() == DialogResult.OK) { lock (Active.SyncLock) Active.RenderCfg.TextColor = cd.Color; _mgr.SaveState(); } };
            _grpHud.Controls.Add(_btnHudTxt);

            _grpHud.Controls.Add(new Label { Text = "Bg Image/GIF:", Location = new Point(12, 62), AutoSize = true, ForeColor = ForeColor });
            _txtHudBgPath = new TextBox { ReadOnly = true };
            _txtHudBgHost = WrapField(_txtHudBgPath, 114, 58, 224, 26);
            _grpHud.Controls.Add(_txtHudBgHost);

            _btnHudBrowse = MakeButton("Browse", 346, 58, 66, 26, Color.FromArgb(37, 99, 235), true);
            _btnHudBrowse.Click += (s, e) =>
            {
                if (Active == null) return;
                using (var ofd = new OpenFileDialog { Filter = "Images & GIFs|*.png;*.jpg;*.jpeg;*.bmp;*.gif" })
                {
                    if (ofd.ShowDialog() == DialogResult.OK)
                    {
                        _txtHudBgPath.Text = ofd.FileName;
                        lock (Active.SyncLock) Active.RenderCfg.DashboardBgPath = ofd.FileName;
                        _mgr.SaveState();
                    }
                }
            };
            _grpHud.Controls.Add(_btnHudBrowse);

            _btnHudClear = MakeButton("Clear", 418, 58, 62, 26, Color.FromArgb(51, 65, 85), false);
            _btnHudClear.Click += (s, e) => { if (Active == null) return; _txtHudBgPath.Text = ""; lock (Active.SyncLock) Active.RenderCfg.DashboardBgPath = ""; _mgr.SaveState(); };
            _grpHud.Controls.Add(_btnHudClear);

            _grpHud.Controls.Add(new Label { Text = "Card Opacity:", Location = new Point(12, 98), AutoSize = true, ForeColor = ForeColor });
            _trkHudOpacity = new TrackBar { Location = new Point(110, 92), Size = new Size(315, 30), Minimum = 0, Maximum = 100, Value = 78, TickStyle = TickStyle.None };
            _lblHudOpacity = new Label { Text = "78%", Location = new Point(432, 98), AutoSize = true, ForeColor = Color.Cyan };
            _trkHudOpacity.Scroll += (s, e) =>
            {
                _lblHudOpacity.Text = _trkHudOpacity.Value + "%";
                if (!_updatingUi && Active != null) { lock (Active.SyncLock) Active.RenderCfg.HudOpacityPercent = _trkHudOpacity.Value; _mgr.SaveState(); }
            };
            _grpHud.Controls.Add(_trkHudOpacity);
            _grpHud.Controls.Add(_lblHudOpacity);

            _chkCosmicBg = new CheckBox { Text = "Cosmic Backdrop (if no image)", Location = new Point(14, 128), AutoSize = true, ForeColor = ForeColor, Checked = true };
            _chkCosmicBg.CheckedChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.RenderCfg.DashboardUseCosmicFallback = _chkCosmicBg.Checked; _mgr.SaveState(); };
            _grpHud.Controls.Add(_chkCosmicBg);

            _chkTextShadow = new CheckBox { Text = "Text Drop-Shadow (clear over GIFs)", Location = new Point(236, 128), AutoSize = true, ForeColor = ForeColor, Checked = true };
            _chkTextShadow.CheckedChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.RenderCfg.HudTextShadow = _chkTextShadow.Checked; _mgr.SaveState(); };
            _grpHud.Controls.Add(_chkTextShadow);

            _grpHud.Controls.Add(new Label { Text = "Customized Telemetry Slots:", Location = new Point(12, 158), AutoSize = true, ForeColor = Color.LightSkyBlue, Font = new Font("Segoe UI", 9f, FontStyle.Bold) });
            _cmbSlotPrimary = AddHudSlotCombo(_grpHud, "Gauge / Ring:", 184, (cfg, val) => cfg.SlotPrimary = val);
            _cmbSlot1 = AddHudSlotCombo(_grpHud, "Slot 1 (Left / TL):", 218, (cfg, val) => cfg.Slot1 = val);
            _cmbSlot2 = AddHudSlotCombo(_grpHud, "Slot 2 (Mid-R / TR):", 252, (cfg, val) => cfg.Slot2 = val);
            _cmbSlot3 = AddHudSlotCombo(_grpHud, "Slot 3 (Bot-R / BL):", 286, (cfg, val) => cfg.Slot3 = val);
            _cmbSlot4 = AddHudSlotCombo(_grpHud, "Slot 4 (Pill / BR):", 320, (cfg, val) => cfg.Slot4 = val);

            _lblHudTelemetry = new Label { Location = new Point(12, 358), Size = new Size(470, 52), ForeColor = Color.LightGray, Text = "Sampling system sensors..." };
            _grpHud.Controls.Add(_lblHudTelemetry);
            _pnlDynamic.Controls.Add(_grpHud);

            // 1. Screen Region Panel
            _grpRegion = new GroupBox { Text = "Capture Screen Region (Second Display Box)", Dock = DockStyle.Fill, ForeColor = Color.Cyan };
            _btnToggleOverlay = MakeButton("Show / Move Capture Box on Screen", 14, 28, 280, 34, Color.FromArgb(14, 116, 144), true);
            _btnToggleOverlay.Click += (s, e) => ToggleOverlay();
            _grpRegion.Controls.Add(_btnToggleOverlay);

            _numRegX = new NumericUpDown { Minimum = -4000, Maximum = 8000, Value = 100 };
            _numRegY = new NumericUpDown { Minimum = -4000, Maximum = 8000, Value = 100 };
            _numRegW = new NumericUpDown { Minimum = 32, Maximum = 4000, Value = 480 };
            _numRegH = new NumericUpDown { Minimum = 32, Maximum = 4000, Value = 480 };
            _grpRegion.Controls.Add(new Label { Text = "X:", Location = new Point(14, 80), AutoSize = true, ForeColor = ForeColor });
            _grpRegion.Controls.Add(WrapField(_numRegX, 38, 76, 76, 26));
            _grpRegion.Controls.Add(new Label { Text = "Y:", Location = new Point(126, 80), AutoSize = true, ForeColor = ForeColor });
            _grpRegion.Controls.Add(WrapField(_numRegY, 150, 76, 76, 26));
            _grpRegion.Controls.Add(new Label { Text = "W:", Location = new Point(238, 80), AutoSize = true, ForeColor = ForeColor });
            _grpRegion.Controls.Add(WrapField(_numRegW, 264, 76, 76, 26));
            _grpRegion.Controls.Add(new Label { Text = "H:", Location = new Point(350, 80), AutoSize = true, ForeColor = ForeColor });
            _grpRegion.Controls.Add(WrapField(_numRegH, 376, 76, 76, 26));

            EventHandler regChanged = (s, e) =>
            {
                if (_updatingUi || Active == null) return;
                lock (Active.SyncLock) Active.RenderCfg.CaptureRegion = new Rectangle((int)_numRegX.Value, (int)_numRegY.Value, (int)_numRegW.Value, (int)_numRegH.Value);
                _mgr.SaveState();
            };
            _numRegX.ValueChanged += regChanged;
            _numRegY.ValueChanged += regChanged;
            _numRegW.ValueChanged += regChanged;
            _numRegH.ValueChanged += regChanged;

            _lblRegHint = new Label
            {
                Location = new Point(14, 120), Size = new Size(460, 80), ForeColor = Color.LightGray,
                Text = "Place the transparent capture frame over Spotify, Discord, YouTube, or any corner of your screen. Hold Shift while resizing to snap to a 1:1 square."
            };
            _grpRegion.Controls.Add(_lblRegHint);
            _pnlDynamic.Controls.Add(_grpRegion);

            // 2. Full Monitor Panel
            _grpMonitor = new GroupBox { Text = "Mirror Full Monitor", Dock = DockStyle.Fill, ForeColor = Color.Cyan };
            _cmbMonitor = MakeCombo(14, 34, 440);
            var screens = Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
                _cmbMonitor.Items.Add(string.Format("Display {0}: {1} ({2}x{3})", i + 1, screens[i].DeviceName, screens[i].Bounds.Width, screens[i].Bounds.Height));
            if (_cmbMonitor.Items.Count > 0) _cmbMonitor.SelectedIndex = 0;
            _cmbMonitor.SelectedIndexChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.RenderCfg.MonitorIndex = _cmbMonitor.SelectedIndex; _mgr.SaveState(); };
            _grpMonitor.Controls.Add(_cmbMonitor);
            _pnlDynamic.Controls.Add(_grpMonitor);

            // 3. App Window Panel
            _grpWindow = new GroupBox { Text = "Mirror Specific Application Window", Dock = DockStyle.Fill, ForeColor = Color.Cyan };
            _cmbWindow = MakeCombo(14, 34, 340);
            _cmbWindow.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi || Active == null) return;
                var item = _cmbWindow.SelectedItem as WindowItem;
                if (item != null) lock (Active.SyncLock) Active.RenderCfg.WindowHandle = item.Handle;
            };
            _grpWindow.Controls.Add(_cmbWindow);
            _btnRefreshWin = MakeButton("Refresh", 362, 33, 96, 28, Color.FromArgb(51, 65, 85), false);
            _btnRefreshWin.Click += (s, e) => RefreshWindowList();
            _grpWindow.Controls.Add(_btnRefreshWin);
            _pnlDynamic.Controls.Add(_grpWindow);

            // 4. Custom Text Panel
            _grpText = new GroupBox { Text = "Custom Text / Tokens", Dock = DockStyle.Fill, ForeColor = Color.Cyan };
            _txtCustom = new TextBox { Multiline = true, AcceptsReturn = true };
            _txtCustom.TextChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.RenderCfg.CustomMessage = _txtCustom.Text; _mgr.SaveState(); };
            _txtCustomHost = WrapField(_txtCustom, 14, 28, 462, 140, 10);
            _grpText.Controls.Add(_txtCustomHost);

            _grpText.Controls.Add(new Label { Text = "Font Size:", Location = new Point(14, 182), AutoSize = true, ForeColor = ForeColor });
            _numFontSize = new NumericUpDown { Minimum = 8, Maximum = 72, Value = 22 };
            _numFontSize.ValueChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.RenderCfg.CustomFontSize = (float)_numFontSize.Value; _mgr.SaveState(); };
            _grpText.Controls.Add(WrapField(_numFontSize, 88, 178, 70, 26));

            var btnTxtCol = MakeButton("Text Color", 174, 177, 118, 28, Color.FromArgb(51, 65, 85), false);
            btnTxtCol.Click += (s, e) => { if (Active == null) return; var cd = new ColorDialog { Color = Active.RenderCfg.TextColor }; if (cd.ShowDialog() == DialogResult.OK) { lock (Active.SyncLock) Active.RenderCfg.TextColor = cd.Color; _mgr.SaveState(); } };
            _grpText.Controls.Add(btnTxtCol);

            var btnBgCol = MakeButton("Background", 300, 177, 118, 28, Color.FromArgb(51, 65, 85), false);
            btnBgCol.Click += (s, e) => { if (Active == null) return; var cd = new ColorDialog { Color = Active.RenderCfg.BackgroundColor }; if (cd.ShowDialog() == DialogResult.OK) { lock (Active.SyncLock) Active.RenderCfg.BackgroundColor = cd.Color; _mgr.SaveState(); } };
            _grpText.Controls.Add(btnBgCol);

            _lblTextHint = new Label
            {
                Location = new Point(14, 220), Size = new Size(460, 60), ForeColor = Color.LightGray,
                Text = "Available live tokens:\r\n{TIME}  {DATE}  {CPU}  {CPU_TEMP}  {GPU_TEMP}  {GPU_LOAD}  {RAM}"
            };
            _grpText.Controls.Add(_lblTextHint);
            _pnlDynamic.Controls.Add(_grpText);

            // 5. Image / GIF Panel
            _grpImage = new GroupBox { Text = "Static Image / Animated GIF", Dock = DockStyle.Fill, ForeColor = Color.Cyan };
            _txtImagePath = new TextBox { ReadOnly = true };
            _txtImageHost = WrapField(_txtImagePath, 14, 34, 340, 26);
            _grpImage.Controls.Add(_txtImageHost);
            _btnImageBrowse = MakeButton("Browse...", 362, 33, 96, 28, Color.FromArgb(37, 99, 235), true);
            _btnImageBrowse.Click += (s, e) =>
            {
                if (Active == null) return;
                using (var ofd = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif" })
                {
                    if (ofd.ShowDialog() == DialogResult.OK)
                    {
                        _txtImagePath.Text = ofd.FileName;
                        lock (Active.SyncLock) Active.RenderCfg.ImagePath = ofd.FileName;
                        _mgr.SaveState();
                    }
                }
            };
            _grpImage.Controls.Add(_btnImageBrowse);
            _pnlDynamic.Controls.Add(_grpImage);

            RefreshWindowList();
        }

        private void BuildSyncTab(Control tab)
        {
            // Hardware Driver, Resolution & Telemetry Card
            _hwCard = MakePanel(12, 10, 492, 162, 12);
            tab.Controls.Add(_hwCard);

            _hwCard.Controls.Add(new Label { Text = "Display Driver:", Location = new Point(12, 12), AutoSize = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold) });
            _cmbDriver = MakeCombo(126, 8, 236);
            _cmbDriver.Items.AddRange(new object[]
            {
                "Auto (Match Profile)",
                "WCH WinUSB (TURZX / 28R / SAMA)",
                "USB Serial (Turing / CH340 / COM)",
                "Generic WinUSB Bulk",
                "USB HID Image Display"
            });
            _cmbDriver.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi || Active == null || _cmbDriver.SelectedIndex < 0) return;
                DriverKind k = (DriverKind)_cmbDriver.SelectedIndex;
                if (k == DriverKind.Auto) k = DriverKind.WchWinUsb;
                Active.SwitchDriver(k, Active.Cfg.DevicePath);
                _mgr.SaveState();
                RefreshConnectionUi();
            };
            _hwCard.Controls.Add(_cmbDriver);

            _btnAutoDetect = MakeButton("Detect", 370, 7, 108, 28, Color.FromArgb(14, 116, 144), true);
            _btnAutoDetect.Click += (s, e) => AutoDetectActiveDisplay();
            _hwCard.Controls.Add(_btnAutoDetect);

            _hwCard.Controls.Add(new Label { Text = "Resolution:", Location = new Point(12, 42), AutoSize = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold) });
            _cmbResolution = MakeCombo(126, 38, 236);
            _cmbResolution.Items.AddRange(DefaultResolutions);
            _cmbResolution.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi || Active == null || _cmbResolution.SelectedItem == null) return;
                string[] parts = _cmbResolution.SelectedItem.ToString().Split('x');
                int w, h;
                if (parts.Length == 2 && int.TryParse(parts[0], out w) && int.TryParse(parts[1], out h))
                {
                    lock (Active.SyncLock)
                    {
                        Active.SyncOpts.PanelWidth = w;
                        Active.SyncOpts.PanelHeight = h;
                    }
                    _mgr.SaveState();
                    _lblPrevTitle.Text = string.Format("Live {0}x{1} Output Preview", w, h);
                }
            };
            _hwCard.Controls.Add(_cmbResolution);

            _hwCard.Controls.Add(new Label { Text = "Port / Path:", Location = new Point(12, 72), AutoSize = true });
            _txtDevicePath = new TextBox();
            _txtDevicePath.TextChanged += (s, e) => { if (!_updatingUi && Active != null) Active.Cfg.DevicePath = _txtDevicePath.Text.Trim(); };
            _txtDevicePathHost = WrapField(_txtDevicePath, 126, 68, 236, 26);
            _hwCard.Controls.Add(_txtDevicePathHost);

            _btnSaveHw = MakeButton("Apply", 370, 67, 108, 28, Color.FromArgb(37, 99, 235), true);
            _btnSaveHw.Click += (s, e) =>
            {
                if (Active == null) return;
                Active.SwitchDriver(ProfileStore.ParseDriverKind(Active.Cfg.Driver), _txtDevicePath.Text.Trim());
                Active.TryConnect();
                _mgr.SaveState();
                RefreshConnectionUi();
            };
            _hwCard.Controls.Add(_btnSaveHw);

            _hwCard.Controls.Add(new Label { Text = "GPU Source:", Location = new Point(12, 102), AutoSize = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold) });
            _cmbGpuSource = MakeCombo(126, 98, 236);
            _cmbGpuSource.Items.AddRange(new object[]
            {
                "Auto (NVML + WinGPU + External)",
                "NVIDIA NVML Only",
                "Windows GPU Counters (AMD / Intel / NV)",
                "External Sensors (LHM / OHM / HWiNFO64)",
                "Disabled"
            });
            _cmbGpuSource.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi || _cmbGpuSource.SelectedIndex < 0) return;
                _mgr.State.GpuSource = ((GpuTelemetrySource)_cmbGpuSource.SelectedIndex).ToString();
                _mgr.ApplyTelemetrySettings();
                _mgr.SaveState();
            };
            _hwCard.Controls.Add(_cmbGpuSource);

            _hwCard.Controls.Add(new Label { Text = "GPU Adapter:", Location = new Point(12, 132), AutoSize = true });
            _cmbGpuAdapter = MakeCombo(126, 128, 236);
            _gpuAdapterNames.Clear();
            _gpuAdapterNames.Add("");
            _cmbGpuAdapter.Items.Add("Auto (Primary Discrete GPU)");
            foreach (var gpu in _stats.DetectedGpus)
            {
                _gpuAdapterNames.Add(gpu.Name);
                _cmbGpuAdapter.Items.Add(gpu.ToString());
            }
            _cmbGpuAdapter.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi || _cmbGpuAdapter.SelectedIndex < 0 || _cmbGpuAdapter.SelectedIndex >= _gpuAdapterNames.Count) return;
                _mgr.State.PreferredGpu = _gpuAdapterNames[_cmbGpuAdapter.SelectedIndex];
                _mgr.ApplyTelemetrySettings();
                _mgr.SaveState();
            };
            _hwCard.Controls.Add(_cmbGpuAdapter);

            // 1-Click Sync Test Presets
            var presets = new[]
            {
                new { Name = "1. Stock 28R (320x320 BGR24)", W = 320, H = 320, Fmt = PixelWireFormat.Bgr24, Blk = 4096, Dly = 0, Pre58 = false, Post58 = false, Pre70 = false },
                new { Name = "2. Reset-Per-Frame (Pre-0x58)", W = 320, H = 320, Fmt = PixelWireFormat.Bgr24, Blk = 4096, Dly = 0, Pre58 = true, Post58 = false, Pre70 = false },
                new { Name = "3. 16-bit RGB565-LE (320x320)", W = 320, H = 320, Fmt = PixelWireFormat.Rgb565Le, Blk = 4096, Dly = 0, Pre58 = false, Post58 = false, Pre70 = false },
                new { Name = "4. 16-bit RGB565-BE (320x320)", W = 320, H = 320, Fmt = PixelWireFormat.Rgb565Be, Blk = 4096, Dly = 0, Pre58 = false, Post58 = false, Pre70 = false },
                new { Name = "5. 512B Chunks + Pre-0x58", W = 320, H = 320, Fmt = PixelWireFormat.Bgr24, Blk = 512, Dly = 0, Pre58 = true, Post58 = false, Pre70 = false },
                new { Name = "6. Alt 240x320 RGB565-LE", W = 240, H = 320, Fmt = PixelWireFormat.Rgb565Le, Blk = 4096, Dly = 0, Pre58 = false, Post58 = false, Pre70 = false },
                new { Name = "7. Alt 480x272 BGR24", W = 480, H = 272, Fmt = PixelWireFormat.Bgr24, Blk = 4096, Dly = 0, Pre58 = false, Post58 = false, Pre70 = false },
                new { Name = "8. Wide 1920x480 JPEG", W = 1920, H = 480, Fmt = PixelWireFormat.Jpeg, Blk = 4096, Dly = 0, Pre58 = false, Post58 = false, Pre70 = false }
            };

            _presetButtons.Clear();
            for (int i = 0; i < presets.Length; i++)
            {
                var p = presets[i];
                int col = i % 2;
                int row = i / 2;
                var btn = MakeButton(p.Name, 12 + col * 248, 180 + row * 30, 240, 26, Color.FromArgb(51, 65, 85), false);
                btn.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
                btn.Click += (s, e) =>
                {
                    if (Active == null) return;
                    lock (Active.SyncLock)
                    {
                        Active.SyncOpts.PanelWidth = p.W;
                        Active.SyncOpts.PanelHeight = p.H;
                        Active.SyncOpts.WireFormat = p.Fmt;
                        Active.SyncOpts.WriteBlockSize = p.Blk;
                        Active.SyncOpts.InterBlockDelayMs = p.Dly;
                        Active.SyncOpts.SendPreFrameReset = p.Pre58;
                        Active.SyncOpts.SendPostFrameReset = p.Post58;
                        Active.SyncOpts.SendPre0x70 = p.Pre70;
                    }
                    ApplyActiveDisplayToUi();
                    _mgr.SaveState();
                    if (!Active.Streaming && Active.Transport.IsConnected) Active.SendSingleFrameAndPause();
                };
                _presetButtons.Add(btn);
                tab.Controls.Add(btn);
            }

            int y = 308;
            tab.Controls.Add(new Label { Text = "Pixel Wire Format:", Location = new Point(12, y + 4), AutoSize = true });
            _cmbWireFmt = MakeCombo(162, y, 224);
            _cmbWireFmt.Items.AddRange(new object[] { "Bgr24 (3 bytes/px)", "Rgb24 (R/B Swapped)", "Rgb565Le (16-bit LE)", "Rgb565Be (16-bit BE)", "Jpeg (Compressed)" });
            _cmbWireFmt.SelectedIndexChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.SyncOpts.WireFormat = (PixelWireFormat)_cmbWireFmt.SelectedIndex; _mgr.SaveState(); };
            tab.Controls.Add(_cmbWireFmt);

            y += 30;
            tab.Controls.Add(new Label { Text = "USB Write Block Size:", Location = new Point(12, y + 4), AutoSize = true });
            _cmbBlockSize = MakeCombo(162, y, 108);
            _cmbBlockSize.Items.AddRange(new object[] { "512", "4096", "8192", "16384" });
            _cmbBlockSize.SelectedIndexChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.SyncOpts.WriteBlockSize = int.Parse(_cmbBlockSize.SelectedItem.ToString()); _mgr.SaveState(); };
            tab.Controls.Add(_cmbBlockSize);

            tab.Controls.Add(new Label { Text = "Delay (ms):", Location = new Point(282, y + 4), AutoSize = true });
            _numBlockDelay = new NumericUpDown { Minimum = 0, Maximum = 20, Value = 0 };
            _numBlockDelay.ValueChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.SyncOpts.InterBlockDelayMs = (int)_numBlockDelay.Value; _mgr.SaveState(); };
            tab.Controls.Add(WrapField(_numBlockDelay, 360, y, 70, 26));

            y += 32;
            _chkPreReset = new CheckBox { Text = "Sync Reset (0x58) Pre-Frame", Location = new Point(12, y), AutoSize = true };
            _chkPreReset.CheckedChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.SyncOpts.SendPreFrameReset = _chkPreReset.Checked; _mgr.SaveState(); };
            tab.Controls.Add(_chkPreReset);

            _chkPostReset = new CheckBox { Text = "Sync Reset (0x58) Post-Frame", Location = new Point(260, y), AutoSize = true };
            _chkPostReset.CheckedChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.SyncOpts.SendPostFrameReset = _chkPostReset.Checked; _mgr.SaveState(); };
            tab.Controls.Add(_chkPostReset);

            y += 23;
            _chkPre0x70 = new CheckBox { Text = "Send Cmd 0x70 Pre-Frame", Location = new Point(12, y), AutoSize = true };
            _chkPre0x70.CheckedChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.SyncOpts.SendPre0x70 = _chkPre0x70.Checked; _mgr.SaveState(); };
            tab.Controls.Add(_chkPre0x70);

            _chkReadAck = new CheckBox { Text = "Read 32-byte ACK per Frame", Location = new Point(260, y), AutoSize = true, Checked = true };
            _chkReadAck.CheckedChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.SyncOpts.ReadAckAfterFrame = _chkReadAck.Checked; _mgr.SaveState(); };
            tab.Controls.Add(_chkReadAck);

            y += 23;
            _chkReset60 = new CheckBox { Text = "Auto-Reset (0x58) on ACK 0x60", Location = new Point(12, y), AutoSize = true, Checked = true };
            _chkReset60.CheckedChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.SyncOpts.ResetOnAck60 = _chkReset60.Checked; _mgr.SaveState(); };
            tab.Controls.Add(_chkReset60);

            _chkVFlip = new CheckBox { Text = "Vertical Flip Scanlines", Location = new Point(260, y), AutoSize = true };
            _chkVFlip.CheckedChanged += (s, e) => { if (_updatingUi || Active == null) return; lock (Active.SyncLock) Active.SyncOpts.VerticalFlip = _chkVFlip.Checked; _mgr.SaveState(); };
            tab.Controls.Add(_chkVFlip);

            y += 28;
            var btnDiagMode = MakeButton("Diagnostic Grid", 12, y, 145, 28, Color.FromArgb(14, 116, 144), true);
            btnDiagMode.Click += (s, e) => { _cmbMode.SelectedIndex = (int)DisplayMode.DiagnosticPattern; };
            tab.Controls.Add(btnDiagMode);

            var btnProbe40 = MakeButton("Probe 0x40", 166, y, 108, 28, Color.FromArgb(51, 65, 85), false);
            btnProbe40.Click += (s, e) => { var d = Active; if (d != null && d.Transport.IsConnected) { d.Transport.SendCommand(0x40, 0x00, true); UpdateDiagReplyLabel(); } };
            tab.Controls.Add(btnProbe40);

            y += 32;
            _lblDiagReply = new Label { Location = new Point(12, y), Size = new Size(490, 34), ForeColor = Color.LightSkyBlue, Font = new Font("Consolas", 8.5f), Text = "USB ACK/Reply: --" };
            tab.Controls.Add(_lblDiagReply);
        }

        private RoundedPanel MakePanel(int x, int y, int w, int h, int radius)
        {
            var p = new RoundedPanel { Location = new Point(x, y), Size = new Size(w, h), CornerRadius = radius };
            _themedPanels.Add(p);
            return p;
        }

        private RoundedComboBox MakeCombo(int x, int y, int w)
        {
            var c = new RoundedComboBox { Location = new Point(x, y), Size = new Size(w, 26) };
            _themedCombos.Add(c);
            return c;
        }

        private RoundedFieldHost WrapField(Control inner, int x, int y, int w, int h, int radius = 8)
        {
            var host = new RoundedFieldHost(inner, x, y, w, h, radius);
            _themedFields.Add(host);
            return host;
        }

        private RoundedButton MakeButton(string text, int x, int y, int w, int h, Color bg, bool isAccent)
        {
            var b = new RoundedButton { Text = text, Location = new Point(x, y), Size = new Size(w, h), BackColor = bg };
            _allButtons.Add(b);
            if (isAccent) _themedAccentButtons.Add(b);
            return b;
        }

        private RoundedComboBox AddHudSlotCombo(Control parent, string labelText, int y, Action<RenderConfig, HudMetric> setter)
        {
            parent.Controls.Add(new Label { Text = labelText, Location = new Point(14, y + 4), AutoSize = true, ForeColor = ForeColor });
            var cmb = MakeCombo(166, y, 314);
            cmb.Items.AddRange(new object[]
            {
                "CPU Load (%)", "CPU Temp (°C)", "CPU Clock (MHz)", "GPU Temp (°C)",
                "GPU Load (%)", "GPU Clock (MHz)", "GPU Power (W)", "GPU VRAM Used (GB)",
                "RAM Usage (%)", "RAM Used (GB)", "Disk Usage (%)", "Network Download",
                "Network Upload", "Clock Time (HH:mm)", "Day & Date", "Hidden / None"
            });
            cmb.SelectedIndexChanged += (s, e) =>
            {
                if (_updatingUi || Active == null || cmb.SelectedIndex < 0) return;
                lock (Active.SyncLock) setter(Active.RenderCfg, (HudMetric)cmb.SelectedIndex);
                _mgr.SaveState();
            };
            parent.Controls.Add(cmb);
            return cmb;
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            LayoutResponsiveUi();
        }

        private void LayoutResponsiveUi()
        {
            if (_topBar == null || _leftPanel == null || _rightShell == null) return;
            int cw = ClientSize.Width;
            int ch = ClientSize.Height;
            if (cw < 300 || ch < 300) return;

            SuspendLayout();
            try
            {
                const int M = 14;
                const int G = 12;
                const int topY = 62;
                int bodyH = Math.Max(560, ch - topY - 12);

                // Top Multi-Display & Theme Bar
                _topBar.Bounds = new Rectangle(M, 10, Math.Max(400, cw - 2 * M), 44);
                int tw = _topBar.Width;
                int themeW = Math.Max(220, Math.Min(330, (int)(tw * 0.25)));
                _cmbUiTheme.Bounds = new Rectangle(tw - themeW - 12, 9, themeW, 26);
                _lblUiTheme.Location = new Point(_cmbUiTheme.Left - 80, 12);

                int dispW = Math.Max(180, _lblUiTheme.Left - 18 - 186 - 82);
                _cmbDisplays.Bounds = new Rectangle(74, 9, dispW, 26);
                _btnScan.Location = new Point(_cmbDisplays.Right + 8, 8);
                _btnAddSlot.Location = new Point(_btnScan.Right + 6, 8);
                _btnRemoveDisplay.Location = new Point(_btnAddSlot.Right + 6, 8);

                // Left Panel (Square Preview + Controls)
                const int previewY = 33;
                const int footerH = 236;
                int maxPrevByH = Math.Max(240, bodyH - previewY - footerH - 8);
                int maxLeftAllowed = Math.Max(348, cw - 2 * M - G - 520);
                int leftW = Math.Max(348, Math.Min(Math.Min(650, maxPrevByH + 26), Math.Min((int)(cw * 0.38), maxLeftAllowed)));
                _leftPanel.Bounds = new Rectangle(M, topY, leftW, bodyH);

                int prevSize = Math.Max(240, Math.Min(leftW - 26, maxPrevByH));
                _previewFrame.Bounds = new Rectangle((leftW - prevSize) / 2, previewY, prevSize, prevSize);
                _previewBox.Bounds = new Rectangle(3, 3, prevSize - 6, prevSize - 6);

                int yStat = Math.Max(_previewFrame.Bottom + 8, bodyH - footerH);
                _lblStatus.Bounds = new Rectangle(14, yStat, leftW - 28, 38);
                _lblMetrics.Bounds = new Rectangle(14, yStat + 38, leftW - 28, 20);

                int yBtns = yStat + 64;
                int colW = (leftW - 28 - 8) / 2;
                int x2 = 14 + colW + 8;
                int col2W = leftW - 14 - x2;
                _btnConnect.Bounds = new Rectangle(14, yBtns, colW, 34);
                _btnStream.Bounds = new Rectangle(x2, yBtns, col2W, 34);
                _btnReset.Bounds = new Rectangle(14, yBtns + 42, colW, 28);
                _btnClear.Bounds = new Rectangle(x2, yBtns + 42, col2W, 28);
                _btnSingleFrame.Bounds = new Rectangle(14, yBtns + 78, colW, 30);
                _btnRefreshUsb.Bounds = new Rectangle(x2, yBtns + 78, col2W, 30);

                _lblBrightness.Location = new Point(14, yBtns + 124);
                _trkBrightness.Bounds = new Rectangle(88, yBtns + 118, Math.Max(120, leftW - 88 - 54), 32);
                _lblBrightnessVal.Location = new Point(leftW - 46, yBtns + 124);

                // Right Shell & Custom Tab Pages
                int rx = _leftPanel.Right + G;
                int rw = Math.Max(520, cw - rx - M);
                _rightShell.Bounds = new Rectangle(rx, topY, rw, bodyH);

                int tabW = (rw - 28) / 2;
                _tabBtnMain.Bounds = new Rectangle(10, 10, tabW, 34);
                _tabBtnSync.Bounds = new Rectangle(18 + tabW, 10, rw - 28 - tabW, 34);

                int pageW = rw - 16;
                int pageH = bodyH - 56;
                _pageMain.Bounds = new Rectangle(8, 48, pageW, pageH);
                _pageSync.Bounds = new Rectangle(8, 48, pageW, pageH);

                // Display Mode Tab Controls
                int pw = _pageMain.ClientSize.Width;
                int ph = _pageMain.ClientSize.Height;
                _cmbMode.Width = Math.Max(260, pw - 130);
                _cmbAutoRefresh.Width = Math.Max(140, pw - 354);
                _chkCursor.Left = Math.Max(300, pw - 160);
                _cmbScale.Width = Math.Max(180, _chkCursor.Left - 88);

                _pnlDynamic.Bounds = new Rectangle(10, 118, Math.Max(460, pw - 20), Math.Max(400, ph - 126));
                int dw = _pnlDynamic.Width;
                int dh = _pnlDynamic.Height;

                _btnHudTxt.Left = dw - 74;
                _btnHudAccent.Left = _btnHudTxt.Left - 72;
                _cmbHudStyle.Width = Math.Max(180, _btnHudAccent.Left - 122);

                _btnHudClear.Left = dw - 74;
                _btnHudBrowse.Left = _btnHudClear.Left - 72;
                _txtHudBgHost.Width = Math.Max(180, _btnHudBrowse.Left - 122);

                _lblHudOpacity.Left = dw - 54;
                _trkHudOpacity.Width = Math.Max(200, _lblHudOpacity.Left - 118);

                int slotW = Math.Max(220, dw - 180);
                _cmbSlotPrimary.Width = slotW;
                _cmbSlot1.Width = slotW;
                _cmbSlot2.Width = slotW;
                _cmbSlot3.Width = slotW;
                _cmbSlot4.Width = slotW;
                _lblHudTelemetry.Bounds = new Rectangle(12, 358, dw - 24, Math.Max(48, dh - 368));

                _lblRegHint.Size = new Size(dw - 28, Math.Max(80, dh - 130));
                _cmbMonitor.Width = Math.Max(300, dw - 28);
                _btnRefreshWin.Left = dw - 110;
                _cmbWindow.Width = Math.Max(220, _btnRefreshWin.Left - 24);
                _txtCustomHost.Width = Math.Max(300, dw - 28);
                _lblTextHint.Width = Math.Max(300, dw - 28);
                _btnImageBrowse.Left = dw - 110;
                _txtImageHost.Width = Math.Max(220, _btnImageBrowse.Left - 24);

                // Drivers & USB Sync Tab Controls
                int sw = _pageSync.ClientSize.Width;
                int sh = _pageSync.ClientSize.Height;
                _hwCard.Bounds = new Rectangle(12, 10, Math.Max(460, sw - 24), 162);
                int hwW = _hwCard.Width;
                _btnAutoDetect.Left = hwW - 120;
                _btnSaveHw.Left = hwW - 120;
                int hwFieldW = Math.Max(200, _btnAutoDetect.Left - 134);
                _cmbDriver.Width = hwFieldW;
                _cmbResolution.Width = hwFieldW;
                _txtDevicePathHost.Width = hwFieldW;
                _cmbGpuSource.Width = hwFieldW;
                _cmbGpuAdapter.Width = hwFieldW;

                int pColW = (sw - 24 - 8) / 2;
                int pCol2W = sw - 24 - 8 - pColW;
                for (int i = 0; i < _presetButtons.Count; i++)
                {
                    int col = i % 2;
                    int row = i / 2;
                    _presetButtons[i].Bounds = (col == 0)
                        ? new Rectangle(12, 180 + row * 30, pColW, 26)
                        : new Rectangle(12 + pColW + 8, 180 + row * 30, pCol2W, 26);
                }

                int chkCol2 = Math.Max(260, sw / 2);
                _chkPostReset.Left = chkCol2;
                _chkReadAck.Left = chkCol2;
                _chkVFlip.Left = chkCol2;

                _cmbWireFmt.Width = Math.Min(420, Math.Max(224, sw - 186));
                _lblDiagReply.Bounds = new Rectangle(12, 476, sw - 24, Math.Max(34, sh - 484));
            }
            finally
            {
                ResumeLayout(true);
            }
        }

        private void SelectTab(int index)
        {
            _activeTabIndex = (index == 1) ? 1 : 0;
            if (_pageMain != null) _pageMain.Visible = (_activeTabIndex == 0);
            if (_pageSync != null) _pageSync.Visible = (_activeTabIndex == 1);
            ApplyThemeColors();
        }

        private void StyleTabButton(RoundedButton btn, bool active, Color accent, Color secondary)
        {
            if (btn == null) return;
            if (active)
            {
                btn.BackColor = ThemePalette.Blend(accent, Color.FromArgb(15, 23, 42), 0.14);
                btn.ThemeBorderColor = secondary;
                btn.BorderWidth = 2.0f;
                btn.CustomForeColor = null;
                btn.DrawActiveIndicator = true;
                if (!btn.Font.Bold) btn.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            }
            else
            {
                btn.BackColor = Color.FromArgb(18, 26, 42);
                btn.ThemeBorderColor = Color.FromArgb(85, accent);
                btn.BorderWidth = 1.2f;
                btn.CustomForeColor = Color.FromArgb(165, 180, 200);
                btn.DrawActiveIndicator = false;
                if (btn.Font.Bold) btn.Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
            }
            btn.Invalidate();
        }

        private void ApplyThemeColors()
        {
            Color primary = ThemePalette.GetPrimaryAccent(_uiTheme, _colorPhase);
            Color secondary = ThemePalette.GetSecondaryAccent(_uiTheme, _colorPhase);

            if (_lblPrevTitle != null) _lblPrevTitle.ForeColor = secondary;
            if (_lblHudOpacity != null) _lblHudOpacity.ForeColor = secondary;
            if (_grpHud != null) _grpHud.ForeColor = secondary;
            if (_grpRegion != null) _grpRegion.ForeColor = secondary;
            if (_grpMonitor != null) _grpMonitor.ForeColor = secondary;
            if (_grpWindow != null) _grpWindow.ForeColor = secondary;
            if (_grpText != null) _grpText.ForeColor = secondary;
            if (_grpImage != null) _grpImage.ForeColor = secondary;

            StyleTabButton(_tabBtnMain, _activeTabIndex == 0, primary, secondary);
            StyleTabButton(_tabBtnSync, _activeTabIndex == 1,
                _uiTheme == UiThemeMode.Colorful ? ThemePalette.SampleSpectrum(_colorPhase + 0.18) : primary,
                secondary);

            for (int i = 0; i < _themedPanels.Count; i++)
            {
                Color c = _uiTheme == UiThemeMode.Colorful
                    ? ThemePalette.SampleSpectrum(_colorPhase + i * 0.14)
                    : primary;
                _themedPanels[i].BorderColor = Color.FromArgb(170, c);
                _themedPanels[i].Invalidate();
            }
            for (int i = 0; i < _themedCombos.Count; i++)
            {
                Color c = _uiTheme == UiThemeMode.Colorful
                    ? ThemePalette.SampleSpectrum(_colorPhase + 0.08 + i * 0.05)
                    : primary;
                _themedCombos[i].BorderColor = c;
                if (!_themedCombos[i].DroppedDown)
                    _themedCombos[i].Invalidate();
            }
            for (int i = 0; i < _themedFields.Count; i++)
            {
                Color c = _uiTheme == UiThemeMode.Colorful
                    ? ThemePalette.SampleSpectrum(_colorPhase + 0.12 + i * 0.06)
                    : primary;
                _themedFields[i].BorderColor = c;
                _themedFields[i].Invalidate();
            }
            for (int i = 0; i < _themedAccentButtons.Count; i++)
            {
                Color c = _uiTheme == UiThemeMode.Colorful
                    ? ThemePalette.SampleSpectrum(_colorPhase + i * 0.11)
                    : primary;
                _themedAccentButtons[i].BackColor = ThemePalette.Blend(c, Color.FromArgb(15, 23, 42), 0.25);
                _themedAccentButtons[i].ThemeBorderColor = secondary;
                _themedAccentButtons[i].Invalidate();
            }
            foreach (var b in _allButtons)
            {
                if (!_themedAccentButtons.Contains(b))
                {
                    b.ThemeBorderColor = Color.FromArgb(140, secondary);
                    b.Invalidate();
                }
            }
        }

        private void PopulateDisplaySelector()
        {
            _updatingUi = true;
            try
            {
                _cmbDisplays.Items.Clear();
                for (int i = 0; i < _mgr.Instances.Count; i++)
                {
                    var d = _mgr.Instances[i];
                    _cmbDisplays.Items.Add(string.Format("{0} ({1}x{2})", d.Cfg.Name, d.SyncOpts.PanelWidth, d.SyncOpts.PanelHeight));
                }
                int idx = Math.Max(0, Math.Min(_mgr.Instances.Count - 1, _mgr.State.SelectedDisplayIndex));
                if (_cmbDisplays.Items.Count > 0) _cmbDisplays.SelectedIndex = idx;
                _btnRemoveDisplay.Enabled = (_mgr.Instances.Count > 1);
            }
            finally { _updatingUi = false; }
        }

        private void AutoDetectActiveDisplay()
        {
            var d = Active;
            if (d == null) return;
            bool wasConnected = d.Transport.IsConnected;
            string prevPath = d.Cfg.DevicePath;
            d.Streaming = false;
            d.Transport.Disconnect();

            var found = DeviceDiscovery.ScanConnectedDisplays(_mgr.Profiles, true);
            if (found.Count == 0)
            {
                if (wasConnected) d.TryConnect();
                MessageBox.Show("No supported WinUSB, USB Serial, or HID display detected.", "Auto-Detect", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            DiscoveredDevice chosen = found[0];
            foreach (var item in found)
            {
                if (!string.IsNullOrEmpty(prevPath) && string.Equals(item.DevicePathOrPort, prevPath, StringComparison.OrdinalIgnoreCase))
                {
                    chosen = item;
                    break;
                }
            }

            d.Cfg.Name = string.Format("Display {0}: {1}", _mgr.State.SelectedDisplayIndex + 1, chosen.DisplayName);
            d.Cfg.ProfileId = chosen.MatchedProfile != null ? chosen.MatchedProfile.Id : d.Cfg.ProfileId;
            d.SwitchDriver(chosen.Driver, chosen.DevicePathOrPort);
            lock (d.SyncLock)
            {
                d.SyncOpts.PanelWidth = chosen.DetectedWidth;
                d.SyncOpts.PanelHeight = chosen.DetectedHeight;
                if (chosen.MatchedProfile != null)
                    d.SyncOpts.WireFormat = ProfileStore.ParseWireFormat(chosen.MatchedProfile.WireFormat);
            }
            d.TryConnect();
            _mgr.SaveState();
            PopulateDisplaySelector();
            ApplyActiveDisplayToUi();
            RefreshConnectionUi();
        }

        private void ApplyActiveDisplayToUi()
        {
            var d = Active;
            if (d == null) return;
            _updatingUi = true;
            try
            {
                var r = d.RenderCfg;
                var s = d.SyncOpts;
                _lblPrevTitle.Text = string.Format("Live {0}x{1} Output Preview", s.PanelWidth, s.PanelHeight);

                _cmbMode.SelectedIndex = (int)r.Mode;
                _cmbRotation.SelectedIndex = (r.RotationDegrees / 90) % 4;
                _numFps.Value = Math.Max(1, Math.Min(30, d.Cfg.TargetFps));
                int arIdx = Array.IndexOf(AutoRefreshOptions, d.Cfg.AutoRefreshMinutes);
                _cmbAutoRefresh.SelectedIndex = arIdx >= 0 ? arIdx : 6;
                _cmbScale.SelectedIndex = (int)r.ScaleMode;
                _chkCursor.Checked = r.ShowCursor;

                _trkBrightness.Value = Math.Max(10, Math.Min(255, (int)d.Cfg.Brightness));
                _lblBrightnessVal.Text = d.Cfg.Brightness.ToString();

                _cmbHudStyle.SelectedIndex = (int)r.DashboardStyle;
                _txtHudBgPath.Text = r.DashboardBgPath ?? "";
                _trkHudOpacity.Value = Math.Max(0, Math.Min(100, r.HudOpacityPercent));
                _lblHudOpacity.Text = _trkHudOpacity.Value + "%";
                _chkCosmicBg.Checked = r.DashboardUseCosmicFallback;
                _chkTextShadow.Checked = r.HudTextShadow;
                _cmbSlotPrimary.SelectedIndex = (int)r.SlotPrimary;
                _cmbSlot1.SelectedIndex = (int)r.Slot1;
                _cmbSlot2.SelectedIndex = (int)r.Slot2;
                _cmbSlot3.SelectedIndex = (int)r.Slot3;
                _cmbSlot4.SelectedIndex = (int)r.Slot4;

                _numRegX.Value = Math.Max(_numRegX.Minimum, Math.Min(_numRegX.Maximum, r.CaptureRegion.X));
                _numRegY.Value = Math.Max(_numRegY.Minimum, Math.Min(_numRegY.Maximum, r.CaptureRegion.Y));
                _numRegW.Value = Math.Max(_numRegW.Minimum, Math.Min(_numRegW.Maximum, r.CaptureRegion.Width));
                _numRegH.Value = Math.Max(_numRegH.Minimum, Math.Min(_numRegH.Maximum, r.CaptureRegion.Height));

                _txtImagePath.Text = r.ImagePath ?? "";
                _txtCustom.Text = r.CustomMessage ?? "";
                _numFontSize.Value = (decimal)Math.Max(8, Math.Min(72, r.CustomFontSize));

                _cmbDriver.SelectedIndex = (int)ProfileStore.ParseDriverKind(d.Cfg.Driver);
                string resKey = string.Format("{0}x{1}", s.PanelWidth, s.PanelHeight);
                if (!_cmbResolution.Items.Contains(resKey)) _cmbResolution.Items.Add(resKey);
                _cmbResolution.SelectedItem = resKey;
                _txtDevicePath.Text = d.Cfg.DevicePath ?? "";

                _cmbGpuSource.SelectedIndex = (int)SystemStats.ParseGpuSource(_mgr.State.GpuSource);
                int gpuIdx = 0;
                if (!string.IsNullOrEmpty(_mgr.State.PreferredGpu))
                {
                    for (int i = 1; i < _gpuAdapterNames.Count; i++)
                    {
                        if (string.Equals(_gpuAdapterNames[i], _mgr.State.PreferredGpu, StringComparison.OrdinalIgnoreCase) ||
                            _gpuAdapterNames[i].IndexOf(_mgr.State.PreferredGpu, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            gpuIdx = i;
                            break;
                        }
                    }
                }
                _cmbGpuAdapter.SelectedIndex = gpuIdx;

                _cmbWireFmt.SelectedIndex = (int)s.WireFormat;
                _cmbBlockSize.SelectedItem = s.WriteBlockSize.ToString();
                if (_cmbBlockSize.SelectedIndex < 0) _cmbBlockSize.SelectedIndex = 1;
                _numBlockDelay.Value = Math.Max(0, Math.Min(20, s.InterBlockDelayMs));
                _chkPreReset.Checked = s.SendPreFrameReset;
                _chkPostReset.Checked = s.SendPostFrameReset;
                _chkPre0x70.Checked = s.SendPre0x70;
                _chkReadAck.Checked = s.ReadAckAfterFrame;
                _chkReset60.Checked = s.ResetOnAck60;
                _chkVFlip.Checked = s.VerticalFlip;

                UpdateModePanels();
            }
            finally { _updatingUi = false; }
        }

        private void UpdateModePanels()
        {
            var d = Active;
            if (d == null) return;
            var m = d.RenderCfg.Mode;
            _grpHud.Visible = (m == DisplayMode.SystemDashboard);
            _grpRegion.Visible = (m == DisplayMode.ScreenMirrorRegion);
            _grpMonitor.Visible = (m == DisplayMode.ScreenMirrorMonitor);
            _grpWindow.Visible = (m == DisplayMode.ScreenMirrorWindow);
            _grpText.Visible = (m == DisplayMode.CustomText);
            _grpImage.Visible = (m == DisplayMode.StaticImage);
        }

        private void RefreshWindowList()
        {
            _cmbWindow.Items.Clear();
            EnumWindows((hWnd, lParam) =>
            {
                if (!IsWindowVisible(hWnd) || hWnd == Handle) return true;
                var sb = new StringBuilder(256);
                GetWindowText(hWnd, sb, 256);
                string title = sb.ToString().Trim();
                if (!string.IsNullOrEmpty(title)) _cmbWindow.Items.Add(new WindowItem { Handle = hWnd, Title = title });
                return true;
            }, IntPtr.Zero);
            if (_cmbWindow.Items.Count > 0) _cmbWindow.SelectedIndex = 0;
        }

        private void ToggleOverlay()
        {
            var d = Active;
            if (d == null) return;
            if (_overlay != null && !_overlay.IsDisposed)
            {
                _overlay.Close();
                _overlay = null;
                _btnToggleOverlay.Text = "Show / Move Capture Box on Screen";
                return;
            }
            Rectangle r = d.RenderCfg.CaptureRegion;
            _overlay = new CaptureRegionOverlay(new Rectangle(r.Left - 4, r.Top - 4, r.Width + 8, r.Height + 8));
            _overlay.CaptureBoundsChanged += rect =>
            {
                if (IsDisposed) return;
                BeginInvoke((Action)(() =>
                {
                    _numRegX.Value = Math.Max(_numRegX.Minimum, Math.Min(_numRegX.Maximum, rect.Left));
                    _numRegY.Value = Math.Max(_numRegY.Minimum, Math.Min(_numRegY.Maximum, rect.Top));
                    _numRegW.Value = Math.Max(_numRegW.Minimum, Math.Min(_numRegW.Maximum, rect.Width));
                    _numRegH.Value = Math.Max(_numRegH.Minimum, Math.Min(_numRegH.Maximum, rect.Height));
                }));
            };
            _overlay.FormClosed += (s, e) => { _btnToggleOverlay.Text = "Show / Move Capture Box on Screen"; };
            _overlay.Show();
            _btnToggleOverlay.Text = "Hide Capture Box (Keep Capturing)";
        }

        private void ToggleConnect()
        {
            var d = Active;
            if (d == null) return;
            if (d.Transport.IsConnected)
            {
                d.Streaming = false;
                d.Transport.Disconnect();
            }
            else
            {
                d.TryConnect();
            }
            RefreshConnectionUi();
        }

        private void ToggleStreaming()
        {
            var d = Active;
            if (d == null) return;
            if (!d.Transport.IsConnected)
            {
                if (!d.TryConnect()) { RefreshConnectionUi(); return; }
                d.Streaming = true;
            }
            else
            {
                d.Streaming = !d.Streaming;
            }
            RefreshConnectionUi();
        }

        private void RefreshConnectionUi()
        {
            var d = Active;
            if (d == null) return;
            if (d.Transport.IsConnected)
            {
                string refreshTxt = d.Cfg.AutoRefreshMinutes > 0
                    ? string.Format(" | Refresh: {0}m (last {1})", d.Cfg.AutoRefreshMinutes, d.LastRefreshUtc.ToLocalTime().ToString("HH:mm"))
                    : "";
                _lblStatus.Text = string.Format("Connected: {0} ({1}x{2}) | {3}\n{4}{5}",
                    d.Transport.ModelName ?? d.Cfg.Name,
                    d.SyncOpts.PanelWidth, d.SyncOpts.PanelHeight,
                    d.Transport.Kind,
                    d.Streaming ? "Streaming Active" : "Paused",
                    refreshTxt);
                _lblStatus.ForeColor = Color.LimeGreen;
                _btnConnect.Text = "Disconnect";
                _btnStream.Text = d.Streaming ? "Pause Display" : "Start Display";
                _btnStream.BackColor = d.Streaming ? Color.FromArgb(217, 119, 6) : Color.FromArgb(16, 185, 129);
            }
            else
            {
                _lblStatus.Text = "Disconnected: " + (d.Transport.LastError ?? "Not connected");
                _lblStatus.ForeColor = Color.Orange;
                _btnConnect.Text = "Connect";
                _btnStream.Text = "Start Display";
                _btnStream.BackColor = Color.FromArgb(16, 185, 129);
            }
        }

        private void UpdateDiagReplyLabel()
        {
            var d = Active;
            if (_lblDiagReply == null || d == null || IsDisposed) return;
            _lblDiagReply.Text = string.Format("CmdReply: {0}\nFrameACK: {1}",
                d.Transport.LastCmdReplyHex ?? "--",
                d.Transport.LastAckHex ?? "--");
        }

        private void RefreshLivePreviewAndMetrics()
        {
            var d = Active;
            if (d == null || IsDisposed) return;

            Bitmap prev = d.TakePreviewClone();
            if (prev != null)
            {
                var old = _previewBox.Image;
                _previewBox.Image = prev;
                if (old != null) old.Dispose();
            }

            if (d.Streaming)
            {
                _lblMetrics.Text = string.Format("FPS: {0:0.0}  |  ACK[2]: 0x{1:X2}  |  Frame: {2} ms",
                    d.SmoothFps, d.Transport.LastAckByte2, d.LastFrameMs);
                UpdateDiagReplyLabel();
            }

            var snap = _mgr.GetSharedTelemetry();
            if (_lblHudTelemetry != null)
            {
                _lblHudTelemetry.Text = string.Format(
                    "Live: CPU {0:0}% ({1:0.0}GHz)  |  GPU ({7}): {2} {3:0}% [{8}]  |  RAM {4:0}%  |  Disk {5:0}%\nCPU Temp: {6}",
                    snap.CpuLoadPercent,
                    snap.CpuClockMHz / 1000.0,
                    snap.GpuTempC.HasValue ? string.Format("{0:0}°C", snap.GpuTempC.Value) : "--°",
                    snap.GpuLoadPercent,
                    snap.RamLoadPercent,
                    snap.DiskUsedPercent,
                    snap.CpuTempC.HasValue
                        ? string.Format("{0:0}°C ({1})", snap.CpuTempC.Value, snap.CpuTempSource)
                        : "Using CPU Clock (run LibreHardwareMonitor or HWiNFO64 Shared Mem for °C)",
                    snap.GpuName,
                    snap.GpuSourceUsed);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_forceExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                _trayIcon.ShowBalloonTip(1500, "AddonCaseScreens (ACS)", "Running in system tray.", ToolTipIcon.Info);
                return;
            }
            if (_uiRefreshTimer != null) _uiRefreshTimer.Stop();
            if (_themeTimer != null) _themeTimer.Stop();
            if (_overlay != null && !_overlay.IsDisposed) _overlay.Close();
            _mgr.SaveState();
            _mgr.Dispose();
            _stats.Dispose();
            if (_trayIcon != null) _trayIcon.Dispose();
            if (_appIcon != null) { _appIcon.Dispose(); _appIcon = null; }
            base.OnFormClosing(e);
        }

        public static void RunApp(string baseDir = null)
        {
            try { SetCurrentProcessExplicitAppUserModelID("AddonCaseScreens.ACS"); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(baseDir));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace OpenWrtSideRouter
{
    public sealed class MainForm : Form
    {
        private static readonly Color BgWindow = Color.FromArgb(15, 23, 42);      // #0F172A
        private static readonly Color BgCard = Color.FromArgb(22, 33, 56);        // #162138
        private static readonly Color BgCardBorder = Color.FromArgb(44, 62, 96);  // #2C3E60
        private static readonly Color BgLog = Color.FromArgb(11, 17, 32);         // #0B1120
        private static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);
        private static readonly Color TextMuted = Color.FromArgb(148, 163, 184);
        private static readonly Color AccentCyan = Color.FromArgb(56, 189, 248);  // #38BDF8
        private static readonly Color AccentEmerald = Color.FromArgb(16, 185, 129); // #10B981
        private static readonly Color AccentEmeraldHover = Color.FromArgb(5, 150, 105);
        private static readonly Color AccentCoral = Color.FromArgb(239, 68, 68);  // #EF4444
        private static readonly Color AccentCoralHover = Color.FromArgb(220, 38, 38);
        private static readonly Color AccentAmber = Color.FromArgb(245, 158, 11); // #F59E0B
        private static readonly Color BtnSecondaryBg = Color.FromArgb(30, 41, 59);
        private static readonly Color BtnSecondaryHover = Color.FromArgb(51, 65, 85);

        private readonly bool _previewMode;
        private readonly string _screenshotPath;
        private GatewaySnapshot _snapshot;
        private bool _busy;

        private NotifyIcon _trayIcon;
        private Label _lblStatusPill;
        private Panel _topologyPanel;
        private Label _lblAdapter;
        private Label _lblDnsMtu;
        private Label _lblVmStatus;
        private Label _lblNote;
        private Button _btnEnable;
        private Button _btnDisable;
        private Button _btnLuci;
        private Button _btnProvision;
        private Button _btnRefresh;
        private Button _btnUninstall;
        private RichTextBox _logBox;
        private System.Windows.Forms.Timer _refreshTimer;

        public MainForm(bool previewMode, string screenshotPath)
        {
            _previewMode = previewMode;
            _screenshotPath = screenshotPath;
            _snapshot = new GatewaySnapshot();

            InitializeComponent();
            ApplyIcon();
            InitializeTrayIcon();

            Load += delegate(object sender, EventArgs e)
            {
                AppendLog("OpenWrt Side-Router v1.0.0 ready.");
                if (_previewMode)
                {
                    AppendLog("Running in --preview mode (simulated topology, zero live changes).");
                    ApplySnapshot(NetworkEngine.InspectLiveStatus(true));
                }
                else
                {
                    if (!NetworkEngine.IsElevated())
                    {
                        AppendLog("Note: running without Administrator rights (read-only status mode).");
                    }
                    RefreshStatusAsync(true);
                }

                if (!string.IsNullOrEmpty(_screenshotPath))
                {
                    System.Windows.Forms.Timer shotTimer = new System.Windows.Forms.Timer();
                    shotTimer.Interval = 450;
                    shotTimer.Tick += delegate(object s2, EventArgs e2)
                    {
                        shotTimer.Stop();
                        shotTimer.Dispose();
                        CaptureScreenshot(_screenshotPath);
                        Close();
                    };
                    shotTimer.Start();
                }
            };

            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (_refreshTimer != null)
                {
                    _refreshTimer.Stop();
                    _refreshTimer.Dispose();
                }
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                }
            };
        }

        private void InitializeComponent()
        {
            Text = "OpenWrt Side-Router";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(800, 650);
            MinimumSize = new Size(760, 600);
            MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            BackColor = BgWindow;
            ForeColor = TextPrimary;
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
            DoubleBuffered = true;

            // Header panel
            Panel header = new Panel();
            header.Bounds = new Rectangle(24, 18, 736, 62);
            header.BackColor = BgWindow;
            Controls.Add(header);

            PictureBox picLogo = new PictureBox();
            picLogo.Bounds = new Rectangle(0, 6, 48, 48);
            picLogo.SizeMode = PictureBoxSizeMode.Zoom;
            string pngPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "app-icon.png");
            string rootPng = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "assets", "app-icon.png");
            if (File.Exists(pngPath))
            {
                picLogo.Image = Image.FromFile(pngPath);
            }
            else if (File.Exists(rootPng))
            {
                picLogo.Image = Image.FromFile(rootPng);
            }
            header.Controls.Add(picLogo);

            Label lblTitle = new Label();
            lblTitle.Text = "OpenWrt Side-Router";
            lblTitle.Font = new Font("Segoe UI", 17f, FontStyle.Bold);
            lblTitle.ForeColor = TextPrimary;
            lblTitle.Bounds = new Rectangle(60, 4, 420, 32);
            header.Controls.Add(lblTitle);

            Label lblSubtitle = new Label();
            lblSubtitle.Text = "Transparent Hyper-V x86_64 Bypass Gateway  |  Zero TUN/TAP  |  Auto-Subnet Sync";
            lblSubtitle.Font = new Font("Segoe UI", 8.8f, FontStyle.Regular);
            lblSubtitle.ForeColor = TextMuted;
            lblSubtitle.Bounds = new Rectangle(62, 36, 520, 20);
            header.Controls.Add(lblSubtitle);

            _lblStatusPill = new Label();
            _lblStatusPill.Text = "STANDBY";
            _lblStatusPill.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            _lblStatusPill.ForeColor = Color.White;
            _lblStatusPill.BackColor = AccentAmber;
            _lblStatusPill.TextAlign = ContentAlignment.MiddleCenter;
            _lblStatusPill.Bounds = new Rectangle(590, 15, 146, 30);
            _lblStatusPill.Paint += PaintRoundedLabelBorder;
            header.Controls.Add(_lblStatusPill);

            // Topology card
            _topologyPanel = new Panel();
            _topologyPanel.Bounds = new Rectangle(24, 92, 736, 150);
            _topologyPanel.BackColor = BgCard;
            _topologyPanel.Paint += PaintTopologyCard;
            Controls.Add(_topologyPanel);

            // Details strip card
            Panel detailsCard = new Panel();
            detailsCard.Bounds = new Rectangle(24, 254, 736, 78);
            detailsCard.BackColor = BgCard;
            detailsCard.Paint += PaintCardBorder;
            Controls.Add(detailsCard);

            _lblAdapter = MakeInfoLabel(detailsCard, "Adapter: (detecting)", 16, 12, 370);
            _lblVmStatus = MakeInfoLabel(detailsCard, "VM State: Checking...", 400, 12, 320);
            _lblDnsMtu = MakeInfoLabel(detailsCard, "DNS: -   |   MTU: 1500   |   DHCP: -", 16, 36, 704);

            _lblNote = new Label();
            _lblNote.Text = "Detecting current network topology...";
            _lblNote.Font = new Font("Segoe UI", 8.3f, FontStyle.Italic);
            _lblNote.ForeColor = AccentCyan;
            _lblNote.Bounds = new Rectangle(16, 56, 704, 18);
            detailsCard.Controls.Add(_lblNote);

            // Primary action buttons
            _btnEnable = MakePrimaryButton("Enable Side-Router", AccentEmerald, AccentEmeraldHover, 24, 346, 358, 48);
            _btnEnable.Click += OnEnableClicked;
            Controls.Add(_btnEnable);

            _btnDisable = MakePrimaryButton("Disable && Restore DHCP", AccentCoral, AccentCoralHover, 402, 346, 358, 48);
            _btnDisable.Click += OnDisableClicked;
            Controls.Add(_btnDisable);

            // Secondary toolbar buttons
            _btnLuci = MakeSecondaryButton("Open LuCI Web Panel", 24, 406, 190, 34);
            _btnLuci.Click += OnOpenLuciClicked;
            Controls.Add(_btnLuci);

            _btnProvision = MakeSecondaryButton("Setup / Provision VM", 226, 406, 190, 34);
            _btnProvision.Click += OnProvisionClicked;
            Controls.Add(_btnProvision);

            _btnRefresh = MakeSecondaryButton("Refresh Status", 428, 406, 160, 34);
            _btnRefresh.Click += delegate(object s, EventArgs e) { RefreshStatusAsync(false); };
            Controls.Add(_btnRefresh);

            _btnUninstall = MakeSecondaryButton("Uninstall VM", 600, 406, 160, 34);
            _btnUninstall.Click += OnUninstallClicked;
            Controls.Add(_btnUninstall);

            // Log header
            Label lblLogTitle = new Label();
            lblLogTitle.Text = "ACTIVITY LOG";
            lblLogTitle.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
            lblLogTitle.ForeColor = TextMuted;
            lblLogTitle.Bounds = new Rectangle(26, 452, 200, 16);
            Controls.Add(lblLogTitle);

            // Log panel
            Panel logFrame = new Panel();
            logFrame.Bounds = new Rectangle(24, 470, 736, 126);
            logFrame.BackColor = BgLog;
            logFrame.Padding = new Padding(6);
            logFrame.Paint += PaintCardBorder;
            Controls.Add(logFrame);

            _logBox = new RichTextBox();
            _logBox.Dock = DockStyle.Fill;
            _logBox.BackColor = BgLog;
            _logBox.ForeColor = Color.FromArgb(203, 213, 225);
            _logBox.BorderStyle = BorderStyle.None;
            _logBox.ReadOnly = true;
            _logBox.Font = new Font("Consolas", 8.8f, FontStyle.Regular);
            logFrame.Controls.Add(_logBox);

            // Optional periodic refresh (disabled in preview/screenshot mode).
            if (!_previewMode && string.IsNullOrEmpty(_screenshotPath))
            {
                _refreshTimer = new System.Windows.Forms.Timer();
                _refreshTimer.Interval = 15000;
                _refreshTimer.Tick += delegate(object s, EventArgs e)
                {
                    if (!_busy)
                    {
                        RefreshStatusAsync(true);
                    }
                };
                _refreshTimer.Start();
            }
        }

        private Label MakeInfoLabel(Control parent, string text, int x, int y, int w)
        {
            Label lbl = new Label();
            lbl.Text = text;
            lbl.Font = new Font("Segoe UI", 8.8f, FontStyle.Regular);
            lbl.ForeColor = TextPrimary;
            lbl.Bounds = new Rectangle(x, y, w, 20);
            parent.Controls.Add(lbl);
            return lbl;
        }

        private Button MakePrimaryButton(string text, Color bg, Color hover, int x, int y, int w, int h)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.Bounds = new Rectangle(x, y, w, h);
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 0;
            btn.FlatAppearance.MouseOverBackColor = hover;
            btn.FlatAppearance.MouseDownBackColor = hover;
            btn.BackColor = bg;
            btn.ForeColor = Color.White;
            btn.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
            btn.Cursor = Cursors.Hand;
            return btn;
        }

        private Button MakeSecondaryButton(string text, int x, int y, int w, int h)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.Bounds = new Rectangle(x, y, w, h);
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = BgCardBorder;
            btn.FlatAppearance.MouseOverBackColor = BtnSecondaryHover;
            btn.BackColor = BtnSecondaryBg;
            btn.ForeColor = TextPrimary;
            btn.Font = new Font("Segoe UI", 8.8f, FontStyle.Regular);
            btn.Cursor = Cursors.Hand;
            return btn;
        }

        private void ApplyIcon()
        {
            try
            {
                string icoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "app.ico");
                string rootIco = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "assets", "app.ico");
                if (File.Exists(icoPath))
                {
                    Icon = new Icon(icoPath);
                }
                else if (File.Exists(rootIco))
                {
                    Icon = new Icon(rootIco);
                }
                else
                {
                    Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                }
            }
            catch
            {
                // Ignore icon loading issues.
            }
        }

        private void InitializeTrayIcon()
        {
            try
            {
                ContextMenu menu = new ContextMenu();
                menu.MenuItems.Add("Show Dashboard", delegate(object s, EventArgs e)
                {
                    Show();
                    WindowState = FormWindowState.Normal;
                    Activate();
                });
                menu.MenuItems.Add("Enable Side-Router", OnEnableClicked);
                menu.MenuItems.Add("Disable & Restore DHCP", OnDisableClicked);
                menu.MenuItems.Add("-");
                menu.MenuItems.Add("Exit", delegate(object s, EventArgs e) { Close(); });

                _trayIcon = new NotifyIcon();
                _trayIcon.Icon = Icon;
                _trayIcon.Text = "OpenWrt Side-Router";
                _trayIcon.ContextMenu = menu;
                _trayIcon.Visible = string.IsNullOrEmpty(_screenshotPath);
                _trayIcon.DoubleClick += delegate(object s, EventArgs e)
                {
                    Show();
                    WindowState = FormWindowState.Normal;
                    Activate();
                };
            }
            catch
            {
                // Tray icon is optional.
            }
        }

        private void PaintCardBorder(object sender, PaintEventArgs e)
        {
            Control c = (Control)sender;
            using (Pen p = new Pen(BgCardBorder, 1))
            {
                e.Graphics.DrawRectangle(p, 0, 0, c.Width - 1, c.Height - 1);
            }
        }

        private void PaintRoundedLabelBorder(object sender, PaintEventArgs e)
        {
            Control c = (Control)sender;
            using (Pen p = new Pen(Color.FromArgb(60, 255, 255, 255), 1))
            {
                e.Graphics.DrawRectangle(p, 0, 0, c.Width - 1, c.Height - 1);
            }
        }

        private void PaintTopologyCard(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = _topologyPanel.Width;
            int h = _topologyPanel.Height;

            using (Pen border = new Pen(BgCardBorder, 1))
            {
                g.DrawRectangle(border, 0, 0, w - 1, h - 1);
            }

            // Section label
            using (Font f = new Font("Segoe UI", 8f, FontStyle.Bold))
            using (SolidBrush b = new SolidBrush(TextMuted))
            {
                g.DrawString("NETWORK TOPOLOGY  (AUTO-SUBNET L2/L3 BYPASS)", f, b, 16, 12);
            }

            bool activePath = (_snapshot.State == GatewayState.Active || _snapshot.State == GatewayState.Preview);
            Color linkColor = activePath ? AccentEmerald : Color.FromArgb(71, 85, 105);

            // Three node boxes: Modem -> OpenWrt VM -> Windows Host
            Rectangle box1 = new Rectangle(24, 42, 200, 86);
            Rectangle box2 = new Rectangle(268, 42, 200, 86);
            Rectangle box3 = new Rectangle(512, 42, 200, 86);

            // Arrows
            DrawArrow(g, box1.Right + 2, box1.Top + 43, box2.Left - 4, box2.Top + 43, linkColor, activePath);
            DrawArrow(g, box2.Right + 2, box2.Top + 43, box3.Left - 4, box3.Top + 43, linkColor, activePath);

            DrawNodeBox(g, box1, "MODEM / ROUTER", _snapshot.ModemGateway, "Upstream DHCP", AccentCyan);
            DrawNodeBox(g, box2, "OPENWRT x86_64 VM", _snapshot.OpenWrtIp,
                _snapshot.SerialPipeAvailable ? "COM1 Pipe Ready" : "Hyper-V Side-Router",
                activePath ? AccentEmerald : AccentCyan);
            DrawNodeBox(g, box3, "WINDOWS HOST", _snapshot.WindowsIp,
                _snapshot.DhcpEnabled ? "Mode: Direct DHCP" : "GW: " + _snapshot.ActiveGateway,
                activePath ? AccentEmerald : TextMuted);

            // Small bottom-right timestamp
            using (Font f = new Font("Segoe UI", 7.8f, FontStyle.Regular))
            using (SolidBrush b = new SolidBrush(TextMuted))
            {
                string ts = "Last checked: " + _snapshot.LastChecked;
                SizeF sz = g.MeasureString(ts, f);
                g.DrawString(ts, f, b, w - sz.Width - 14, 12);
            }
        }

        private void DrawNodeBox(Graphics g, Rectangle rect, string title, string ip, string sub, Color accent)
        {
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(15, 23, 42)))
            {
                g.FillRectangle(fill, rect);
            }
            using (Pen border = new Pen(accent, 1.5f))
            {
                g.DrawRectangle(border, rect);
            }
            // Top accent bar
            using (SolidBrush bar = new SolidBrush(accent))
            {
                g.FillRectangle(bar, rect.X, rect.Y, rect.Width, 4);
            }
            using (Font ft = new Font("Segoe UI", 7.8f, FontStyle.Bold))
            using (SolidBrush bt = new SolidBrush(accent))
            {
                g.DrawString(title, ft, bt, rect.X + 12, rect.Y + 14);
            }
            using (Font fi = new Font("Consolas", 13f, FontStyle.Bold))
            using (SolidBrush bi = new SolidBrush(TextPrimary))
            {
                g.DrawString(string.IsNullOrEmpty(ip) ? "-" : ip, fi, bi, rect.X + 12, rect.Y + 34);
            }
            using (Font fs = new Font("Segoe UI", 8.2f, FontStyle.Regular))
            using (SolidBrush bs = new SolidBrush(TextMuted))
            {
                g.DrawString(sub, fs, bs, rect.X + 12, rect.Y + 62);
            }
        }

        private void DrawArrow(Graphics g, int x1, int y1, int x2, int y2, Color color, bool solid)
        {
            using (Pen p = new Pen(color, 2.5f))
            {
                if (!solid)
                {
                    p.DashStyle = DashStyle.Dash;
                }
                g.DrawLine(p, x1, y1, x2 - 6, y2);
            }
            Point[] head = new Point[]
            {
                new Point(x2, y2),
                new Point(x2 - 8, y2 - 5),
                new Point(x2 - 8, y2 + 5)
            };
            using (SolidBrush b = new SolidBrush(color))
            {
                g.FillPolygon(b, head);
            }
        }

        private void ApplySnapshot(GatewaySnapshot snap)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<GatewaySnapshot>(ApplySnapshot), snap);
                return;
            }

            _snapshot = snap;
            _lblStatusPill.Text = snap.StatusLabel;

            switch (snap.State)
            {
                case GatewayState.Active:
                    _lblStatusPill.BackColor = AccentEmerald;
                    break;
                case GatewayState.Preview:
                    _lblStatusPill.BackColor = Color.FromArgb(14, 165, 233);
                    break;
                case GatewayState.Mismatch:
                case GatewayState.NotProvisioned:
                    _lblStatusPill.BackColor = AccentCoral;
                    break;
                default:
                    _lblStatusPill.BackColor = AccentAmber;
                    break;
            }

            _lblAdapter.Text = "Adapter: " + snap.AdapterName;
            _lblVmStatus.Text = string.Format("VM: {0}  |  COM1 Pipe: {1}",
                snap.VmState, snap.SerialPipeAvailable ? "Ready" : "Offline");
            _lblDnsMtu.Text = string.Format("DNS: {0}   |   MTU: {1}   |   DHCP: {2}   |   IPv6: {3}",
                snap.DnsServers,
                snap.Mtu,
                snap.DhcpEnabled ? "Enabled" : "Static",
                snap.Ipv6Enabled ? "On" : "Off");
            _lblNote.Text = snap.Note;

            if (_trayIcon != null)
            {
                string tip = string.Format("OpenWrt Side-Router ({0})", snap.StatusLabel);
                _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            }

            _topologyPanel.Invalidate();
        }

        private void SetBusy(bool busy)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<bool>(SetBusy), busy);
                return;
            }
            _busy = busy;
            _btnEnable.Enabled = !busy;
            _btnDisable.Enabled = !busy;
            _btnProvision.Enabled = !busy;
            _btnRefresh.Enabled = !busy;
            _btnUninstall.Enabled = !busy;
            Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        }

        private void AppendLog(string message)
        {
            if (IsDisposed)
            {
                return;
            }
            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(AppendLog), message);
                return;
            }
            string line = string.Format("[{0}] {1}{2}", DateTime.Now.ToString("HH:mm:ss"), message, Environment.NewLine);
            _logBox.AppendText(line);
            _logBox.SelectionStart = _logBox.TextLength;
            _logBox.ScrollToCaret();
        }

        private void RefreshStatusAsync(bool quiet)
        {
            if (_previewMode)
            {
                ApplySnapshot(NetworkEngine.InspectLiveStatus(true));
                return;
            }
            if (!quiet)
            {
                AppendLog("Refreshing live network status...");
            }
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                GatewaySnapshot snap = NetworkEngine.InspectLiveStatus(false);
                ApplySnapshot(snap);
                if (!quiet)
                {
                    AppendLog(string.Format("Status: {0} | Modem={1} | OpenWrt={2} | Windows={3}",
                        snap.StatusLabel, snap.ModemGateway, snap.OpenWrtIp, snap.WindowsIp));
                }
            });
        }

        private void OnEnableClicked(object sender, EventArgs e)
        {
            if (_previewMode)
            {
                AppendLog("[Preview] Simulated Enable Side-Router (no live changes made).");
                return;
            }
            if (_busy)
            {
                return;
            }
            SetBusy(true);
            AppendLog("Starting Side-Router activation...");
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                string summary;
                bool ok = NetworkEngine.EnableSideRouter(AppendLog, out summary);
                AppendLog((ok ? "OK: " : "ERROR: ") + summary);
                ApplySnapshot(NetworkEngine.InspectLiveStatus(false));
                SetBusy(false);
            });
        }

        private void OnDisableClicked(object sender, EventArgs e)
        {
            if (_previewMode)
            {
                AppendLog("[Preview] Simulated Disable & Restore DHCP (no live changes made).");
                return;
            }
            if (_busy)
            {
                return;
            }
            SetBusy(true);
            AppendLog("Disabling Side-Router and restoring DHCP...");
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                string summary;
                bool ok = NetworkEngine.DisableAndRestore(AppendLog, out summary);
                AppendLog((ok ? "OK: " : "ERROR: ") + summary);
                ApplySnapshot(NetworkEngine.InspectLiveStatus(false));
                SetBusy(false);
            });
        }

        private void OnOpenLuciClicked(object sender, EventArgs e)
        {
            string ip = NetworkEngine.TestValidIpv4(_snapshot.OpenWrtIp) ? _snapshot.OpenWrtIp : "192.168.1.50";
            string url = "http://" + ip;
            AppendLog("Opening OpenWrt LuCI panel: " + url);
            if (_previewMode)
            {
                return;
            }
            try
            {
                Process.Start(url);
            }
            catch (Exception ex)
            {
                AppendLog("Failed to open browser: " + ex.Message);
            }
        }

        private void OnProvisionClicked(object sender, EventArgs e)
        {
            if (_previewMode)
            {
                AppendLog("[Preview] Provision wizard skipped in preview mode.");
                return;
            }
            if (_busy)
            {
                return;
            }
            if (!NetworkEngine.IsElevated())
            {
                MessageBox.Show(
                    "Administrator rights are required to provision Hyper-V and create the External virtual switch.",
                    "OpenWrt Side-Router",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            List<PhysicalNicInfo> nics = HyperVProvisioner.GetActivePhysicalAdapters();
            if (nics.Count == 0)
            {
                MessageBox.Show(
                    "No active physical network adapter was detected. Connect an Ethernet cable and try again.",
                    "OpenWrt Side-Router",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            string chosenNic = nics[0].Name;
            if (nics.Count > 1)
            {
                chosenNic = ShowNicPickerDialog(nics);
                if (string.IsNullOrEmpty(chosenNic))
                {
                    AppendLog("Provisioning cancelled by user.");
                    return;
                }
            }

            SetBusy(true);
            AppendLog("Starting Hyper-V provisioning using adapter: " + chosenNic);
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                bool rebootRequired;
                string summary;
                bool ok = HyperVProvisioner.ProvisionEnvironment(chosenNic, AppendLog, out rebootRequired, out summary);
                AppendLog((ok ? "OK: " : "ERROR: ") + summary);
                ApplySnapshot(NetworkEngine.InspectLiveStatus(false));
                SetBusy(false);

                if (rebootRequired)
                {
                    BeginInvoke(new Action(delegate()
                    {
                        MessageBox.Show(summary, "Reboot Required", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }));
                }
            });
        }

        private string ShowNicPickerDialog(List<PhysicalNicInfo> nics)
        {
            using (Form dlg = new Form())
            {
                dlg.Text = "Select Physical Network Adapter";
                dlg.Size = new Size(460, 200);
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.BackColor = BgWindow;
                dlg.ForeColor = TextPrimary;

                Label lbl = new Label();
                lbl.Text = "Choose the physical adapter to bridge with OpenWrt-External:";
                lbl.Bounds = new Rectangle(18, 18, 410, 24);
                dlg.Controls.Add(lbl);

                ComboBox cb = new ComboBox();
                cb.DropDownStyle = ComboBoxStyle.DropDownList;
                cb.Bounds = new Rectangle(18, 48, 408, 28);
                for (int i = 0; i < nics.Count; i++)
                {
                    cb.Items.Add(nics[i]);
                }
                cb.SelectedIndex = 0;
                dlg.Controls.Add(cb);

                Button btnOk = new Button();
                btnOk.Text = "Continue";
                btnOk.DialogResult = DialogResult.OK;
                btnOk.Bounds = new Rectangle(236, 100, 90, 32);
                btnOk.FlatStyle = FlatStyle.Flat;
                btnOk.BackColor = AccentEmerald;
                btnOk.ForeColor = Color.White;
                dlg.Controls.Add(btnOk);

                Button btnCancel = new Button();
                btnCancel.Text = "Cancel";
                btnCancel.DialogResult = DialogResult.Cancel;
                btnCancel.Bounds = new Rectangle(336, 100, 90, 32);
                btnCancel.FlatStyle = FlatStyle.Flat;
                btnCancel.BackColor = BtnSecondaryBg;
                btnCancel.ForeColor = TextPrimary;
                dlg.Controls.Add(btnCancel);

                dlg.AcceptButton = btnOk;
                dlg.CancelButton = btnCancel;

                if (dlg.ShowDialog(this) == DialogResult.OK && cb.SelectedItem != null)
                {
                    return ((PhysicalNicInfo)cb.SelectedItem).Name;
                }
                return null;
            }
        }

        private void OnUninstallClicked(object sender, EventArgs e)
        {
            if (_previewMode)
            {
                AppendLog("[Preview] Uninstall skipped in preview mode.");
                return;
            }
            DialogResult confirm = MessageBox.Show(
                "This will restore Windows networking to DHCP, stop and remove the OpenWrt-Gateway VM, "
                + "remove the OpenWrt-External Hyper-V switch, and delete C:\\ProgramData\\OpenWrt-SideRouter.\n\nContinue?",
                "Confirm Uninstall",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes)
            {
                return;
            }

            SetBusy(true);
            AppendLog("Uninstalling OpenWrt Side-Router environment...");
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                string summary;
                bool ok = HyperVProvisioner.UninstallEnvironment(AppendLog, out summary);
                AppendLog((ok ? "OK: " : "ERROR: ") + summary);
                ApplySnapshot(NetworkEngine.InspectLiveStatus(false));
                SetBusy(false);
            });
        }

        private void CaptureScreenshot(string outputPath)
        {
            try
            {
                string dir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                using (Bitmap bmp = new Bitmap(Width, Height))
                {
                    DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                    // RichTextBox is a native Win32 control that DrawToBitmap leaves blank;
                    // paint the live log lines into the screenshot rectangle so the preview is faithful.
                    if (_logBox != null && _logBox.TextLength > 0)
                    {
                        Point screenPt = _logBox.PointToScreen(Point.Empty);
                        Point formPt = new Point(screenPt.X - Left, screenPt.Y - Top);
                        Rectangle logRect = new Rectangle(formPt.X + 4, formPt.Y + 4, _logBox.Width - 8, _logBox.Height - 8);
                        using (Graphics g = Graphics.FromImage(bmp))
                        using (SolidBrush bg = new SolidBrush(BgLog))
                        using (SolidBrush fg = new SolidBrush(Color.FromArgb(203, 213, 225)))
                        using (Font f = new Font("Consolas", 8.8f, FontStyle.Regular))
                        {
                            g.FillRectangle(bg, logRect);
                            g.DrawString(_logBox.Text, f, fg, logRect);
                        }
                    }
                    bmp.Save(outputPath, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Screenshot failed: " + ex.Message);
            }
        }
    }
}

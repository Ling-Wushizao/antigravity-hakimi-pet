using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace HakimiPet
{
    public class MainWindow : Window
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        private readonly HakimiSpriteControl _pet;
        private readonly Border _bubbleBorder;
        private readonly TextBlock _bubbleText;
        private readonly Border _badgeBorder;
        private readonly TextBlock _statusBadge;
        private readonly ScaleTransform _rootScale;
        private readonly DispatcherTimer _animTimer;
        private readonly AntigravitySyncEngine _syncEngine;
        private readonly PetSettings _settings;
        private readonly Random _rng = new Random();

        private Forms.NotifyIcon _trayIcon;
        private SyncSnapshot _latestSnapshot = new SyncSnapshot();
        private int _lastCompletionSerial;
        private int _lastErrorSerial;

        // Long-press drag, throw & bounded drop physics
        private bool _mouseDownPending;
        private DateTime _mouseDownUtc;
        private System.Windows.Point _mouseDownPetPt;
        private bool _isDragging;
        private bool _isAirborne;
        private double _landingTargetY;
        private System.Windows.Point _dragStartOffset;
        private double _lastScreenX;
        private double _lastScreenY;
        private double _velX;
        private double _velY;
        private double _shakeEnergy;

        // Timers & speech throttling
        private DateTime _lastTickUtc = DateTime.UtcNow;
        private DateTime _bubbleHideUtc = DateTime.UtcNow.AddSeconds(5);
        private DateTime _lastAutoToolSpeechUtc = DateTime.MinValue;
        private DateTime _manualOverrideUntilUtc = DateTime.MinValue;
        private PetMood _manualMood = PetMood.Idle;
        private DateTime _lastClickUtc = DateTime.MinValue;
        private int _rapidClickCount;
        private DateTime _wokeFromSleepUntilUtc = DateTime.MinValue;

        // Head-rub stroke & wake gesture
        private double _lastHoverX = -1;
        private double _rubAccum;
        private DateTime _lastRubTriggerUtc = DateTime.MinValue;

        // Satiety (hunger/fullness: 0..100, decays over time)
        private double _satiety = 0.0;

        // Autonomous patrol & tease-chase mode
        private bool _chaseMouseMode = false;
        private bool _isPatrolling = false;
        private double _patrolTargetX;
        private double _patrolIdleClock;
        private double _nextPatrolSeconds = 18.0;

        // Fullscreen game auto-hide, AGY lifecycle sync & time-of-day care
        private double _slowCheckClock;
        private bool _hiddenForFullscreen = false;
        private bool _hasSeenAntigravityAlive = false;
        private DateTime _agyOfflineSinceUtc = DateTime.MinValue;
        private DateTime _sessionStartUtc = DateTime.UtcNow;
        private DateTime _nextStretchReminderUtc = DateTime.UtcNow.AddMinutes(50);

        private enum WorkAccompanyMode
        {
            StayAndWork,
            PeekBorder,
            WanderBriefly
        }

        // AGY window border peeking & random accompany state
        private bool _inPeekSession = false;
        private bool _returningFromPeek = false;
        private double _prePeekLeft = -1;
        private double _prePeekTop = -1;
        private DateTime _demoPeekUntilUtc = DateTime.MinValue;
        private DateTime _agyRectSampleUtc = DateTime.MinValue;
        private bool _hasAgyRect = false;
        private Rect _cachedAgyRect;
        private bool _wasWorkingTurn = false;
        private WorkAccompanyMode _currentTurnMode = WorkAccompanyMode.StayAndWork;
        private bool _peekDismissedThisTurn = false;
        private DateTime _peekSuppressedUntilUtc = DateTime.MinValue;
        private DateTime _workTurnStartUtc = DateTime.MinValue;
        private bool _midTurnPeekChecked = false;
        private double _peekAnchorRatio = 0.72;
        private int _peekEdgeRoll = 0;

        // Context menu items
        private MenuItem _miSyncInfo;
        private MenuItem _miAffectionInfo;
        private MenuItem _miChaseMode;
        private MenuItem _miAllowPatrol;
        private MenuItem _miPeekOnWork;
        private MenuItem _miTopmost;
        private MenuItem _miShowBubble;
        private MenuItem _miFullscreenHide;
        private MenuItem _miExitWithAgy;

        public MainWindow(string lsAddress, string csrfToken, string conversationId)
        {
            _settings = PetSettings.Load();

            Title = "哈基米猫娘桌宠 (Antigravity Sync)";
            Width = 280 * _settings.Scale;
            Height = 320 * _settings.Scale;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = _settings.Topmost;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;

            Grid rootGrid = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            _rootScale = new ScaleTransform(_settings.Scale, _settings.Scale, 0, 0);
            rootGrid.LayoutTransform = _rootScale;
            Content = rootGrid;

            Rect wa = SystemParameters.WorkArea;
            double groundY = GetGroundTop(wa);
            if (_settings.HasSavedPosition)
            {
                Left = Math.Max(wa.Left - 20, Math.Min(wa.Right - Width + 20, _settings.Left));
                Top = Math.Max(wa.Top, Math.Min(groundY, _settings.Top));
            }
            else
            {
                Left = wa.Right - Width - 16;
                Top = groundY;
            }

            Canvas layout = new Canvas { Width = 280, Height = 320, Background = Brushes.Transparent };
            rootGrid.Children.Add(layout);

            // Clean speech bubble (no expensive blur Effect)
            _bubbleBorder = new Border
            {
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(11, 6, 11, 6),
                MaxWidth = 258,
                Background = new SolidColorBrush(Color.FromArgb(236, 32, 28, 62)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(220, 176, 158, 255)),
                BorderThickness = new Thickness(1.5)
            };
            _bubbleText = new TextBlock
            {
                Text = GetTimeGreeting(),
                Foreground = new SolidColorBrush(Color.FromRgb(246, 246, 255)),
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center
            };
            _bubbleBorder.Child = _bubbleText;
            _bubbleBorder.Visibility = _settings.ShowBubble ? Visibility.Visible : Visibility.Collapsed;
            Canvas.SetLeft(_bubbleBorder, 12);
            Canvas.SetTop(_bubbleBorder, 6);
            layout.Children.Add(_bubbleBorder);

            _pet = new HakimiSpriteControl();
            Canvas.SetLeft(_pet, 20);
            Canvas.SetTop(_pet, 52);
            layout.Children.Add(_pet);

            _badgeBorder = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(9, 2, 9, 2),
                Background = new SolidColorBrush(Color.FromArgb(196, 28, 26, 56)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(165, 162, 152, 255)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            _statusBadge = new TextBlock
            {
                Text = "● 同步中",
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromRgb(190, 218, 255))
            };
            _badgeBorder.Child = _statusBadge;
            _badgeBorder.MouseLeftButtonUp += delegate { FocusAntigravityWindow(); };
            Canvas.SetLeft(_badgeBorder, 98);
            Canvas.SetTop(_badgeBorder, 294);
            layout.Children.Add(_badgeBorder);

            _pet.MouseLeftButtonDown += OnPetMouseDown;
            _pet.MouseMove += OnPetMouseMove;
            _pet.MouseLeftButtonUp += OnPetMouseUp;
            _pet.MouseEnter += OnPetMouseEnter;
            _pet.MouseLeave += OnPetMouseLeave;
            _pet.MouseWheel += OnPetMouseWheel;

            BuildContextMenu();
            UpdateAffectionMenuText();
            InitTrayIcon();

            _syncEngine = new AntigravitySyncEngine(lsAddress, csrfToken, conversationId);
            _syncEngine.SnapshotUpdated += OnSnapshotUpdated;

            _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _animTimer.Tick += OnAnimationTick;
            _animTimer.Start();

            Closed += OnWindowClosed;
        }

        private double GetGroundTop(Rect workArea)
        {
            return workArea.Bottom - Height - 2;
        }

        private string GetTimeGreeting()
        {
            int h = DateTime.Now.Hour;
            string period = h < 6 ? "late" : (h < 11 ? "morning" : (h < 14 ? "noon" : (h < 19 ? "afternoon" : (h < 23 ? "evening" : "late"))));
            _settings.LastGreetingPeriod = period;
            if (period == "morning") return "早安喵~ 今天也要元气满满少出 Bug！";
            if (period == "noon") return "中午好喵~ 记得按时吃饭补充能量哦！";
            if (period == "afternoon") return "下午好喵~ 来摸摸头或者滚轮喂块小鱼饼干吧！";
            if (period == "evening") return "晚上好喵~ 本喵陪你一起高效收工！";
            return "夜深啦喵…忙完这阵记得早点休息哦~";
        }

        private void BuildContextMenu()
        {
            ContextMenu menu = new ContextMenu();

            // 1. Top read-only status
            _miAffectionInfo = new MenuItem { Header = "", IsEnabled = false };
            menu.Items.Add(_miAffectionInfo);

            _miSyncInfo = new MenuItem { Header = "同步状态: 初始化中...", IsEnabled = false };
            menu.Items.Add(_miSyncInfo);

            menu.Items.Add(new Separator());

            // 2. Play with Hakimi
            MenuItem miPlay = new MenuItem { Header = "和猫猫玩" };

            MenuItem miPet = new MenuItem { Header = "摸摸头 (顺毛)" };
            miPet.Click += delegate { DoHeadPat(false); };
            miPlay.Items.Add(miPet);

            MenuItem miFeed = new MenuItem { Header = "投喂小鱼饼干 (滚轮)" };
            miFeed.Click += delegate { DoFeedSnack(); };
            miPlay.Items.Add(miFeed);

            MenuItem miSpin = new MenuItem { Header = "开心转圈跳 (双击)" };
            miSpin.Click += delegate { DoSpinJump(); };
            miPlay.Items.Add(miSpin);

            MenuItem miWalk = new MenuItem { Header = "出来散步巡逻" };
            miWalk.Click += delegate { StartPatrolWalkNow(); };
            miPlay.Items.Add(miWalk);

            _miChaseMode = new MenuItem { Header = "逗猫模式 (追鼠标)", IsCheckable = true, IsChecked = false };
            _miChaseMode.Click += delegate
            {
                _chaseMouseMode = _miChaseMode.IsChecked;
                if (!_chaseMouseMode) _pet.SetWalking(false, 1);
                ShowSpeech(_chaseMouseMode ? "喵呜！逗猫棒在哪里？本喵来抓啦！" : "呼~ 不追啦，歇会儿喵~", 3.2);
            };
            miPlay.Items.Add(_miChaseMode);

            MenuItem miHiss = new MenuItem { Header = "戳一下惹她哈气 (💔-2)" };
            miHiss.Click += delegate
            {
                ChangeAffection(-2, false, true);
                TriggerHiss("哈——！别戳本喵啦！！ (💔-2)", 4.0);
            };
            miPlay.Items.Add(miHiss);

            miPlay.Items.Add(new Separator());

            MenuItem miDemo = new MenuItem { Header = "表情演示" };
            AddDemoItem(miDemo, "从 AGY 边框探头偷瞄", delegate
            {
                _peekAnchorRatio = 0.24 + _rng.NextDouble() * 0.54;
                _peekEdgeRoll = _rng.Next(100);
                _peekDismissedThisTurn = false;
                _demoPeekUntilUtc = DateTime.UtcNow.AddSeconds(7.5);
                ShowSpeech("嘘…偷偷从边框后面探头看主人喵~", 4.0);
            });
            AddDemoItem(miDemo, "害羞捂脸", delegate { _pet.TriggerShyPoke(); ShowSpeech("唔姆…别一直盯着本喵看啦…", 3.0); });
            AddDemoItem(miDemo, "伸懒腰打哈欠", delegate { _pet.TriggerStretchWake(); ShowSpeech("哈啊——伸个大懒腰喵~", 3.0); });
            AddDemoItem(miDemo, "敲键盘写代码", delegate { _manualMood = PetMood.Coding; _manualOverrideUntilUtc = DateTime.UtcNow.AddSeconds(5.0); ShowSpeech("啪嗒啪嗒！全速敲代码中喵~", 4.5); });
            AddDemoItem(miDemo, "掏放大镜找 Bug", delegate { _manualMood = PetMood.Searching; _manualOverrideUntilUtc = DateTime.UtcNow.AddSeconds(5.0); ShowSpeech("让我用四角星放大镜瞧瞧喵~", 4.5); });
            AddDemoItem(miDemo, "蜷起来打个盹", delegate { _manualMood = PetMood.Sleepy; _manualOverrideUntilUtc = DateTime.UtcNow.AddSeconds(8.0); ShowSpeech("呼呼…先眯一会儿，摸我就醒哦 Zzz", 4.5); });
            miPlay.Items.Add(miDemo);

            menu.Items.Add(miPlay);

            // 3. Antigravity Sync
            MenuItem miAgy = new MenuItem { Header = "Antigravity 联动" };

            MenuItem miFocusAgy = new MenuItem { Header = "切回 Antigravity 窗口" };
            miFocusAgy.Click += delegate { FocusAntigravityWindow(); };
            miAgy.Items.Add(miFocusAgy);

            _miPeekOnWork = new MenuItem { Header = "干活时随机从 AGY 边框探头", IsCheckable = true, IsChecked = _settings.PeekOnWork };
            _miPeekOnWork.Click += delegate
            {
                _settings.PeekOnWork = _miPeekOnWork.IsChecked;
                if (!_settings.PeekOnWork) ExitPeekImmediate();
                _settings.Save();
            };
            miAgy.Items.Add(_miPeekOnWork);

            _miExitWithAgy = new MenuItem { Header = "随 Antigravity 关闭自动退出", IsCheckable = true, IsChecked = _settings.ExitWithAntigravity };
            _miExitWithAgy.Click += delegate
            {
                _settings.ExitWithAntigravity = _miExitWithAgy.IsChecked;
                _settings.Save();
            };
            miAgy.Items.Add(_miExitWithAgy);

            menu.Items.Add(miAgy);

            // 4. Appearance & Preferences
            MenuItem miPrefs = new MenuItem { Header = "外观与偏好" };

            MenuItem miScale = new MenuItem { Header = "桌宠大小" };
            AddDemoItem(miScale, "小 (80%)", delegate { SetPetScale(0.8); });
            AddDemoItem(miScale, "中 (100%)", delegate { SetPetScale(1.0); });
            AddDemoItem(miScale, "大 (125%)", delegate { SetPetScale(1.25); });
            miPrefs.Items.Add(miScale);

            _miTopmost = new MenuItem { Header = "始终置顶", IsCheckable = true, IsChecked = _settings.Topmost };
            _miTopmost.Click += delegate
            {
                _settings.Topmost = _miTopmost.IsChecked;
                Topmost = _settings.Topmost;
                _settings.Save();
            };
            miPrefs.Items.Add(_miTopmost);

            _miShowBubble = new MenuItem { Header = "显示状态气泡", IsCheckable = true, IsChecked = _settings.ShowBubble };
            _miShowBubble.Click += delegate
            {
                _settings.ShowBubble = _miShowBubble.IsChecked;
                if (!_settings.ShowBubble) _bubbleBorder.Visibility = Visibility.Collapsed;
                else ShowSpeech(_latestSnapshot.StatusMessage, 4.0);
                _settings.Save();
            };
            miPrefs.Items.Add(_miShowBubble);

            _miAllowPatrol = new MenuItem { Header = "允许待机时桌面散步", IsCheckable = true, IsChecked = _settings.AllowPatrol };
            _miAllowPatrol.Click += delegate
            {
                _settings.AllowPatrol = _miAllowPatrol.IsChecked;
                if (!_settings.AllowPatrol) StopPatrol();
                _settings.Save();
            };
            miPrefs.Items.Add(_miAllowPatrol);

            _miFullscreenHide = new MenuItem { Header = "全屏游戏/视频时自动避让", IsCheckable = true, IsChecked = _settings.PauseOnFullscreen };
            _miFullscreenHide.Click += delegate
            {
                _settings.PauseOnFullscreen = _miFullscreenHide.IsChecked;
                _settings.Save();
            };
            miPrefs.Items.Add(_miFullscreenHide);

            miPrefs.Items.Add(new Separator());

            MenuItem miResetPos = new MenuItem { Header = "回到屏幕右下角" };
            miResetPos.Click += delegate
            {
                ExitPeekImmediate();
                StopPatrol();
                _isAirborne = false;
                Rect wa = SystemParameters.WorkArea;
                Left = wa.Right - Width - 16;
                Top = GetGroundTop(wa);
                SaveCurrentPosition();
                ShowSpeech("回到右下角老位置啦喵~", 2.8);
            };
            miPrefs.Items.Add(miResetPos);

            menu.Items.Add(miPrefs);

            menu.Items.Add(new Separator());

            MenuItem miExit = new MenuItem { Header = "退出哈基米桌宠" };
            miExit.Click += delegate { Close(); };
            menu.Items.Add(miExit);

            ContextMenu = menu;
        }

        private static void AddDemoItem(MenuItem parent, string title, Action onClick)
        {
            MenuItem mi = new MenuItem { Header = title };
            mi.Click += delegate { onClick(); };
            parent.Items.Add(mi);
        }

        private void InitTrayIcon()
        {
            _trayIcon = new Forms.NotifyIcon
            {
                Text = "哈基米猫娘桌宠 (Antigravity 同步)",
                Icon = LoadTrayIcon(),
                Visible = true
            };

            Forms.ContextMenuStrip cms = new Forms.ContextMenuStrip();
            cms.Items.Add("显示并回到右下角", null, delegate
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    StopPatrol();
                    _hiddenForFullscreen = false;
                    Show();
                    Rect wa = SystemParameters.WorkArea;
                    Left = wa.Right - Width - 16;
                    Top = GetGroundTop(wa);
                    SaveCurrentPosition();
                    Activate();
                }));
            });
            cms.Items.Add("投喂小鱼饼干", null, delegate
            {
                Dispatcher.BeginInvoke(new Action(delegate { Show(); DoFeedSnack(); }));
            });
            cms.Items.Add("切回 Antigravity", null, delegate
            {
                Dispatcher.BeginInvoke(new Action(delegate { FocusAntigravityWindow(); }));
            });
            cms.Items.Add("退出", null, delegate
            {
                Dispatcher.BeginInvoke(new Action(delegate { Close(); }));
            });
            _trayIcon.ContextMenuStrip = cms;
            _trayIcon.DoubleClick += delegate
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _hiddenForFullscreen = false;
                    Show();
                    DoSpinJump();
                }));
            };
        }

        private static System.Drawing.Icon LoadTrayIcon()
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream s = asm.GetManifestResourceStream("hakimi.ico"))
                {
                    if (s != null) return new System.Drawing.Icon(s);
                }
            }
            catch { }
            try
            {
                return System.Drawing.Icon.ExtractAssociatedIcon(Process.GetCurrentProcess().MainModule.FileName);
            }
            catch
            {
                return System.Drawing.SystemIcons.Application;
            }
        }

        private void SetPetScale(double scale)
        {
            _settings.Scale = scale;
            _rootScale.ScaleX = scale;
            _rootScale.ScaleY = scale;
            Width = 280 * scale;
            Height = 320 * scale;
            Rect wa = SystemParameters.WorkArea;
            Top = Math.Min(Top, GetGroundTop(wa));
            Left = Math.Max(wa.Left, Math.Min(wa.Right - Width, Left));
            _settings.Save();
            ShowSpeech(string.Format("变身 {0}% 大小喵~", (int)(scale * 100)), 2.5);
        }

        private void SaveCurrentPosition()
        {
            _settings.Left = Left;
            _settings.Top = Top;
            _settings.HasSavedPosition = true;
            _settings.Save();
        }

        private int GetAffectionLevel()
        {
            int a = _settings.Affection;
            if (a >= 120) return 4;
            if (a >= 60) return 3;
            if (a >= 25) return 2;
            return 1;
        }

        private static string GetAffectionTitle(int level)
        {
            switch (level)
            {
                case 4: return "灵魂共鸣猫娘";
                case 3: return "贴心粘人精";
                case 2: return "熟悉搭档";
                default: return "戒备小猫";
            }
        }

        private void ChangeAffection(int delta, bool fed, bool announceLevelChange)
        {
            int oldLv = GetAffectionLevel();
            _settings.Affection = Math.Max(0, Math.Min(200, _settings.Affection + delta));
            if (fed) _settings.TotalSnacksFed++;
            int newLv = GetAffectionLevel();
            UpdateAffectionMenuText();
            _settings.Save();

            if (announceLevelChange && newLv != oldLv)
            {
                if (newLv > oldLv)
                {
                    _pet.TriggerSpinJump();
                    ShowSpeech(string.Format("好感度升到 Lv.{0}「{1}」啦！解锁更多亲密互动喵~", newLv, GetAffectionTitle(newLv)), 4.8);
                }
                else
                {
                    ShowSpeech(string.Format("呜…好感度降回 Lv.{0}「{1}」了…要温柔对本喵嘛…", newLv, GetAffectionTitle(newLv)), 4.5);
                }
            }
        }

        private void UpdateAffectionMenuText()
        {
            if (_miAffectionInfo == null) return;
            int level = GetAffectionLevel();
            int satPct = (int)Math.Round(_satiety);
            _miAffectionInfo.Header = string.Format(
                "♥ Lv.{0} {1} (好感:{2} | 饱腹:{3}% | 投喂:{4})",
                level, GetAffectionTitle(level), _settings.Affection, satPct, _settings.TotalSnacksFed);
        }

        private bool WakeIfSleeping()
        {
            PetMood cur = (DateTime.UtcNow < _manualOverrideUntilUtc) ? _manualMood : _latestSnapshot.Mood;
            if (cur == PetMood.Sleepy && DateTime.UtcNow > _wokeFromSleepUntilUtc)
            {
                _manualOverrideUntilUtc = DateTime.MinValue;
                _wokeFromSleepUntilUtc = DateTime.UtcNow.AddSeconds(90.0);
                _pet.TriggerStretchWake();
                ShowSpeech("唔姆…揉揉眼睛，本喵睡醒啦！有什么吩咐喵？", 3.8);
                return true;
            }
            return false;
        }

        private void DoHeadPat(bool gentleRub)
        {
            if (WakeIfSleeping()) return;
            StopPatrol();

            int lv = GetAffectionLevel();
            int oldLv = lv;
            int gain = gentleRub ? 1 : 2;
            ChangeAffection(gain, false, true);
            bool leveled = (GetAffectionLevel() != oldLv);

            if (lv == 1)
            {
                _pet.TriggerShyPoke();
                if (!leveled)
                {
                    string[] l1 = new string[]
                    {
                        "哼…别随便摸本喵头啦… (♥+" + gain + ")",
                        "虽然还不算熟…但毛发给你顺一下也行… (♥+" + gain + ")"
                    };
                    ShowSpeech(l1[_rng.Next(l1.Length)], 3.0);
                }
            }
            else if (lv == 2)
            {
                _pet.TriggerHeadPat(gentleRub);
                if (!leveled)
                {
                    string[] l2 = new string[]
                    {
                        "呼噜呼噜~ 摸耳朵好舒服喵~ (♥+" + gain + ")",
                        "能量充满！随时帮搭档干活喵！ (♥+" + gain + ")"
                    };
                    ShowSpeech(l2[_rng.Next(l2.Length)], 3.0);
                }
            }
            else
            {
                _pet.TriggerHeadPat(gentleRub);
                if (lv == 4 && !gentleRub && _rng.Next(100) < 30)
                {
                    _pet.TriggerSpinJump();
                }
                if (!leveled)
                {
                    string[] l34 = new string[]
                    {
                        "蹭蹭主人手心~ 呆毛都开心翘起来啦！(♥+" + gain + ")",
                        "最喜欢贴着主人了喵~ 永远不分开！(♥+" + gain + ")",
                        "呼噜呼噜~ 主人摸得本喵快融化啦~(♥+" + gain + ")"
                    };
                    ShowSpeech(l34[_rng.Next(l34.Length)], 3.2);
                }
            }
        }

        private void DoFeedSnack()
        {
            WakeIfSleeping();
            StopPatrol();

            if (_satiety >= 92.0)
            {
                _pet.TriggerFullRefuse();
                int oldLv = GetAffectionLevel();
                ChangeAffection(-1, false, true);
                if (GetAffectionLevel() == oldLv)
                {
                    string[] fullLines = new string[]
                    {
                        "嗝~ 都说吃撑啦还要硬塞… (💔-1)",
                        "小肚皮要炸开啦！真的吃不下嘛~ (💔-1)"
                    };
                    ShowSpeech(fullLines[_rng.Next(fullLines.Length)], 3.4);
                }
                return;
            }

            _satiety = Math.Min(100.0, _satiety + 28.0);
            _pet.TriggerEatSnack();
            int prevLv = GetAffectionLevel();
            ChangeAffection(4, true, true);
            if (GetAffectionLevel() == prevLv)
            {
                if (prevLv == 4 && _rng.Next(100) < 40)
                {
                    ShowSpeech(string.Format("主人亲手喂的星星鱼干最甜啦~ 爱你喵！(♥+4 | 饱腹 {0}%)", (int)Math.Round(_satiety)), 3.6);
                }
                else
                {
                    string[] lines = new string[]
                    {
                        "啊呜！小鱼饼干香香脆脆真好吃喵！！ (♥+4)",
                        "嚼嚼嚼~ 腮帮子塞得满满的，幸福喵~ (♥+4)",
                        string.Format("吃饱干活更有劲啦！(♥+4 | 饱腹 {0}%)", (int)Math.Round(_satiety))
                    };
                    ShowSpeech(lines[_rng.Next(lines.Length)], 3.4);
                }
            }
        }

        private void DoSpinJump()
        {
            WakeIfSleeping();
            StopPatrol();
            _pet.TriggerSpinJump();
            int oldLv = GetAffectionLevel();
            ChangeAffection(2, false, true);
            if (GetAffectionLevel() == oldLv)
            {
                string[] lines = new string[]
                {
                    "嘿咻！哈基米华丽 360° 转圈圈~ (♥+2)",
                    "芜湖！反重力起飞成功喵！！ (♥+2)",
                    "哒哒！满分落地~ (♥+2)"
                };
                ShowSpeech(lines[_rng.Next(lines.Length)], 3.0);
            }
        }

        private void TriggerHiss(string msg, double seconds)
        {
            StopPatrol();
            _manualMood = PetMood.Hissing;
            _manualOverrideUntilUtc = DateTime.UtcNow.AddSeconds(seconds);
            _pet.TriggerHissBurst();
            ShowSpeech(msg, seconds);
        }

        private void FocusAntigravityWindow()
        {
            try
            {
                Process[] procs = Process.GetProcessesByName("Antigravity");
                for (int i = 0; i < procs.Length; i++)
                {
                    IntPtr h = procs[i].MainWindowHandle;
                    if (h != IntPtr.Zero)
                    {
                        ShowWindow(h, 9); // SW_RESTORE
                        SetForegroundWindow(h);
                        ShowSpeech("已帮主人切回 Antigravity 窗口喵~", 2.5);
                        break;
                    }
                }
                for (int i = 0; i < procs.Length; i++) procs[i].Dispose();
            }
            catch { }
        }

        private void StartPatrolWalkNow()
        {
            if (_isAirborne) return;
            Rect wa = SystemParameters.WorkArea;
            double minX = wa.Left + 20;
            double maxX = Math.Max(minX + 40, wa.Right - Width - 20);
            double span = 180 + _rng.Next(0, 260);
            bool goLeft = (Left > (minX + maxX) * 0.5) ? (_rng.Next(100) < 75) : (_rng.Next(100) < 25);
            double target = goLeft ? (Left - span) : (Left + span);
            _patrolTargetX = Math.Max(minX, Math.Min(maxX, target));
            if (Math.Abs(_patrolTargetX - Left) < 40) return;

            _isPatrolling = true;
            _pet.SetWalking(true, _patrolTargetX - Left);
        }

        private void StopPatrol()
        {
            if (_isPatrolling)
            {
                _isPatrolling = false;
                _pet.SetWalking(false, 1);
            }
            _patrolIdleClock = 0;
        }

        private void OnPetMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount >= 2)
            {
                _mouseDownPending = false;
                if (!_inPeekSession) DoSpinJump();
                else _pet.TriggerPeekSpotted();
                e.Handled = true;
                return;
            }

            // Do NOT enter drag immediately! Wait for long-press so clicks/double-clicks/peeking never conflict.
            _mouseDownPending = true;
            _mouseDownUtc = DateTime.UtcNow;
            _dragStartOffset = e.GetPosition(this);
            _mouseDownPetPt = e.GetPosition(_pet);
            _velX = 0;
            _velY = 0;
            _shakeEnergy = 0;
            _pet.CaptureMouse();
            e.Handled = true;
        }

        private void BeginLongPressDrag()
        {
            _mouseDownPending = false;
            StopPatrol();
            bool pulledFromPeek = (_inPeekSession || _pet.IsPeeking);
            if (pulledFromPeek)
            {
                _peekDismissedThisTurn = true;
                _currentTurnMode = WorkAccompanyMode.StayAndWork;
                _peekSuppressedUntilUtc = DateTime.UtcNow.AddSeconds(35.0);
                ExitPeekImmediate();
            }
            _isAirborne = false;
            _isDragging = true;
            _lastScreenX = Left;
            _lastScreenY = Top;
            _pet.SetDragging(true, 0);
            ShowSpeech(pulledFromPeek ? "好嘛好嘛，那本喵乖乖待在这儿陪你~" : "诶？被长按拎起来啦喵！", 2.4);
        }

        private bool TryGetCursorDip(out double dipX, out double dipY)
        {
            dipX = 0; dipY = 0;
            POINT pt;
            if (!GetCursorPos(out pt)) return false;
            double sx = 1.0, sy = 1.0;
            PresentationSource src = PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
            {
                Matrix m = src.CompositionTarget.TransformFromDevice;
                sx = m.M11; sy = m.M22;
            }
            dipX = pt.X * sx;
            dipY = pt.Y * sy;
            return true;
        }

        private void OnPetMouseMove(object sender, MouseEventArgs e)
        {
            if (_isDragging)
            {
                double cx, cy;
                if (TryGetCursorDip(out cx, out cy))
                {
                    double newLeft = cx - _dragStartOffset.X;
                    double newTop = cy - _dragStartOffset.Y;
                    double dx = newLeft - _lastScreenX;
                    double dy = newTop - _lastScreenY;
                    _velX = _velX * 0.55 + dx * 26.0;
                    _velY = _velY * 0.55 + dy * 26.0;
                    _lastScreenX = newLeft;
                    _lastScreenY = newTop;
                    Left = newLeft;
                    Top = newTop;
                    _pet.SetDragging(true, dx);

                    _shakeEnergy = _shakeEnergy * 0.92 + Math.Abs(dx);
                    if (Math.Abs(dx) > 6.5)
                    {
                        ShowSpeech(_shakeEnergy > 145 ? "哇啊要转晕了啦！！轻点晃喵！！" : "放本喵下来啦喵！！", 2.0);
                    }
                }
                return;
            }

            if (_mouseDownPending)
            {
                // Still waiting for long-press threshold; ignore small click jitters
                return;
            }

            // Gentle stroke over head wakes sleeping cat or rubs her head!
            System.Windows.Point local = e.GetPosition(_pet);
            if (!_inPeekSession && local.Y >= 15 && local.Y <= 105 && local.X >= 45 && local.X <= 195)
            {
                if (_lastHoverX >= 0)
                {
                    _rubAccum += Math.Abs(local.X - _lastHoverX);
                    if (_rubAccum > 130 && (DateTime.UtcNow - _lastRubTriggerUtc).TotalSeconds > 1.8)
                    {
                        _rubAccum = 0;
                        _lastRubTriggerUtc = DateTime.UtcNow;
                        DoHeadPat(true);
                    }
                }
                _lastHoverX = local.X;
            }
            else
            {
                _lastHoverX = -1;
                _rubAccum = 0;
            }
        }

        private void OnPetMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_pet.IsMouseCaptured) _pet.ReleaseMouseCapture();

            if (_mouseDownPending && !_isDragging)
            {
                _mouseDownPending = false;
                HandleZoneClick(_mouseDownPetPt);
                return;
            }

            if (!_isDragging) return;
            _isDragging = false;
            _pet.SetDragging(false, 0);

            Rect wa = SystemParameters.WorkArea;
            double maxGroundY = GetGroundTop(wa);

            // Settle gently within a small range below release point (NOT all the way to screen bottom!)
            double speed = Math.Sqrt(_velX * _velX + _velY * _velY);
            double dropRange = (speed > 240.0) ? Math.Min(90.0, 32.0 + speed * 0.055) : 22.0;
            _landingTargetY = Math.Max(wa.Top, Math.Min(maxGroundY, Top + dropRange));

            _isAirborne = true;
            _velX = Math.Max(-950, Math.Min(950, _velX * 0.72));
            _velY = Math.Max(-450, Math.Min(450, _velY * 0.45));
            _pet.SetAirborne(true, _velX);

            if (_shakeEnergy > 155)
            {
                _pet.TriggerDizzy();
                int oldLv = GetAffectionLevel();
                ChangeAffection(-4, false, true);
                if (GetAffectionLevel() == oldLv)
                {
                    ShowSpeech("晕乎乎…坏主人别这么甩本喵啦… (💔-4)", 3.2);
                }
            }
            _shakeEnergy = 0;
        }

        private void HandleZoneClick(System.Windows.Point localPt)
        {
            int lv = GetAffectionLevel();

            if (_inPeekSession && _pet.IsPeeking)
            {
                if (_latestSnapshot.Mood == PetMood.Happy)
                {
                    FocusAntigravityWindow();
                    _pet.TriggerSpinJump();
                    return;
                }
                if (lv >= 3)
                {
                    _pet.TriggerShyPoke();
                    ChangeAffection(1, false, true);
                    ShowSpeech("被主人抓住偷看啦~ 那本喵就光明正大陪着你！(♥+1)", 3.2);
                }
                else
                {
                    _pet.TriggerPeekSpotted();
                    string[] peekLines = new string[]
                    {
                        "哇被发现啦！>///< 本喵只是在偷偷监工！",
                        "嘘…别戳啦，马上就好喵~",
                        "偷偷探头看主人有没有摸鱼喵~"
                    };
                    ShowSpeech(peekLines[_rng.Next(peekLines.Length)], 3.0);
                }
                return;
            }

            // Clicking happy cat right after task completion jumps straight to Antigravity!
            if (_latestSnapshot.Mood == PetMood.Happy)
            {
                FocusAntigravityWindow();
                _pet.TriggerSpinJump();
                return;
            }

            if (WakeIfSleeping()) return;

            DateTime now = DateTime.UtcNow;
            if ((now - _lastClickUtc).TotalSeconds < 1.15) _rapidClickCount++;
            else _rapidClickCount = 1;
            _lastClickUtc = now;

            int hissLimit = (lv == 1) ? 3 : 5;
            if (_rapidClickCount >= hissLimit)
            {
                _rapidClickCount = 0;
                if (lv >= 4)
                {
                    _pet.TriggerShyPoke();
                    ShowSpeech("好啦好啦别戳了，本喵举白旗投降~", 3.2);
                }
                else
                {
                    int penalty = (lv == 1) ? -5 : -4;
                    int oldLv = lv;
                    ChangeAffection(penalty, false, true);
                    string hissMsg = (lv == 1)
                        ? "哈——！跟你不熟别乱戳！！ (💔-5)"
                        : "哈——！戳太快了超雄警告！！ (💔-4)";
                    TriggerHiss(GetAffectionLevel() == oldLv ? hissMsg : "哈——！", 3.8);
                }
                return;
            }

            // Pose-aware hit zones (sitting/lying poses sit lower in the 240x240 frame)
            string pose = _pet.CurrentPoseCategory;
            double headBottom = (pose == "lying") ? 135 : (pose == "sitting" ? 112 : 98);
            double bodyBottom = (pose == "lying") ? 195 : (pose == "sitting" ? 182 : 168);

            if (localPt.Y < headBottom)
            {
                DoHeadPat(false);
            }
            else if (localPt.Y < bodyBottom)
            {
                _pet.TriggerShyPoke();
                ChangeAffection(1, false, true);
                string[] lines = new string[]
                {
                    "唔姆…别戳脸蛋啦，本喵会害羞的喵… (♥+1)",
                    "脸都红成苹果啦 >///< (♥+1)",
                    "泡泡袖软乎乎的，只给摸一下哦~ (♥+1)"
                };
                ShowSpeech(lines[_rng.Next(lines.Length)], 3.0);
            }
            else
            {
                if (lv >= 3)
                {
                    _pet.TriggerShyPoke();
                    ChangeAffection(1, false, true);
                    ShowSpeech("讨厌啦~ 尾巴只准主人碰一下下哦 (♥+1)", 3.0);
                }
                else
                {
                    _pet.TriggerTailStartle();
                    int oldLv = lv;
                    ChangeAffection(-2, false, true);
                    if (GetAffectionLevel() == oldLv)
                    {
                        string[] lines = new string[]
                        {
                            "哇呀！！不许偷袭本喵尾巴喵！！ (💔-2)",
                            "喵呜！尾巴毛都吓得炸起来啦！！ (💔-2)"
                        };
                        ShowSpeech(lines[_rng.Next(lines.Length)], 3.0);
                    }
                }
            }
        }

        private void OnPetMouseWheel(object sender, MouseWheelEventArgs e)
        {
            DoFeedSnack();
            e.Handled = true;
        }

        private void OnPetMouseEnter(object sender, MouseEventArgs e)
        {
            _lastHoverX = -1;
            _rubAccum = 0;
            if (_settings.ShowBubble && !string.IsNullOrEmpty(_latestSnapshot.StatusMessage) && DateTime.UtcNow > _bubbleHideUtc)
            {
                ShowSpeech(_latestSnapshot.StatusMessage, 2.8);
            }
        }

        private void OnPetMouseLeave(object sender, MouseEventArgs e)
        {
            _lastHoverX = -1;
            _rubAccum = 0;
        }

        private void OnSnapshotUpdated(SyncSnapshot snap)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                bool agyAlive = snap.AntigravityRunning || snap.LanguageServerRunning;
                if (agyAlive)
                {
                    _hasSeenAntigravityAlive = true;
                    _agyOfflineSinceUtc = DateTime.MinValue;
                }
                else if (_settings.ExitWithAntigravity && _hasSeenAntigravityAlive)
                {
                    if (_agyOfflineSinceUtc == DateTime.MinValue)
                    {
                        _agyOfflineSinceUtc = DateTime.UtcNow;
                        ShowSpeech("Antigravity 关闭啦，本喵也一起收工拜拜~", 2.5);
                    }
                    else if ((DateTime.UtcNow - _agyOfflineSinceUtc).TotalSeconds >= 2.2)
                    {
                        Close();
                        return;
                    }
                }

                PetMood prevMood = _latestSnapshot.Mood;
                _latestSnapshot = snap;

                if (snap.Mood != PetMood.Idle) StopPatrol();

                DateTime now = DateTime.UtcNow;
                if (now > _manualOverrideUntilUtc)
                {
                    // Completion event with task title + affection bonus!
                    if (snap.CompletionSerial != _lastCompletionSerial)
                    {
                        _lastCompletionSerial = snap.CompletionSerial;
                        int oldLv = GetAffectionLevel();
                        ChangeAffection(1, false, true);
                        if (GetAffectionLevel() == oldLv)
                        {
                            string suffix = (oldLv >= 3) ? "辛苦啦主人~ 点本喵查看 (♥+1)" : "点本喵查看~ (♥+1)";
                            string doneMsg = string.IsNullOrEmpty(snap.TaskTitle)
                                ? ("搞定啦！" + suffix)
                                : string.Format("「{0}」搞定啦！{1}", snap.TaskTitle, suffix);
                            ShowSpeech(doneMsg, 6.5);
                        }
                    }
                    else if (snap.ErrorSerial != _lastErrorSerial)
                    {
                        _lastErrorSerial = snap.ErrorSerial;
                        ShowSpeech(snap.StatusMessage, 5.0);
                    }
                    else if (snap.Mood != prevMood)
                    {
                        // Throttle routine tool-switching chatter (min 8s gap) so she isn't spammy!
                        bool isWorkSwitch = (snap.Mood == PetMood.Thinking || snap.Mood == PetMood.Coding || snap.Mood == PetMood.RunningCommand || snap.Mood == PetMood.Searching);
                        if (!isWorkSwitch || (now - _lastAutoToolSpeechUtc).TotalSeconds >= 8.0)
                        {
                            if (isWorkSwitch) _lastAutoToolSpeechUtc = now;
                            ShowSpeech(snap.StatusMessage, 3.8);
                        }
                    }
                }

                UpdateStatusBadge(snap);
                if (_miSyncInfo != null)
                {
                    _miSyncInfo.Header = string.Format(
                        "同步: {0} | 进程:{1} | 状态:{2}",
                        snap.SyncSource,
                        snap.AntigravityRunning ? "在线" : "离线",
                        snap.RunState);
                }
            }));
        }

        private void OnAnimationTick(object sender, EventArgs e)
        {
            DateTime now = DateTime.UtcNow;
            double dt = (now - _lastTickUtc).TotalSeconds;
            if (dt > 0.1) dt = 0.016;
            _lastTickUtc = now;

            // Slow 1.2s checks: satiety digestion, fullscreen game auto-hide, sitting reminder
            _slowCheckClock += dt;
            if (_slowCheckClock >= 1.2)
            {
                _slowCheckClock = 0;
                if (_satiety > 0)
                {
                    _satiety = Math.Max(0, _satiety - 0.65); // digests ~32% per minute
                    UpdateAffectionMenuText();
                }
                CheckFullscreenGame();
                if (now >= _nextStretchReminderUtc && Visibility == Visibility.Visible && !_isDragging)
                {
                    _nextStretchReminderUtc = now.AddMinutes(50);
                    _pet.TriggerStretchWake();
                    ShowSpeech("陪主人忙好久啦~ 起来伸个懒腰喝口水吧喵！", 5.5);
                }
            }

            if (Visibility != Visibility.Visible) return;

            // Check long-press threshold for dragging (260ms normal, 340ms when peeking so clicks never detach her!)
            if (_mouseDownPending && !_isDragging)
            {
                if (Mouse.LeftButton == MouseButtonState.Released)
                {
                    _mouseDownPending = false;
                }
                else
                {
                    double holdMs = (now - _mouseDownUtc).TotalMilliseconds;
                    double thresholdMs = _inPeekSession ? 340.0 : 260.0;
                    if (holdMs >= thresholdMs)
                    {
                        BeginLongPressDrag();
                    }
                }
            }

            Rect wa = SystemParameters.WorkArea;
            double groundTop = GetGroundTop(wa);

            // Gentle bounded drop physics: settles near the release position instead of plunging to screen bottom
            if (_isAirborne && !_isDragging)
            {
                _velY += 1650.0 * dt;
                _velX *= Math.Pow(0.18, dt);
                Left += _velX * dt;
                Top += _velY * dt;

                double minX = wa.Left;
                double maxX = wa.Right - Width;
                if (Left < minX) { Left = minX; _velX = Math.Abs(_velX) * 0.5; }
                else if (Left > maxX) { Left = maxX; _velX = -Math.Abs(_velX) * 0.5; }
                if (Top < wa.Top) { Top = wa.Top; _velY = Math.Abs(_velY) * 0.35; }

                double floorY = Math.Min(groundTop, _landingTargetY);
                _pet.SetAirborne(true, _velX);

                if (Top >= floorY)
                {
                    Top = floorY;
                    if (Math.Abs(_velY) > 220.0)
                    {
                        _velY = -Math.Abs(_velY) * 0.28;
                        _velX *= 0.55;
                    }
                    else
                    {
                        _velX = 0;
                        _velY = 0;
                        _isAirborne = false;
                        _pet.SetAirborne(false, 0);
                        SaveCurrentPosition();
                    }
                }
            }

            PetMood effectiveMood = (now < _manualOverrideUntilUtc) ? _manualMood : _latestSnapshot.Mood;
            if (effectiveMood == PetMood.Sleepy && now < _wokeFromSleepUntilUtc)
            {
                effectiveMood = PetMood.Idle;
            }

            // Peek sneakily from behind Antigravity window border while working!
            UpdateAgyBorderPeek(now, effectiveMood, wa);

            // Tease / chase-cursor mode OR autonomous patrol walk (paused while peeking)
            double curDipX, curDipY;
            bool gotCursor = TryGetCursorDip(out curDipX, out curDipY);

            if (!_isDragging && !_isAirborne && !_inPeekSession && !_returningFromPeek && _chaseMouseMode && gotCursor && effectiveMood != PetMood.Offline)
            {
                StopPatrol();
                double targetX = Math.Max(wa.Left + 10, Math.Min(wa.Right - Width - 10, curDipX - Width * 0.5));
                double diff = targetX - Left;
                if (Math.Abs(diff) > 36)
                {
                    double step = 175.0 * _pet.WalkStrideSpeedFactor * dt;
                    Left += (diff > 0 ? Math.Min(step, diff) : Math.Max(-step, diff));
                    _pet.SetWalking(true, diff);
                }
                else
                {
                    _pet.SetWalking(false, 1);
                }
            }
            else if (!_isDragging && !_isAirborne && !_inPeekSession && !_returningFromPeek && _settings.AllowPatrol && effectiveMood == PetMood.Idle && !_pet.IsPerformingAction)
            {
                if (_isPatrolling)
                {
                    double diff = _patrolTargetX - Left;
                    double step = 88.0 * _pet.WalkStrideSpeedFactor * dt;
                    if (Math.Abs(diff) <= step)
                    {
                        Left = _patrolTargetX;
                        StopPatrol();
                        SaveCurrentPosition();
                        _nextPatrolSeconds = 18.0 + _rng.NextDouble() * 20.0;
                        if (_rng.Next(2) == 0) _pet.TriggerCuriousLook();
                    }
                    else
                    {
                        Left += (diff > 0 ? step : -step);
                        _pet.SetWalking(true, diff);
                    }
                }
                else
                {
                    _patrolIdleClock += dt;
                    if (_patrolIdleClock >= _nextPatrolSeconds)
                    {
                        _patrolIdleClock = 0;
                        _nextPatrolSeconds = 20.0 + _rng.NextDouble() * 22.0;
                        StartPatrolWalkNow();
                    }
                }
            }
            else if (_isPatrolling)
            {
                StopPatrol();
            }

            // Subtle non-mirrored lean toward mouse cursor when idle
            if (!_isDragging && !_isAirborne && !_isPatrolling && !_chaseMouseMode && gotCursor && effectiveMood == PetMood.Idle)
            {
                double cx = Left + Width * 0.5;
                _pet.SetLeanDirection((curDipX - cx) / 360.0);
            }

            _pet.SetMood(effectiveMood);
            _pet.Tick(dt);

            if (_settings.ShowBubble && _bubbleBorder.Visibility == Visibility.Visible && now > _bubbleHideUtc)
            {
                double fade = _bubbleBorder.Opacity - dt * 1.8;
                if (fade <= 0)
                {
                    _bubbleBorder.Opacity = 0;
                    _bubbleBorder.Visibility = Visibility.Collapsed;
                }
                else
                {
                    _bubbleBorder.Opacity = fade;
                }
            }
        }

        private void UpdateAgyBorderPeek(DateTime now, PetMood mood, Rect wa)
        {
            if (_isDragging || _isAirborne || _chaseMouseMode) return;

            bool isWorkingMood = (mood == PetMood.Thinking || mood == PetMood.Coding || mood == PetMood.RunningCommand || mood == PetMood.Searching || mood == PetMood.Worried);
            bool demoActive = now < _demoPeekUntilUtc;

            // Detect new working turn -> randomly roll accompany behavior based on affection level!
            if (isWorkingMood && !_wasWorkingTurn)
            {
                _wasWorkingTurn = true;
                _peekDismissedThisTurn = false;
                _midTurnPeekChecked = false;
                _workTurnStartUtc = now;

                if (_settings.PeekOnWork && now >= _peekSuppressedUntilUtc)
                {
                    int lv = GetAffectionLevel();
                    int peekChance = (lv == 1) ? 20 : ((lv == 2) ? 40 : ((lv == 3) ? 50 : 55));
                    int roll = _rng.Next(100);
                    if (roll < peekChance)
                    {
                        _currentTurnMode = WorkAccompanyMode.PeekBorder;
                        _peekAnchorRatio = 0.24 + _rng.NextDouble() * 0.54;
                        _peekEdgeRoll = _rng.Next(100);
                    }
                    else if (roll < peekChance + 15)
                    {
                        _currentTurnMode = WorkAccompanyMode.WanderBriefly;
                        StartPatrolWalkNow();
                        _currentTurnMode = WorkAccompanyMode.StayAndWork;
                    }
                    else
                    {
                        _currentTurnMode = WorkAccompanyMode.StayAndWork;
                    }
                }
                else
                {
                    _currentTurnMode = WorkAccompanyMode.StayAndWork;
                }
            }
            else if (!isWorkingMood && mood != PetMood.Happy)
            {
                _wasWorkingTurn = false;
                _peekDismissedThisTurn = false;
                _currentTurnMode = WorkAccompanyMode.StayAndWork;
            }

            // Long-task surprise: if staying put > 18s on a long task, 30% chance to sneak a mid-turn peek
            if (isWorkingMood && _currentTurnMode == WorkAccompanyMode.StayAndWork && !_midTurnPeekChecked &&
                !_peekDismissedThisTurn && _settings.PeekOnWork && now >= _peekSuppressedUntilUtc &&
                (now - _workTurnStartUtc).TotalSeconds >= 18.0)
            {
                _midTurnPeekChecked = true;
                if (_rng.Next(100) < 30)
                {
                    _currentTurnMode = WorkAccompanyMode.PeekBorder;
                    _peekAnchorRatio = 0.24 + _rng.NextDouble() * 0.54;
                    _peekEdgeRoll = _rng.Next(100);
                }
            }

            bool keepForCelebrate = (_inPeekSession && mood == PetMood.Happy);
            bool autoPeekAllowed = _settings.PeekOnWork && !_peekDismissedThisTurn && now >= _peekSuppressedUntilUtc &&
                                   ((isWorkingMood && _currentTurnMode == WorkAccompanyMode.PeekBorder) || keepForCelebrate);
            bool wantPeek = demoActive || autoPeekAllowed;

            if (wantPeek)
            {
                if ((now - _agyRectSampleUtc).TotalMilliseconds >= 90)
                {
                    _agyRectSampleUtc = now;
                    Rect r;
                    _hasAgyRect = TryGetAntigravityWindowRect(out r);
                    if (_hasAgyRect) _cachedAgyRect = r;
                }

                if (!_hasAgyRect && !demoActive)
                {
                    if (_inPeekSession) BeginExitPeek();
                    return;
                }

                if (!_inPeekSession)
                {
                    StopPatrol();
                    _prePeekLeft = Left;
                    _prePeekTop = Top;
                    _inPeekSession = true;
                    _returningFromPeek = false;
                    _badgeBorder.Visibility = Visibility.Collapsed;
                }

                double scale = _settings.Scale;
                PeekEdge edge;
                double targetLeft;
                double targetTop;

                if (_hasAgyRect)
                {
                    Rect agy = _cachedAgyRect;
                    bool canTop = (agy.Top - wa.Top >= 68 * scale);
                    bool canRight = (wa.Right - agy.Right >= 75 * scale);
                    bool canLeft = (agy.Left - wa.Left >= 75 * scale);

                    // Pick available edge with mild randomness so it doesn't always stick to the exact same spot
                    if (canTop && (!canRight && !canLeft || _peekEdgeRoll < 65))
                    {
                        edge = PeekEdge.Top;
                        double anchorX = agy.Left + agy.Width * _peekAnchorRatio - 140 * scale;
                        targetLeft = Math.Max(wa.Left, Math.Min(wa.Right - Width, anchorX));
                        targetTop = agy.Top - 224.0 * scale;
                    }
                    else if (canRight && (!canLeft || _peekEdgeRoll < 85))
                    {
                        edge = PeekEdge.Right;
                        targetLeft = agy.Right - 82.0 * scale;
                        double ratioY = 0.18 + (_peekAnchorRatio - 0.24) * 0.7;
                        targetTop = Math.Max(wa.Top, Math.Min(wa.Bottom - Height, agy.Top + agy.Height * ratioY));
                    }
                    else if (canLeft)
                    {
                        edge = PeekEdge.Left;
                        targetLeft = agy.Left - 198.0 * scale;
                        double ratioY = 0.18 + (_peekAnchorRatio - 0.24) * 0.7;
                        targetTop = Math.Max(wa.Top, Math.Min(wa.Bottom - Height, agy.Top + agy.Height * ratioY));
                    }
                    else
                    {
                        // AGY is maximized: sneakily peek inward from the right edge of the screen!
                        edge = PeekEdge.Left;
                        targetLeft = wa.Right - 198.0 * scale;
                        double ratioY = 0.22 + (_peekAnchorRatio - 0.24) * 0.75;
                        targetTop = Math.Max(wa.Top + 40, Math.Min(wa.Bottom - Height - 20, wa.Top + wa.Height * ratioY));
                    }
                }
                else
                {
                    edge = PeekEdge.Left;
                    targetLeft = wa.Right - 198.0 * scale;
                    targetTop = wa.Top + wa.Height * 0.30;
                }

                Left = targetLeft;
                Top = targetTop;
                _pet.SetPeekMode(edge, true);

                double bubbleY = (Top < wa.Top) ? Math.Min(90.0, (wa.Top - Top) / scale + 6.0) : 6.0;
                Canvas.SetTop(_bubbleBorder, bubbleY);

                // Lv.1/Lv.2 duck shyly when cursor approaches; Lv.3/Lv.4 trust the user and stay peeking!
                double cxDip, cyDip;
                if (GetAffectionLevel() <= 2 && !_mouseDownPending && TryGetCursorDip(out cxDip, out cyDip))
                {
                    double headX = Left + 140.0 * scale;
                    double headY = Top + 140.0 * scale;
                    double distToHead = Math.Sqrt(Math.Pow(cxDip - headX, 2) + Math.Pow(cyDip - headY, 2));
                    _pet.SetPeekCursorNear(distToHead < 115.0 * scale);
                }
                else
                {
                    _pet.SetPeekCursorNear(false);
                }
            }
            else if (_inPeekSession)
            {
                BeginExitPeek();
            }
            else if (_returningFromPeek && !_pet.IsPeeking)
            {
                _returningFromPeek = false;
                _badgeBorder.Visibility = Visibility.Visible;
                Canvas.SetTop(_bubbleBorder, 6.0);
                double restoreX = (_prePeekLeft >= 0) ? _prePeekLeft : (wa.Right - Width - 16);
                double restoreY = (_prePeekTop >= 0) ? _prePeekTop : GetGroundTop(wa);
                Left = Math.Max(wa.Left, Math.Min(wa.Right - Width, restoreX));
                Top = Math.Max(wa.Top, Math.Min(GetGroundTop(wa), restoreY));
            }
        }

        private void BeginExitPeek()
        {
            _inPeekSession = false;
            _returningFromPeek = true;
            _pet.SetPeekMode(_pet.ActivePeekEdge, false);
        }

        private void ExitPeekImmediate()
        {
            _demoPeekUntilUtc = DateTime.MinValue;
            _inPeekSession = false;
            _returningFromPeek = false;
            _pet.SetPeekMode(PeekEdge.None, false);
            _badgeBorder.Visibility = Visibility.Visible;
            Canvas.SetTop(_bubbleBorder, 6.0);
        }

        private bool TryGetAntigravityWindowRect(out Rect dipRect)
        {
            dipRect = Rect.Empty;
            try
            {
                Process[] procs = Process.GetProcessesByName("Antigravity");
                System.Collections.Generic.HashSet<uint> agyPids = new System.Collections.Generic.HashSet<uint>();
                for (int i = 0; i < procs.Length; i++)
                {
                    agyPids.Add((uint)procs[i].Id);
                    procs[i].Dispose();
                }
                if (agyPids.Count == 0) return false;

                IntPtr fgHwnd = GetForegroundWindow();
                IntPtr bestHwnd = IntPtr.Zero;
                RECT bestRect = new RECT();
                long bestScore = -1;

                EnumWindows(delegate(IntPtr h, IntPtr l)
                {
                    if (!IsWindowVisible(h) || IsIconic(h)) return true;
                    uint pid;
                    GetWindowThreadProcessId(h, out pid);
                    if (!agyPids.Contains(pid)) return true;

                    RECT r;
                    int hr = DwmGetWindowAttribute(h, 9, out r, Marshal.SizeOf(typeof(RECT)));
                    if (hr != 0 && !GetWindowRect(h, out r)) return true;
                    long w = r.Right - r.Left;
                    long ht = r.Bottom - r.Top;
                    if (w < 300 || ht < 200) return true;

                    long score = w * ht + (h == fgHwnd ? 100000000L : 0L);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestHwnd = h;
                        bestRect = r;
                    }
                    return true;
                }, IntPtr.Zero);

                if (bestHwnd == IntPtr.Zero) return false;

                double scaleX = 1.0, scaleY = 1.0;
                PresentationSource src = PresentationSource.FromVisual(this);
                if (src != null && src.CompositionTarget != null)
                {
                    Matrix m = src.CompositionTarget.TransformFromDevice;
                    scaleX = m.M11;
                    scaleY = m.M22;
                }
                dipRect = new Rect(
                    bestRect.Left * scaleX,
                    bestRect.Top * scaleY,
                    (bestRect.Right - bestRect.Left) * scaleX,
                    (bestRect.Bottom - bestRect.Top) * scaleY);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void CheckFullscreenGame()
        {
            if (!_settings.PauseOnFullscreen)
            {
                if (_hiddenForFullscreen)
                {
                    _hiddenForFullscreen = false;
                    Show();
                }
                return;
            }

            bool fsApp = IsOtherFullscreenAppActive();
            if (fsApp && !_hiddenForFullscreen && Visibility == Visibility.Visible)
            {
                _hiddenForFullscreen = true;
                Hide();
            }
            else if (!fsApp && _hiddenForFullscreen)
            {
                _hiddenForFullscreen = false;
                bool agyAlive = _latestSnapshot.AntigravityRunning || _latestSnapshot.LanguageServerRunning;
                if (!_settings.HideWhenOffline || agyAlive)
                {
                    Show();
                }
            }
        }

        private bool IsOtherFullscreenAppActive()
        {
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;

                StringBuilder cls = new StringBuilder(64);
                GetClassName(fg, cls, 64);
                string cn = cls.ToString();
                if (cn == "Progman" || cn == "WorkerW" || cn == "Shell_TrayWnd") return false;

                uint pid;
                GetWindowThreadProcessId(fg, out pid);
                if (pid == (uint)Process.GetCurrentProcess().Id) return false;

                RECT r;
                if (!GetWindowRect(fg, out r)) return false;

                Forms.Screen scr = Forms.Screen.FromHandle(fg);
                System.Drawing.Rectangle b = scr.Bounds;
                bool coversScreen = (r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom);
                if (!coversScreen) return false;

                using (Process p = Process.GetProcessById((int)pid))
                {
                    string pn = p.ProcessName ?? "";
                    if (pn.IndexOf("Antigravity", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        pn.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void UpdateStatusBadge(SyncSnapshot snap)
        {
            string label;
            Color color;
            switch (snap.Mood)
            {
                case PetMood.Coding:
                    label = "● 敲代码中";
                    color = Color.FromRgb(125, 205, 255);
                    break;
                case PetMood.RunningCommand:
                    label = "● 跑命令中";
                    color = Color.FromRgb(108, 240, 200);
                    break;
                case PetMood.Searching:
                    label = "● 查资料中";
                    color = Color.FromRgb(155, 215, 255);
                    break;
                case PetMood.Thinking:
                    label = "● 思考中";
                    color = Color.FromRgb(208, 165, 255);
                    break;
                case PetMood.Worried:
                    label = "● 排查小报错";
                    color = Color.FromRgb(255, 206, 120);
                    break;
                case PetMood.Hissing:
                    label = "● 哈气警告";
                    color = Color.FromRgb(255, 118, 138);
                    break;
                case PetMood.Happy:
                    label = "● 已完成(点我查看)";
                    color = Color.FromRgb(255, 165, 210);
                    break;
                case PetMood.Sleepy:
                    label = "● 打盹中";
                    color = Color.FromRgb(175, 185, 235);
                    break;
                case PetMood.Offline:
                    label = "○ 已离线";
                    color = Color.FromRgb(150, 155, 180);
                    break;
                default:
                    label = "● 在线待机";
                    color = Color.FromRgb(155, 232, 185);
                    break;
            }
            _statusBadge.Text = label;
            _statusBadge.Foreground = new SolidColorBrush(color);
        }

        private void ShowSpeech(string text, double durationSeconds)
        {
            if (!_settings.ShowBubble || string.IsNullOrEmpty(text)) return;
            _bubbleText.Text = text;
            _bubbleBorder.Visibility = Visibility.Visible;
            _bubbleBorder.Opacity = 1.0;
            _bubbleHideUtc = DateTime.UtcNow.AddSeconds(durationSeconds);
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            SaveCurrentPosition();
            if (_animTimer != null) _animTimer.Stop();
            if (_syncEngine != null) _syncEngine.Dispose();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
        }
    }
}

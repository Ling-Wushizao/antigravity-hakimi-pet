using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace HakimiPet
{
    public enum ActionOverlay
    {
        None,
        Petting,
        ShyPoke,
        Startled,
        EatingSnack,
        FullRefuse,
        SpinJump,
        StretchWake,
        Dizzy,
        Walking,
        CuriousLook
    }

    public enum PeekEdge
    {
        None,
        Top,
        Right,
        Left
    }

    public enum ParticleKind
    {
        Heart,
        Sparkle,
        FishCookie,
        AngerVein,
        DizzyStar,
        MusicNote,
        SleepZ,
        CodeGlyph,
        TerminalGlyph,
        Exclaim,
        FootDust
    }

    public class HakimiSpriteControl : Canvas
    {
        private readonly Dictionary<string, BitmapImage> _sprites = new Dictionary<string, BitmapImage>();
        private readonly Canvas _spriteRig;
        private readonly System.Windows.Controls.Image _prevImage;
        private readonly System.Windows.Controls.Image _mainImage;
        private readonly TranslateTransform _moveTransform;
        private readonly RotateTransform _rotateTransform;
        private readonly SkewTransform _skewTransform;
        private readonly ScaleTransform _scaleTransform;
        private readonly Ellipse _groundShadow;
        private readonly ScaleTransform _shadowScale;
        private readonly Canvas _fxLayer;
        private readonly List<ParticleItem> _particles = new List<ParticleItem>();
        private readonly Random _rng = new Random();

        private PetMood _mood = PetMood.Idle;
        private ActionOverlay _action = ActionOverlay.None;
        private double _actionTimer;
        private double _actionDuration;
        private string _currentKey = "";
        private double _crossfade = 1.0; // 0..1 transition progress

        // Blink state (only on "idle" sprite)
        private double _time;
        private double _nextBlinkTime = 3.2;
        private double _blinkRemain;

        // Motion & physics visuals
        private bool _isDragging;
        private bool _isAirborne;
        private double _dragSway;
        private double _dragTargetSway;
        private double _leanTarget; // subtle lean in movement/cursor direction (NO mirror flip!)
        private double _leanCurrent;
        private double _squashPulse;
        private double _hopVelocityY;
        private double _hopOffsetY;
        private double _spinAngle;
        private double _walkPhase;
        private double _walkDir = 1.0; // +1 right, -1 left
        private int _lastWalkStepIndex = -1;
        private double _skewCurrent;
        // Peeking from behind AGY window border (sneaky multi-stage choreography!)
        private PeekEdge _peekEdge = PeekEdge.None;
        private double _peekProgress = 0.0;     // 0 = hidden behind border, 1 = full sneaky peek
        private double _peekTarget = 0.0;
        private double _peekElapsed = 0.0;      // tracks ear-first -> eyes-out -> look-around stages
        private double _peekShyDip = 0.0;       // briefly dips back when clicked/spotted
        private double _peekCursorHide = 0.0;   // smoothly ducks down when cursor approaches!
        private bool _cursorNearPeek = false;
        private double _peekLookAngle = 0.0;
        private double _peekLookTarget = 0.0;
        private double _nextPeekGlanceTime = 2.0;
        private readonly TranslateTransform _peekShiftTransform;

        private double _fxTimer;
        private double _nextIdleQuirkTime = 11.0;

        /// <summary>
        /// 当前步态推进系数 (0.25..1.75)，用于让主窗口按真实迈步节奏前冲/落地，告别匀速滑冰感。
        /// </summary>
        public double WalkStrideSpeedFactor
        {
            get
            {
                if (_action != ActionOverlay.Walking) return 1.0;
                double s = Math.Abs(Math.Sin(_walkPhase * Math.PI));
                return 0.35 + 1.35 * s;
            }
        }

        private class ParticleItem
        {
            public UIElement Visual;
            public double X;
            public double Y;
            public double Vx;
            public double Vy;
            public double Gravity;
            public double Life;
            public double MaxLife;
        }

        public bool IsPerformingAction
        {
            get { return _action != ActionOverlay.None && _action != ActionOverlay.Walking; }
        }

        public ActionOverlay CurrentAction
        {
            get { return _action; }
        }

        public string CurrentPoseCategory
        {
            get
            {
                if (_currentKey == "sleepy") return "lying";
                if (_currentKey == "coding" || _currentKey == "eating" || _currentKey == "full") return "sitting";
                return "standing";
            }
        }

        public HakimiSpriteControl()
        {
            Width = 240;
            Height = 240;
            Background = Brushes.Transparent;
            ClipToBounds = false;

            LoadSprites();

            _groundShadow = new Ellipse
            {
                Width = 112,
                Height = 18,
                Fill = new SolidColorBrush(Color.FromArgb(62, 42, 32, 82))
            };
            _shadowScale = new ScaleTransform(1.0, 1.0, 56, 9);
            _groundShadow.RenderTransform = _shadowScale;
            SetLeft(_groundShadow, 64);
            SetTop(_groundShadow, 214);
            Children.Add(_groundShadow);

            // Dual-image rig for silky 0.11s crossfades without per-frame shader Effect cost
            _spriteRig = new Canvas { Width = 230, Height = 230, IsHitTestVisible = true, Background = Brushes.Transparent };
            _prevImage = new System.Windows.Controls.Image { Width = 230, Height = 230, Stretch = Stretch.Uniform, Opacity = 0.0 };
            _mainImage = new System.Windows.Controls.Image { Width = 230, Height = 230, Stretch = Stretch.Uniform, Opacity = 1.0 };
            RenderOptions.SetBitmapScalingMode(_prevImage, BitmapScalingMode.HighQuality);
            RenderOptions.SetBitmapScalingMode(_mainImage, BitmapScalingMode.HighQuality);
            _spriteRig.Children.Add(_prevImage);
            _spriteRig.Children.Add(_mainImage);

            _scaleTransform = new ScaleTransform(1.0, 1.0, 115, 215);
            _skewTransform = new SkewTransform(0.0, 0.0, 115, 215);
            _rotateTransform = new RotateTransform(0.0, 115, 132);
            _moveTransform = new TranslateTransform(0.0, 0.0);
            _peekShiftTransform = new TranslateTransform(0.0, 0.0);
            TransformGroup tg = new TransformGroup();
            tg.Children.Add(_scaleTransform);
            tg.Children.Add(_skewTransform);
            tg.Children.Add(_rotateTransform);
            tg.Children.Add(_moveTransform);
            tg.Children.Add(_peekShiftTransform);
            _spriteRig.RenderTransform = tg;

            SetLeft(_spriteRig, 5);
            SetTop(_spriteRig, 4);
            Children.Add(_spriteRig);

            _fxLayer = new Canvas { IsHitTestVisible = false };
            Children.Add(_fxLayer);

            SwitchSprite("idle", true);
        }

        private void LoadSprites()
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            string[] keys = new string[]
            {
                "idle", "idle_blink", "thinking", "coding", "searching",
                "hissing", "happy", "sleepy", "dragged",
                "shy", "eating", "startled", "dizzy",
                "stretch", "walk1", "walk2", "full"
            };
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;

            for (int i = 0; i < keys.Length; i++)
            {
                string k = keys[i];
                BitmapImage bmp = TryLoadResource(asm, k + ".png");
                if (bmp == null)
                {
                    string disk = System.IO.Path.Combine(baseDir, "assets", k + ".png");
                    if (File.Exists(disk)) bmp = TryLoadDisk(disk);
                }
                if (bmp != null) _sprites[k] = bmp;
            }
        }

        private static BitmapImage TryLoadResource(Assembly asm, string resName)
        {
            try
            {
                using (Stream s = asm.GetManifestResourceStream(resName))
                {
                    if (s == null) return null;
                    MemoryStream ms = new MemoryStream();
                    s.CopyTo(ms);
                    ms.Position = 0;
                    BitmapImage bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
            catch { return null; }
        }

        private static BitmapImage TryLoadDisk(string path)
        {
            try
            {
                MemoryStream ms = new MemoryStream(File.ReadAllBytes(path));
                BitmapImage bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }

        private void SwitchSprite(string key, bool instant)
        {
            if (_currentKey == key) return;
            BitmapImage next;
            if (!_sprites.TryGetValue(key, out next))
            {
                if (!_sprites.TryGetValue("idle", out next)) return;
            }

            bool blinkSwap = (_currentKey == "idle" && key == "idle_blink") || (_currentKey == "idle_blink" && key == "idle");
            bool walkSwap = (_action == ActionOverlay.Walking) && (key == "walk1" || key == "walk2" || key == "idle");

            if (instant || blinkSwap || walkSwap || _mainImage.Source == null)
            {
                _mainImage.Source = next;
                _mainImage.Opacity = 1.0;
                _prevImage.Opacity = 0.0;
                _crossfade = 1.0;
            }
            else
            {
                _prevImage.Source = _mainImage.Source;
                _prevImage.Opacity = 1.0;
                _mainImage.Source = next;
                _mainImage.Opacity = 0.0;
                _crossfade = 0.0;
                if (!walkSwap) _squashPulse = Math.Max(_squashPulse, 0.72);
            }
            _currentKey = key;
        }

        public bool IsPeeking
        {
            get { return _peekEdge != PeekEdge.None && (_peekTarget > 0.01 || _peekProgress > 0.02); }
        }

        public PeekEdge ActivePeekEdge
        {
            get { return _peekEdge; }
        }

        public void SetPeekMode(PeekEdge edge, bool peekOut)
        {
            if (edge == PeekEdge.None || !peekOut)
            {
                _peekTarget = 0.0;
                if (edge == PeekEdge.None)
                {
                    _peekEdge = PeekEdge.None;
                    _peekProgress = 0.0;
                    _peekShiftTransform.X = 0;
                    _peekShiftTransform.Y = 0;
                    Clip = null;
                }
                return;
            }

            if (_peekEdge != edge)
            {
                _peekEdge = edge;
                _peekProgress = 0.0;
                _peekElapsed = 0.0;
                _peekLookAngle = 0.0;
                _peekLookTarget = 0.0;
                _nextPeekGlanceTime = 1.6;
            }
            _peekTarget = 1.0;
            _action = ActionOverlay.None;
        }

        public void SetPeekCursorNear(bool isNear)
        {
            _cursorNearPeek = isNear;
        }

        public void TriggerPeekSpotted()
        {
            // Cute startled/shy dip back behind the border when clicked!
            _peekShyDip = 1.0;
            EmitParticle(ParticleKind.Heart, 118, 46, (_rng.NextDouble() - 0.5) * 24, -26, 0, 1.0);
        }

        public void SetMood(PetMood mood)
        {
            if (_mood != mood)
            {
                _mood = mood;
                if (mood == PetMood.Happy)
                {
                    TriggerHop(160);
                    EmitBurst(ParticleKind.Heart, 3);
                    EmitBurst(ParticleKind.Sparkle, 2);
                }
                else if (mood == PetMood.Hissing)
                {
                    TriggerHop(135);
                    EmitBurst(ParticleKind.AngerVein, 2);
                }
                else if (mood == PetMood.Worried)
                {
                    EmitParticle(ParticleKind.Exclaim, 152, 34, 8, -26, 0, 1.05);
                }
            }
        }

        public void SetLeanDirection(double dir)
        {
            // dir in [-1..1]; subtle head/body tilt toward interest without mirroring heterochromia!
            _leanTarget = Math.Max(-1.0, Math.Min(1.0, dir)) * 3.2;
        }

        public void SetWalking(bool walking, double directionSign)
        {
            if (walking)
            {
                _walkDir = (directionSign < 0) ? -1.0 : 1.0;
                _leanTarget = _walkDir * 5.2;
                if (_action == ActionOverlay.None || _action == ActionOverlay.Walking)
                {
                    if (_action != ActionOverlay.Walking)
                    {
                        _walkPhase = 0;
                        _lastWalkStepIndex = -1;
                    }
                    _action = ActionOverlay.Walking;
                    _actionTimer = 0;
                    _actionDuration = 999.0;
                }
            }
            else if (_action == ActionOverlay.Walking)
            {
                _action = ActionOverlay.None;
                _leanTarget = 0;
                // Gentle braking squash when stopping!
                _squashPulse = Math.Max(_squashPulse, 0.9);
            }
        }

        public void SetAirborne(bool airborne, double vx)
        {
            if (_isAirborne && !airborne)
            {
                _squashPulse = 1.35; // landing cushion squash!
            }
            _isAirborne = airborne;
            if (airborne)
            {
                _dragTargetSway = Math.Max(-22, Math.Min(22, -vx * 0.035));
            }
        }

        public void SetDragging(bool dragging, double vx)
        {
            if (_isDragging && !dragging)
            {
                _squashPulse = 1.18;
            }
            _isDragging = dragging;
            if (dragging)
            {
                _action = ActionOverlay.None;
                _dragTargetSway = Math.Max(-26, Math.Min(26, -vx * 1.45));
            }
            else if (!_isAirborne)
            {
                _dragTargetSway = 0;
            }
        }

        public void TriggerHeadPat(bool gentleRub)
        {
            StartAction(ActionOverlay.Petting, gentleRub ? 1.5 : 2.3);
            _squashPulse = gentleRub ? 0.85 : 1.3;
            if (!gentleRub) TriggerHop(110);
            EmitParticle(ParticleKind.Heart, 96 + _rng.Next(-26, 27), 32, (_rng.NextDouble() - 0.5) * 28, -34, 0, 1.15);
            if (!gentleRub)
            {
                EmitParticle(ParticleKind.MusicNote, 136 + _rng.Next(-20, 21), 38, (_rng.NextDouble() - 0.5) * 24, -30, 0, 1.15);
            }
        }

        public void TriggerShyPoke()
        {
            StartAction(ActionOverlay.ShyPoke, 2.1);
            _squashPulse = 1.25;
            EmitParticle(ParticleKind.Heart, 82 + _rng.Next(0, 72), 46, (_rng.NextDouble() - 0.5) * 26, -26, 0, 1.0);
        }

        public void TriggerTailStartle()
        {
            StartAction(ActionOverlay.Startled, 2.0);
            TriggerHop(235);
            _squashPulse = 1.3;
            EmitParticle(ParticleKind.Exclaim, 115, 24, 0, -42, 0, 0.95);
            EmitParticle(ParticleKind.Sparkle, 152, 42, 22, -34, 0, 1.0);
        }

        public void TriggerEatSnack()
        {
            StartAction(ActionOverlay.EatingSnack, 2.8);
            TriggerHop(125);
            _squashPulse = 1.25;
            EmitParticle(ParticleKind.FishCookie, 114, 14, (_rng.NextDouble() - 0.5) * 14, 36, 185, 0.72);
            EmitBurst(ParticleKind.Heart, 3);
        }

        public void TriggerFullRefuse()
        {
            StartAction(ActionOverlay.FullRefuse, 2.6);
            _squashPulse = 1.1;
            EmitParticle(ParticleKind.MusicNote, 148, 44, 12, -22, 0, 1.1);
        }

        public void TriggerSpinJump()
        {
            StartAction(ActionOverlay.SpinJump, 1.35);
            TriggerHop(285);
            _spinAngle = 0;
            EmitBurst(ParticleKind.Sparkle, 4);
            EmitBurst(ParticleKind.Heart, 3);
        }

        public void TriggerStretchWake()
        {
            StartAction(ActionOverlay.StretchWake, 2.3);
            _squashPulse = 1.15;
            EmitParticle(ParticleKind.Sparkle, 148, 36, 12, -26, 0, 1.15);
        }

        public void TriggerCuriousLook()
        {
            StartAction(ActionOverlay.CuriousLook, 2.6);
            EmitParticle(ParticleKind.Sparkle, 152, 38, 10, -24, 0, 1.1);
        }

        public void TriggerDizzy()
        {
            StartAction(ActionOverlay.Dizzy, 2.8);
            _squashPulse = 1.2;
            EmitBurst(ParticleKind.DizzyStar, 3);
        }

        public void TriggerHissBurst()
        {
            _action = ActionOverlay.None;
            TriggerHop(155);
            _squashPulse = 1.3;
            EmitBurst(ParticleKind.AngerVein, 3);
        }

        private void StartAction(ActionOverlay act, double duration)
        {
            _action = act;
            _actionTimer = 0;
            _actionDuration = duration;
        }

        private void TriggerHop(double speed)
        {
            _hopVelocityY = -Math.Abs(speed);
        }

        public void Tick(double dt)
        {
            _time += dt;
            if (_squashPulse > 0) _squashPulse = Math.Max(0, _squashPulse - dt * 5.2);

            // Crossfade progress (0.11s smooth transition)
            if (_crossfade < 1.0)
            {
                _crossfade = Math.Min(1.0, _crossfade + dt / 0.11);
                _mainImage.Opacity = _crossfade;
                _prevImage.Opacity = 1.0 - _crossfade;
            }

            // Natural blink cycle
            if (_blinkRemain > 0)
            {
                _blinkRemain -= dt;
            }
            else if (_time >= _nextBlinkTime)
            {
                _blinkRemain = 0.13;
                _nextBlinkTime = _time + 2.8 + _rng.NextDouble() * 3.8;
            }

            // Internal hop gravity
            if (_hopOffsetY < 0 || _hopVelocityY < 0)
            {
                _hopVelocityY += 980.0 * dt;
                _hopOffsetY += _hopVelocityY * dt;
                if (_hopOffsetY >= 0)
                {
                    _hopOffsetY = 0;
                    _hopVelocityY = 0;
                    _squashPulse = Math.Max(_squashPulse, 1.08);
                }
            }

            // Action timer
            if (_action != ActionOverlay.None && _action != ActionOverlay.Walking)
            {
                _actionTimer += dt;
                if (_actionTimer >= _actionDuration)
                {
                    _action = ActionOverlay.None;
                    _spinAngle = 0;
                }
            }

            // Spontaneous idle quirks
            if (!_isDragging && !_isAirborne && _mood == PetMood.Idle && _action == ActionOverlay.None && _time >= _nextIdleQuirkTime)
            {
                _nextIdleQuirkTime = _time + 12.0 + _rng.NextDouble() * 11.0;
                int pick = _rng.Next(4);
                if (pick == 0) TriggerStretchWake();
                else if (pick == 1) TriggerCuriousLook();
                else if (pick == 2) { TriggerHop(120); EmitParticle(ParticleKind.MusicNote, 142, 42, 10, -26, 0, 1.1); }
                else TriggerShyPoke();
            }

            _dragSway += (_dragTargetSway - _dragSway) * Math.Min(1.0, dt * 11.0);
            if (!_isDragging && !_isAirborne) _dragTargetSway *= Math.Pow(0.05, dt);
            _leanCurrent += (_leanTarget - _leanCurrent) * Math.Min(1.0, dt * 8.0);

            // Choose sprite key
            string desired = ResolveSpriteKey(dt);
            SwitchSprite(desired, false);

            // Compute smooth procedural transform (NEVER negative ScaleX -> preserves heterochromia & right-ear star!)
            double breath = Math.Sin(_time * 2.5);
            double squash = Math.Sin(_squashPulse * Math.PI) * 0.078;
            double sx = 1.0 + squash;
            double sy = 1.0 - squash + breath * 0.016;
            double ty = _hopOffsetY;
            double rot = _dragSway + _leanCurrent;
            double rigOpacity = 1.0;

            if (_isDragging || _isAirborne)
            {
                sx = 0.96;
                sy = 1.04;
                ty = -6.0;
                rot = _dragSway + Math.Sin(_time * 9.0) * 3.5;
            }
            else if (_action == ActionOverlay.SpinJump)
            {
                double prog = Math.Min(1.0, _actionTimer / 0.72);
                _spinAngle = prog * 360.0;
                rot = _spinAngle;
            }
            else if (_action == ActionOverlay.StretchWake)
            {
                double p = Math.Sin(Math.Min(1.0, _actionTimer / _actionDuration) * Math.PI);
                sx = 0.95 + (1.0 - p) * 0.05;
                sy = 1.0 + p * 0.07;
            }
            else if (_action == ActionOverlay.Dizzy)
            {
                rot += Math.Sin(_time * 12.0) * 7.5;
                ty += Math.Sin(_time * 6.0) * 2.0;
            }
            else if (_action == ActionOverlay.Petting)
            {
                rot += Math.Sin(_time * 8.5) * 5.2;
                sy -= Math.Abs(Math.Sin(_time * 4.25)) * 0.035;
            }
            else if (_action == ActionOverlay.EatingSnack)
            {
                // Happy chewing bob!
                ty += -Math.Abs(Math.Sin(_time * 12.0)) * 4.2;
                rot += Math.Sin(_time * 6.0) * 3.2;
            }
            else if (_action == ActionOverlay.ShyPoke)
            {
                rot += Math.Sin(_time * 13.0) * 4.5;
            }
            else if (_action == ActionOverlay.Startled)
            {
                rot += Math.Sin(_time * 26.0) * 4.0;
            }
            else if (_action == ActionOverlay.Walking)
            {
                // Lively anime bouncy trot: push-off stretch in air, soft cushion squash on footfall!
                double stepBounce = Math.Abs(Math.Sin(_walkPhase * Math.PI));
                ty += -Math.Pow(stepBounce, 0.82) * 14.5;
                sx = 1.0 + (1.0 - stepBounce) * 0.06 - stepBounce * 0.03;
                sy = 1.0 - (1.0 - stepBounce) * 0.055 + stepBounce * 0.045;
                rot += Math.Sin(_walkPhase * Math.PI) * 5.2;

                int stepIdx = (int)_walkPhase;
                if (stepIdx != _lastWalkStepIndex)
                {
                    _lastWalkStepIndex = stepIdx;
                    // Puff tiny cute dust behind trailing foot on each step!
                    double dustX = (_walkDir > 0) ? 94 : 138;
                    EmitParticle(ParticleKind.FootDust, dustX, 206, -_walkDir * (24 + _rng.Next(0, 18)), -16 - _rng.Next(0, 12), 25, 0.55);
                }
            }
            else if (_mood == PetMood.Coding || _mood == PetMood.RunningCommand)
            {
                ty += -Math.Abs(Math.Sin(_time * 14.0)) * 3.5;
                rot += Math.Sin(_time * 7.0) * 1.8;
            }
            else if (_mood == PetMood.Searching)
            {
                rot += Math.Sin(_time * 2.8) * 3.6;
            }
            else if (_mood == PetMood.Thinking || _mood == PetMood.Worried)
            {
                rot += Math.Sin(_time * 1.8) * 2.8;
            }
            else if (_mood == PetMood.Hissing)
            {
                rot += Math.Sin(_time * 36.0) * 3.4;
                ty += -Math.Abs(Math.Sin(_time * 18.0)) * 4.0;
            }
            else if (_mood == PetMood.Happy)
            {
                ty += -Math.Abs(Math.Sin(_time * 7.2)) * 8.5;
                rot += Math.Sin(_time * 7.2) * 4.2;
            }
            else if (_mood == PetMood.Sleepy || _mood == PetMood.Offline)
            {
                double slow = Math.Sin(_time * 1.3);
                sx = 1.02 + slow * 0.022;
                sy = 0.97 - slow * 0.022;
                ty = 5.0;
                rigOpacity = (_mood == PetMood.Offline) ? 0.78 : 1.0;
            }
            else
            {
                rot += Math.Sin(_time * 1.6) * 1.6;
            }

            // Smooth peeking slide-out from behind AGY window border + sneaky multi-stage choreography
            if (_peekShyDip > 0) _peekShyDip = Math.Max(0, _peekShyDip - dt * 1.65);
            double hideTarget = (_peekEdge != PeekEdge.None && _cursorNearPeek && _mood != PetMood.Happy) ? 0.52 : 0.0;
            _peekCursorHide += (hideTarget - _peekCursorHide) * Math.Min(1.0, dt * 9.0);

            if (_peekEdge != PeekEdge.None)
            {
                if (_peekTarget > 0.5)
                {
                    _peekElapsed += dt;
                    // Stage 1 (0..0.55s): ears & ahoge cautiously poke out (0.44)
                    // Stage 2 (0.55..0.95s): brief cautious pause checking if coast is clear
                    // Stage 3 (0.95s+): slowly rises to full sneaky eye-level peek (1.0)
                    double stageTarget = (_peekElapsed < 0.85) ? 0.44 : 1.0;
                    double speed = (_peekElapsed < 0.85) ? 5.2 : 3.4;
                    _peekProgress += (stageTarget - _peekProgress) * Math.Min(1.0, dt * speed);

                    // Curious sneaky head glances left/right periodically
                    if (_peekElapsed >= _nextPeekGlanceTime)
                    {
                        _nextPeekGlanceTime = _peekElapsed + 1.8 + _rng.NextDouble() * 2.4;
                        double[] angles = new double[] { -8.5, -3.0, 0.0, 4.5, 9.0 };
                        _peekLookTarget = angles[_rng.Next(angles.Length)];
                    }
                    _peekLookAngle += (_peekLookTarget - _peekLookAngle) * Math.Min(1.0, dt * 4.5);
                }
                else
                {
                    _peekProgress += (0.0 - _peekProgress) * Math.Min(1.0, dt * 7.5);
                    if (_peekProgress < 0.02)
                    {
                        _peekProgress = 0.0;
                        _peekEdge = PeekEdge.None;
                        _peekShiftTransform.X = 0;
                        _peekShiftTransform.Y = 0;
                        _peekCursorHide = 0;
                        Clip = null;
                    }
                }
            }

            // Subtle forward lean during walking (gentle, never extreme)
            double skewTarget = (_action == ActionOverlay.Walking) ? (-_walkDir * 1.6) : 0.0;
            _skewCurrent += (skewTarget - _skewCurrent) * Math.Min(1.0, dt * 11.0);

            if (_peekEdge != PeekEdge.None && !_isDragging)
            {
                double dip = Math.Sin(_peekShyDip * Math.PI) * 0.48;
                double happyBoost = (_mood == PetMood.Happy) ? 0.22 : 0.0;
                double sneakyWave = (_peekElapsed > 1.2) ? (Math.Sin(_time * 1.45) * 0.055) : 0.0;
                double earTwitch = (_peekElapsed > 0.35 && _peekElapsed < 0.85) ? (Math.Sin(_time * 18.0) * 0.018) : 0.0;
                double eff = Math.Max(0.0, Math.Min(1.22, _peekProgress - dip - _peekCursorHide + happyBoost + sneakyWave + earTwitch));

                _groundShadow.Opacity = 0.0;
                _skewTransform.AngleX = 0;

                if (_peekEdge == PeekEdge.Top)
                {
                    // Hidden strictly below y=172 (AGY window top border); rises up ears-first then starry eyes!
                    double borderY = 172.0;
                    double hiddenOffset = 166.0;
                    double peekedOffset = 38.0;
                    _peekShiftTransform.X = Math.Sin(_time * 0.9) * 3.5;
                    _peekShiftTransform.Y = hiddenOffset - (hiddenOffset - peekedOffset) * eff;
                    rot = _peekLookAngle + Math.Sin(_time * 1.6) * 2.2 + (_peekShyDip > 0.05 ? -9.0 * Math.Sin(_peekShyDip * Math.PI) : 0.0);
                    Clip = new RectangleGeometry(new Rect(-20, -40, 280, borderY + 40));
                }
                else if (_peekEdge == PeekEdge.Right)
                {
                    // Hidden strictly left of x=62 (AGY window right border); leans out right!
                    double borderX = 62.0;
                    double hiddenOffset = -164.0;
                    double peekedOffset = -32.0;
                    _peekShiftTransform.X = hiddenOffset + (peekedOffset - hiddenOffset) * eff;
                    _peekShiftTransform.Y = 10.0 + Math.Sin(_time * 1.3) * 3.0;
                    rot = 26.0 * eff + _peekLookAngle * 0.55;
                    Clip = new RectangleGeometry(new Rect(borderX, -40, 260, 320));
                }
                else if (_peekEdge == PeekEdge.Left)
                {
                    // Hidden strictly right of x=178 (AGY window left border / screen right edge); leans out left!
                    double borderX = 178.0;
                    double hiddenOffset = 164.0;
                    double peekedOffset = 32.0;
                    _peekShiftTransform.X = hiddenOffset + (peekedOffset - hiddenOffset) * eff;
                    _peekShiftTransform.Y = 10.0 + Math.Sin(_time * 1.3) * 3.0;
                    rot = -26.0 * eff + _peekLookAngle * 0.55;
                    Clip = new RectangleGeometry(new Rect(-40, -40, borderX + 40, 320));
                }
            }
            else
            {
                _peekShiftTransform.X = 0;
                _peekShiftTransform.Y = 0;
                Clip = null;
                double airFactor = (_isDragging || _isAirborne) ? 0.52 : Math.Max(0.45, 1.0 + ty / 85.0);
                _shadowScale.ScaleX = airFactor;
                _shadowScale.ScaleY = airFactor;
                _groundShadow.Opacity = (_isDragging || _isAirborne) ? 0.22 : (0.82 * airFactor);
            }

            _scaleTransform.ScaleX = sx;
            _scaleTransform.ScaleY = sy;
            _skewTransform.AngleX = (_peekEdge == PeekEdge.None) ? _skewCurrent : 0.0;
            _moveTransform.Y = (_peekEdge == PeekEdge.None) ? ty : 0.0;
            _rotateTransform.Angle = rot;
            _spriteRig.Opacity = rigOpacity;

            EmitAmbientParticles(dt);
            UpdateParticles(dt);
        }

        private string ResolveSpriteKey(double dt)
        {
            if (_isDragging || _isAirborne) return "dragged";
            if (_mood == PetMood.Hissing) return "hissing";

            // Cute sneaky expressions when peeking from behind AGY window border
            if (_peekEdge != PeekEdge.None)
            {
                if (_peekShyDip > 0.08 || _peekCursorHide > 0.25) return "shy";
                if (_mood == PetMood.Happy) return "happy";
                if (_mood == PetMood.Searching) return "searching";
                if (_mood == PetMood.Thinking || _mood == PetMood.Worried) return "thinking";
                return (_blinkRemain > 0 && _sprites.ContainsKey("idle_blink")) ? "idle_blink" : "idle";
            }

            switch (_action)
            {
                case ActionOverlay.Petting:
                case ActionOverlay.SpinJump:
                    return "happy";
                case ActionOverlay.ShyPoke:
                    return "shy";
                case ActionOverlay.Startled:
                    return "startled";
                case ActionOverlay.EatingSnack:
                    return "eating";
                case ActionOverlay.FullRefuse:
                    return "full";
                case ActionOverlay.StretchWake:
                    return "stretch";
                case ActionOverlay.Dizzy:
                    return "dizzy";
                case ActionOverlay.CuriousLook:
                    return "searching";
                case ActionOverlay.Walking:
                    _walkPhase += dt * 4.2;
                    // Use direction-biased stride cycle: walk1/walk2 alternating with idle passing feel
                    int phase4 = ((int)(_walkPhase * 2.0)) % 4;
                    if (_walkDir > 0)
                        return (phase4 == 0) ? "walk1" : ((phase4 == 2) ? "walk2" : "idle");
                    else
                        return (phase4 == 0) ? "walk2" : ((phase4 == 2) ? "walk1" : "idle");
            }

            switch (_mood)
            {
                case PetMood.Happy:
                    return "happy";
                case PetMood.Coding:
                case PetMood.RunningCommand:
                    return "coding";
                case PetMood.Searching:
                    return "searching";
                case PetMood.Thinking:
                case PetMood.Worried:
                    return "thinking";
                case PetMood.Sleepy:
                case PetMood.Offline:
                    return "sleepy";
                default:
                    return (_blinkRemain > 0 && _sprites.ContainsKey("idle_blink")) ? "idle_blink" : "idle";
            }
        }

        private void EmitAmbientParticles(double dt)
        {
            _fxTimer += dt;
            if ((_mood == PetMood.Sleepy || _mood == PetMood.Offline) && _fxTimer > 1.45)
            {
                _fxTimer = 0;
                EmitParticle(ParticleKind.SleepZ, 165, 56, 8, -22, 0, 1.25);
            }
            else if (_mood == PetMood.Thinking && _fxTimer > 1.05)
            {
                _fxTimer = 0;
                EmitParticle(ParticleKind.Sparkle, 76 + _rng.Next(0, 92), 34, (_rng.NextDouble() - 0.5) * 18, -26, 0, 1.1);
            }
            else if (_mood == PetMood.Coding && _fxTimer > 0.55)
            {
                _fxTimer = 0;
                EmitParticle(ParticleKind.CodeGlyph, 80 + _rng.Next(0, 88), 146, (_rng.NextDouble() - 0.5) * 24, -32, 0, 1.05);
            }
            else if (_mood == PetMood.RunningCommand && _fxTimer > 0.5)
            {
                _fxTimer = 0;
                EmitParticle(ParticleKind.TerminalGlyph, 80 + _rng.Next(0, 88), 144, (_rng.NextDouble() - 0.5) * 24, -32, 0, 1.05);
            }
            else if ((_mood == PetMood.Happy || _action == ActionOverlay.Petting || _action == ActionOverlay.EatingSnack) && _fxTimer > 0.68)
            {
                _fxTimer = 0;
                EmitParticle(ParticleKind.Heart, 76 + _rng.Next(0, 92), 36, (_rng.NextDouble() - 0.5) * 22, -28, 0, 1.1);
            }
            else if (_mood == PetMood.Hissing && _fxTimer > 0.68)
            {
                _fxTimer = 0;
                EmitParticle(ParticleKind.AngerVein, 158 + _rng.Next(-16, 16), 36, (_rng.NextDouble() - 0.5) * 18, -30, 0, 1.0);
            }
            else if (_action == ActionOverlay.Dizzy && _fxTimer > 0.55)
            {
                _fxTimer = 0;
                EmitParticle(ParticleKind.DizzyStar, 86 + _rng.Next(0, 68), 30, (_rng.NextDouble() - 0.5) * 28, -22, 0, 0.95);
            }
        }

        private void EmitBurst(ParticleKind kind, int count)
        {
            for (int i = 0; i < count; i++)
            {
                double x = 74 + _rng.Next(0, 94);
                double y = 32 + _rng.Next(0, 32);
                double vx = (_rng.NextDouble() - 0.5) * 46.0;
                double vy = -28.0 - _rng.NextDouble() * 32.0;
                EmitParticle(kind, x, y, vx, vy, 0, 1.05 + _rng.NextDouble() * 0.35);
            }
        }

        // True full-color vector particles (no monochrome WPF emoji bug!)
        private void EmitParticle(ParticleKind kind, double x, double y, double vx, double vy, double gravity, double maxLife)
        {
            if (_particles.Count > 18) return;
            UIElement vis = CreateParticleVisual(kind);
            SetLeft(vis, x);
            SetTop(vis, y);
            _fxLayer.Children.Add(vis);

            ParticleItem p = new ParticleItem
            {
                Visual = vis,
                X = x,
                Y = y,
                Vx = vx,
                Vy = vy,
                Gravity = gravity,
                Life = 0,
                MaxLife = maxLife
            };
            _particles.Add(p);
        }

        private UIElement CreateParticleVisual(ParticleKind kind)
        {
            switch (kind)
            {
                case ParticleKind.Heart:
                {
                    System.Windows.Shapes.Path p = new System.Windows.Shapes.Path();
                    p.Data = Geometry.Parse("M 9,3 C 6,-1 0,1 0,6 C 0,11 9,16 9,16 C 9,16 18,11 18,6 C 18,1 12,-1 9,3 Z");
                    p.Fill = new LinearGradientBrush(Color.FromRgb(255, 145, 195), Color.FromRgb(255, 86, 152), 90);
                    p.Stroke = new SolidColorBrush(Color.FromRgb(165, 52, 108));
                    p.StrokeThickness = 1.0;
                    return p;
                }
                case ParticleKind.Sparkle:
                case ParticleKind.DizzyStar:
                {
                    System.Windows.Shapes.Path p = new System.Windows.Shapes.Path();
                    p.Data = Geometry.Parse("M 9,0 Q 10.5,7.5 18,9 Q 10.5,10.5 9,18 Q 7.5,10.5 0,9 Q 7.5,7.5 9,0 Z");
                    Color c1 = (kind == ParticleKind.DizzyStar) ? Color.FromRgb(255, 232, 120) : Color.FromRgb(142, 196, 255);
                    Color c2 = (kind == ParticleKind.DizzyStar) ? Color.FromRgb(255, 172, 92) : Color.FromRgb(196, 138, 255);
                    p.Fill = new LinearGradientBrush(c1, c2, 45);
                    p.Stroke = new SolidColorBrush(Color.FromRgb(110, 92, 165));
                    p.StrokeThickness = 0.9;
                    return p;
                }
                case ParticleKind.FishCookie:
                {
                    Canvas c = new Canvas { Width = 24, Height = 16 };
                    System.Windows.Shapes.Path body = new System.Windows.Shapes.Path
                    {
                        Data = Geometry.Parse("M 2,8 Q 9,0 17,6 L 23,2 L 21,8 L 23,14 L 17,10 Q 9,16 2,8 Z"),
                        Fill = new LinearGradientBrush(Color.FromRgb(162, 214, 255), Color.FromRgb(118, 178, 248), 90),
                        Stroke = new SolidColorBrush(Color.FromRgb(78, 96, 152)),
                        StrokeThickness = 1.3
                    };
                    Ellipse eye = new Ellipse { Width = 2.6, Height = 2.6, Fill = new SolidColorBrush(Color.FromRgb(58, 66, 112)) };
                    SetLeft(eye, 6); SetTop(eye, 6.2);
                    c.Children.Add(body);
                    c.Children.Add(eye);
                    return c;
                }
                case ParticleKind.AngerVein:
                {
                    System.Windows.Shapes.Path p = new System.Windows.Shapes.Path
                    {
                        Data = Geometry.Parse("M 6,1 L 6,6 L 1,6 M 12,1 L 12,6 L 17,6 M 1,12 L 6,12 L 6,17 M 17,12 L 12,12 L 12,17"),
                        Stroke = new SolidColorBrush(Color.FromRgb(255, 76, 98)),
                        StrokeThickness = 2.5,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round
                    };
                    return p;
                }
                case ParticleKind.MusicNote:
                    return CreateStyledText("♪", Color.FromRgb(192, 150, 255), 16);
                case ParticleKind.SleepZ:
                    return CreateStyledText("Zzz", Color.FromRgb(162, 186, 255), 13);
                case ParticleKind.CodeGlyph:
                {
                    string[] g = new string[] { "{ }", "</>", "01" };
                    return CreateStyledText(g[_rng.Next(g.Length)], Color.FromRgb(118, 212, 255), 13);
                }
                case ParticleKind.TerminalGlyph:
                {
                    string[] g = new string[] { ">_", ">>", "OK" };
                    return CreateStyledText(g[_rng.Next(g.Length)], Color.FromRgb(110, 240, 198), 13);
                }
                case ParticleKind.FootDust:
                {
                    Canvas puff = new Canvas { Width = 18, Height = 12 };
                    Ellipse e1 = new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(Color.FromArgb(190, 232, 224, 255)) };
                    Ellipse e2 = new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(Color.FromArgb(165, 255, 255, 255)) };
                    SetLeft(e1, 2); SetTop(e1, 2);
                    SetLeft(e2, 9); SetTop(e2, 4);
                    puff.Children.Add(e1);
                    puff.Children.Add(e2);
                    return puff;
                }
                default:
                    return CreateStyledText("!", Color.FromRgb(255, 130, 155), 17);
            }
        }

        private static UIElement CreateStyledText(string text, Color color, double size)
        {
            Border b = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(3, 0, 3, 0),
                Background = new SolidColorBrush(Color.FromArgb(145, 28, 26, 54))
            };
            TextBlock tb = new TextBlock
            {
                Text = text,
                FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                FontSize = size,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(color)
            };
            b.Child = tb;
            return b;
        }

        private void UpdateParticles(double dt)
        {
            for (int i = _particles.Count - 1; i >= 0; i--)
            {
                ParticleItem p = _particles[i];
                p.Life += dt;
                if (p.Life >= p.MaxLife)
                {
                    _fxLayer.Children.Remove(p.Visual);
                    _particles.RemoveAt(i);
                    continue;
                }
                p.Vy += p.Gravity * dt;
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;
                SetLeft(p.Visual, p.X);
                SetTop(p.Visual, p.Y);
                p.Visual.Opacity = Math.Max(0.0, 1.0 - Math.Pow(p.Life / p.MaxLife, 1.6));
            }
        }
    }
}

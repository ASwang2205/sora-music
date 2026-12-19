using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using IoPath = System.IO.Path;

namespace Sora
{
    /// <summary>
    /// 原生横向音频播放条（WPF / .NET Framework 4.8 / C# 5）。
    /// 使用 WPF MediaPlayer 播放 WAV；后台线程低内存解析 WAV 并采峰，绘制真实音频波形。
    /// 固定高度 86，宽度由父级提供（840~1500 自适应），不创建任何额外窗口。
    /// </summary>
    public sealed class AudioStrip : UserControl, IDisposable
    {
        private const string EmptyTitle = "尚未选择音频";
        private const string StatusUnreadable = "文件不存在或无法读取";
        private const string StatusPlaybackFailed = "无法播放此音频文件";
        private const string StatusLoadFailed = "无法载入音频";
        private const int WaveformPeaks = 1024;

        // ---------------- 调色板与共享画刷 ----------------
        private static readonly SolidColorBrush BackgroundBrush = MakeBrush(0x19, 0x1D, 0x29);
        private static readonly SolidColorBrush CardBorderBrush = MakeBrush(0x26, 0x2D, 0x42);
        private static readonly SolidColorBrush TextBrush = MakeBrush(0xF3, 0xF4, 0xFA);
        private static readonly SolidColorBrush AuxBrush = MakeBrush(0x9B, 0xA3, 0xBC);
        private static readonly SolidColorBrush MintBrush = MakeBrush(0x70, 0xE0, 0xC0);
        private static readonly SolidColorBrush WaveIdleBrush = MakeBrush(0x41, 0x4A, 0x66);
        private static readonly SolidColorBrush StandbyBarBrush = MakeBrush(0x2F, 0x37, 0x4E);
        private static readonly SolidColorBrush PlayheadBrush = MakeBrush(0xE6, 0xF3, 0xF4, 0xFA);
        private static readonly SolidColorBrush HoverCursorBrush = MakeBrush(0x55, 0xFF, 0xFF, 0xFF);
        private static readonly SolidColorBrush ErrorBrush = MakeBrush(0xF2, 0xA6, 0xA6);
        private static readonly SolidColorBrush DividerBrush = MakeBrush(0x2A, 0x32, 0x46);
        private static readonly SolidColorBrush HoverBgBrush = MakeBrush(0x25, 0x2C, 0x3E);
        private static readonly SolidColorBrush VolumeTrackBrush = MakeBrush(0x33, 0x3B, 0x52);
        private static readonly SolidColorBrush VolumeThumbBrush = MakeBrush(0xF3, 0xF4, 0xFA);
        private static readonly SolidColorBrush PlayInkBrush = MakeBrush(0x12, 0x23, 0x1E);
        private static readonly LinearGradientBrush PlayNormalBrush = MakeGradient(0x8C, 0xEB, 0xD4, 0x5B, 0xD3, 0xB4);
        private static readonly LinearGradientBrush PlayHoverBrush = MakeGradient(0xA0, 0xF3, 0xE0, 0x6C, 0xDE, 0xC2);
        private static readonly LinearGradientBrush PlayPressedBrush = MakeGradient(0x66, 0xD7, 0xB9, 0x4C, 0xC3, 0xA6);
        private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Segoe UI, Microsoft YaHei");
        private static readonly FontFamily NumberFont = new FontFamily("Segoe UI, Microsoft YaHei UI");
        private static ControlTemplate _flatButtonTemplate;

        // ---------------- 控件元素 ----------------
        private DispatcherTimer _timer;
        private WaveformView _wave;
        private TextBlock _titleText;
        private TextBlock _statusText;
        private TextBlock _timeText;
        private Run _timeCurrentRun;
        private Run _timeTotalRun;
        private Button _playButton;
        private Grid _playSurface;
        private System.Windows.Shapes.Ellipse _playCircle;
        private Grid _iconPlay;
        private Grid _iconPause;
        private Button _speakerButton;
        private Border _speakerBg;
        private System.Windows.Shapes.Path _speakerBody;
        private System.Windows.Shapes.Path _speakerWave1;
        private System.Windows.Shapes.Path _speakerWave2;
        private System.Windows.Shapes.Path _speakerSlash;
        private VolumeBar _volumeBar;

        // ---------------- 播放状态 ----------------
        private MediaPlayer _player;
        private int _loadVersion;
        private bool _disposed;
        private bool _hasTrack;
        private bool _mediaReady;
        private bool _mediaFailed;
        private bool _isPlaying;
        private bool _seeking;
        private double _seekPreview;
        private int _endStable;
        private TimeSpan _mediaDuration;
        private TimeSpan _wavDuration;
        private TimeSpan _position;
        private double _progress;
        private string _lastCurrentText = "";
        private string _lastTotalText = "";
        private double _volume = 0.75;
        private double _lastNonZeroVolume = 0.75;
        private bool _muted;
        private bool _playHover;
        private bool _playPressed;
        private WaveCancelFlag _waveCancel;

        /// <summary>
        /// 创建空的播放条。
        /// </summary>
        public AudioStrip()
        {
            MinHeight = 72;
            Focusable = false;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            FontFamily = UiFont;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            if (_flatButtonTemplate == null)
            {
                _flatButtonTemplate = CreateFlatButtonTemplate();
            }

            // ---------- 外框卡片 ----------
            Border card = new Border();
            card.Background = BackgroundBrush;
            card.BorderBrush = CardBorderBrush;
            card.BorderThickness = new Thickness(1);
            card.CornerRadius = new CornerRadius(20);
            card.SnapsToDevicePixels = true;

            Grid layout = new Grid();
            layout.Margin = new Thickness(18, 0, 16, 0);
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // ---------- 圆形播放按钮（矢量图标） ----------
            _playCircle = new System.Windows.Shapes.Ellipse();
            _playCircle.Width = 48;
            _playCircle.Height = 48;
            _playCircle.Fill = PlayNormalBrush;
            _playCircle.HorizontalAlignment = HorizontalAlignment.Center;
            _playCircle.VerticalAlignment = VerticalAlignment.Center;
            DropShadowEffect glow = new DropShadowEffect();
            glow.Color = Color.FromRgb(0x70, 0xE0, 0xC0);
            glow.BlurRadius = 14;
            glow.ShadowDepth = 0;
            glow.Opacity = 0.30;
            _playCircle.Effect = glow;

            _iconPlay = new Grid();
            _iconPlay.Width = 20;
            _iconPlay.Height = 20;
            _iconPlay.HorizontalAlignment = HorizontalAlignment.Center;
            _iconPlay.VerticalAlignment = VerticalAlignment.Center;
            System.Windows.Shapes.Path playGlyph = new System.Windows.Shapes.Path();
            playGlyph.Data = FreezeGeometry("M 6.2,4.2 L 16.2,10 L 6.2,15.8 Z");
            playGlyph.Fill = PlayInkBrush;
            playGlyph.Stroke = PlayInkBrush;
            playGlyph.StrokeThickness = 2.0;
            playGlyph.StrokeLineJoin = PenLineJoin.Round;
            _iconPlay.Children.Add(playGlyph);

            _iconPause = new Grid();
            _iconPause.Width = 20;
            _iconPause.Height = 20;
            _iconPause.HorizontalAlignment = HorizontalAlignment.Center;
            _iconPause.VerticalAlignment = VerticalAlignment.Center;
            _iconPause.Visibility = Visibility.Collapsed;
            StackPanel pauseBars = new StackPanel();
            pauseBars.Orientation = Orientation.Horizontal;
            pauseBars.HorizontalAlignment = HorizontalAlignment.Center;
            pauseBars.VerticalAlignment = VerticalAlignment.Center;
            Border pauseBar1 = new Border();
            pauseBar1.Width = 4.5;
            pauseBar1.Height = 14;
            pauseBar1.CornerRadius = new CornerRadius(2.2);
            pauseBar1.Background = PlayInkBrush;
            pauseBar1.Margin = new Thickness(0, 0, 4, 0);
            Border pauseBar2 = new Border();
            pauseBar2.Width = 4.5;
            pauseBar2.Height = 14;
            pauseBar2.CornerRadius = new CornerRadius(2.2);
            pauseBar2.Background = PlayInkBrush;
            pauseBars.Children.Add(pauseBar1);
            pauseBars.Children.Add(pauseBar2);
            _iconPause.Children.Add(pauseBars);

            _playSurface = new Grid();
            _playSurface.Width = 52;
            _playSurface.Height = 52;
            _playSurface.Background = Brushes.Transparent;
            _playSurface.Children.Add(_playCircle);
            _playSurface.Children.Add(_iconPlay);
            _playSurface.Children.Add(_iconPause);

            _playButton = new Button();
            _playButton.Width = 52;
            _playButton.Height = 52;
            _playButton.Template = _flatButtonTemplate;
            System.Windows.Automation.AutomationProperties.SetName(_playButton, "播放或暂停");
            _playButton.Cursor = Cursors.Hand;
            _playButton.HorizontalAlignment = HorizontalAlignment.Center;
            _playButton.VerticalAlignment = VerticalAlignment.Center;
            _playButton.Content = _playSurface;
            _playButton.Click += delegate { TogglePlay(); };
            _playButton.MouseEnter += delegate { _playHover = true; RefreshPlayFill(); };
            _playButton.MouseLeave += delegate { _playHover = false; _playPressed = false; RefreshPlayFill(); };
            _playButton.PreviewMouseLeftButtonDown += delegate { _playPressed = true; RefreshPlayFill(); };
            _playButton.PreviewMouseLeftButtonUp += delegate { _playPressed = false; RefreshPlayFill(); };
            Grid.SetColumn(_playButton, 0);
            layout.Children.Add(_playButton);

            // ---------- 中间：标题行 + 波形 ----------
            StackPanel center = new StackPanel();
            center.Orientation = Orientation.Vertical;
            center.VerticalAlignment = VerticalAlignment.Center;
            center.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(center, 1);

            Grid titleRow = new Grid();
            titleRow.Height = 24;
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _titleText = new TextBlock();
            _titleText.FontFamily = UiFont;
            _titleText.FontSize = 15;
            _titleText.FontWeight = FontWeights.SemiBold;
            _titleText.Foreground = TextBrush;
            _titleText.TextTrimming = TextTrimming.CharacterEllipsis;
            _titleText.TextWrapping = TextWrapping.NoWrap;
            _titleText.VerticalAlignment = VerticalAlignment.Center;
            _titleText.Margin = new Thickness(0, 0, 12, 0);
            _titleText.Text = EmptyTitle;
            Grid.SetColumn(_titleText, 0);
            titleRow.Children.Add(_titleText);

            _statusText = new TextBlock();
            _statusText.FontFamily = UiFont;
            _statusText.FontSize = 11.5;
            _statusText.Foreground = ErrorBrush;
            _statusText.VerticalAlignment = VerticalAlignment.Center;
            _statusText.Margin = new Thickness(0, 0, 10, 0);
            _statusText.Visibility = Visibility.Collapsed;
            _statusText.TextTrimming = TextTrimming.CharacterEllipsis;
            _statusText.TextWrapping = TextWrapping.NoWrap;
            Grid.SetColumn(_statusText, 1);
            titleRow.Children.Add(_statusText);

            _timeText = new TextBlock();
            _timeText.FontFamily = NumberFont;
            _timeText.FontSize = 12;
            _timeText.Foreground = AuxBrush;
            _timeText.VerticalAlignment = VerticalAlignment.Center;
            _timeText.HorizontalAlignment = HorizontalAlignment.Right;
            _timeText.TextWrapping = TextWrapping.NoWrap;
            _timeCurrentRun = new Run("00:00");
            _timeCurrentRun.Foreground = TextBrush;
            _timeTotalRun = new Run(" / 00:00");
            _timeTotalRun.Foreground = AuxBrush;
            _timeText.Inlines.Add(_timeCurrentRun);
            _timeText.Inlines.Add(_timeTotalRun);
            Grid.SetColumn(_timeText, 2);
            titleRow.Children.Add(_timeText);

            center.Children.Add(titleRow);

            _wave = new WaveformView();
            _wave.Height = 36;
            _wave.Margin = new Thickness(0, 4, 0, 0);
            _wave.HorizontalAlignment = HorizontalAlignment.Stretch;
            _wave.VerticalAlignment = VerticalAlignment.Center;
            _wave.MouseLeftButtonDown += OnWaveMouseDown;
            _wave.MouseMove += OnWaveMouseMove;
            _wave.MouseLeave += OnWaveMouseLeave;
            _wave.MouseLeftButtonUp += OnWaveMouseUp;
            _wave.LostMouseCapture += OnWaveLostCapture;
            center.Children.Add(_wave);

            layout.Children.Add(center);

            // ---------- 右侧：分隔线 + 音量 ----------
            StackPanel right = new StackPanel();
            right.Orientation = Orientation.Horizontal;
            right.VerticalAlignment = VerticalAlignment.Center;
            right.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(right, 2);

            Border divider = new Border();
            divider.Width = 1;
            divider.Height = 34;
            divider.Background = DividerBrush;
            divider.Margin = new Thickness(0, 0, 12, 0);
            divider.VerticalAlignment = VerticalAlignment.Center;
            right.Children.Add(divider);

            _speakerBg = new Border();
            _speakerBg.Width = 30;
            _speakerBg.Height = 30;
            _speakerBg.CornerRadius = new CornerRadius(15);
            _speakerBg.Background = Brushes.Transparent;

            Canvas speakerIcon = new Canvas();
            speakerIcon.Width = 24;
            speakerIcon.Height = 20;
            speakerIcon.HorizontalAlignment = HorizontalAlignment.Center;
            speakerIcon.VerticalAlignment = VerticalAlignment.Center;

            _speakerBody = new System.Windows.Shapes.Path();
            _speakerBody.Data = FreezeGeometry("M 1,7 L 5.5,7 L 10.5,2.8 L 10.5,17.2 L 5.5,13 L 1,13 Z");
            _speakerBody.Fill = AuxBrush;
            _speakerBody.Stroke = AuxBrush;
            _speakerBody.StrokeThickness = 1.2;
            _speakerBody.StrokeLineJoin = PenLineJoin.Round;

            _speakerWave1 = new System.Windows.Shapes.Path();
            _speakerWave1.Data = FreezeGeometry("M 13.2,6.8 Q 16.2,10 13.2,13.2");
            _speakerWave1.Stroke = AuxBrush;
            _speakerWave1.StrokeThickness = 1.7;
            _speakerWave1.StrokeStartLineCap = PenLineCap.Round;
            _speakerWave1.StrokeEndLineCap = PenLineCap.Round;

            _speakerWave2 = new System.Windows.Shapes.Path();
            _speakerWave2.Data = FreezeGeometry("M 16,4.2 Q 21.2,10 16,15.8");
            _speakerWave2.Stroke = AuxBrush;
            _speakerWave2.StrokeThickness = 1.7;
            _speakerWave2.StrokeStartLineCap = PenLineCap.Round;
            _speakerWave2.StrokeEndLineCap = PenLineCap.Round;

            _speakerSlash = new System.Windows.Shapes.Path();
            _speakerSlash.Data = FreezeGeometry("M 13.4,6.6 L 20.4,13.6");
            _speakerSlash.Stroke = AuxBrush;
            _speakerSlash.StrokeThickness = 1.8;
            _speakerSlash.StrokeStartLineCap = PenLineCap.Round;
            _speakerSlash.StrokeEndLineCap = PenLineCap.Round;
            _speakerSlash.Visibility = Visibility.Collapsed;

            speakerIcon.Children.Add(_speakerBody);
            speakerIcon.Children.Add(_speakerWave1);
            speakerIcon.Children.Add(_speakerWave2);
            speakerIcon.Children.Add(_speakerSlash);
            _speakerBg.Child = speakerIcon;

            _speakerButton = new Button();
            _speakerButton.Width = 30;
            _speakerButton.Height = 30;
            _speakerButton.Template = _flatButtonTemplate;
            System.Windows.Automation.AutomationProperties.SetName(_speakerButton, "静音或取消静音");
            _speakerButton.Cursor = Cursors.Hand;
            _speakerButton.Content = _speakerBg;
            _speakerButton.Click += OnSpeakerClick;
            _speakerButton.MouseEnter += delegate
            {
                _speakerBg.Background = HoverBgBrush;
                SetSpeakerIconBrush(TextBrush);
            };
            _speakerButton.MouseLeave += delegate
            {
                _speakerBg.Background = Brushes.Transparent;
                SetSpeakerIconBrush(AuxBrush);
            };
            right.Children.Add(_speakerButton);

            _volumeBar = new VolumeBar();
            _volumeBar.Width = 84;
            _volumeBar.Height = 24;
            _volumeBar.Margin = new Thickness(4, 0, 0, 0);
            _volumeBar.VerticalAlignment = VerticalAlignment.Center;
            _volumeBar.SetValue(_volume);
            _volumeBar.Changed = OnVolumeChanged;
            right.Children.Add(_volumeBar);

            layout.Children.Add(right);

            card.Child = layout;
            Content = card;

            _timer = new DispatcherTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(50);
            _timer.Tick += OnTimerTick;

            SetTitleUi(EmptyTitle, true);
            ApplyVolume();
            UpdateTimeText();
            UpdatePlayButtonVisual();
        }

        // ================================================================
        // 公开 API
        // ================================================================

        /// <summary>
        /// 载入一条 WAV 音轨；任何异常都不会向外抛出。
        /// </summary>
        public void LoadTrack(string path, string title, bool autoplay)
        {
            if (_disposed) return;
            try
            {
                _loadVersion++;
                CancelWaveform();
                CancelSeek();
                ReleasePlayer();
                _timer.Stop();

                _hasTrack = false;
                _mediaReady = false;
                _mediaFailed = false;
                _isPlaying = false;
                _mediaDuration = TimeSpan.Zero;
                _wavDuration = TimeSpan.Zero;
                _position = TimeSpan.Zero;
                _progress = 0.0;
                _endStable = 0;
                _wave.Hovering = false;
                _wave.Interactive = false;
                _wave.Cursor = Cursors.Arrow;
                _wave.SetPeaks(null);
                _wave.SetProgress(0.0);
                HideStatus();

                string displayTitle = title == null ? "" : title.Trim();
                if (displayTitle.Length == 0 && !string.IsNullOrEmpty(path))
                {
                    try { displayTitle = IoPath.GetFileNameWithoutExtension(path); }
                    catch { displayTitle = ""; }
                }
                displayTitle = displayTitle.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();

                bool isPlaceholder = displayTitle.Length == 0;
                if (isPlaceholder) displayTitle = EmptyTitle;
                SetTitleUi(displayTitle, isPlaceholder);

                UpdateTimeText();
                UpdatePlayButtonVisual();

                if (string.IsNullOrEmpty(path))
                {
                    return;
                }

                string fullPath = null;
                bool exists = false;
                try
                {
                    fullPath = IoPath.GetFullPath(path);
                    exists = File.Exists(fullPath);
                }
                catch { exists = false; }

                if (!exists)
                {
                    ShowStatus(StatusUnreadable);
                    return;
                }

                _hasTrack = true;
                int version = _loadVersion;
                StartWaveformJob(fullPath, version);

                MediaPlayer mp = new MediaPlayer();
                mp.MediaOpened += delegate
                {
                    if (version != _loadVersion || _disposed) return;
                    OnMediaOpened(mp);
                };
                mp.MediaEnded += delegate
                {
                    if (version != _loadVersion || _disposed) return;
                    OnMediaEnded(mp);
                };
                mp.MediaFailed += delegate
                {
                    if (version != _loadVersion || _disposed) return;
                    OnMediaFailed(mp);
                };
                try { mp.Volume = EffectiveVolume; } catch { }
                _player = mp;
                UpdatePlayButtonVisual();
                mp.Open(new Uri(fullPath, UriKind.Absolute));
                if (autoplay) StartPlayback();
            }
            catch
            {
                try { HandleFatalLoadError(title); } catch { }
            }
        }

        /// <summary>
        /// 释放播放器、定时器与后台波形解析任务。
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _loadVersion++; } catch { }
            try { CancelWaveform(); } catch { }
            try { CancelSeek(); } catch { }
            try { if (_timer != null) _timer.Stop(); } catch { }
            try { ReleasePlayer(); } catch { }
            _isPlaying = false;
            try
            {
                if (_wave != null)
                {
                    _wave.Interactive = false;
                    _wave.Hovering = false;
                }
            }
            catch { }
        }

        // ================================================================
        // 播放控制
        // ================================================================

        private TimeSpan EffectiveDuration
        {
            get
            {
                if (_mediaDuration > TimeSpan.Zero) return _mediaDuration;
                if (_wavDuration > TimeSpan.Zero) return _wavDuration;
                return TimeSpan.Zero;
            }
        }

        private double EffectiveVolume
        {
            get { return _muted ? 0.0 : _volume; }
        }

        private void TogglePlay()
        {
            if (_disposed || !_hasTrack || _mediaFailed) return;
            if (_isPlaying) PausePlayback();
            else StartPlayback();
        }

        private void StartPlayback()
        {
            if (_disposed || _player == null || !_hasTrack || _mediaFailed) return;
            try
            {
                TimeSpan dur = EffectiveDuration;
                if (_mediaReady && dur > TimeSpan.Zero)
                {
                    TimeSpan pos = SafeGetPosition();
                    if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;
                    if (pos >= dur - TimeSpan.FromMilliseconds(40))
                    {
                        SafeSetPosition(TimeSpan.Zero);
                        _position = TimeSpan.Zero;
                        _progress = 0.0;
                        _wave.SetProgress(0.0);
                    }
                    else
                    {
                        _position = pos;
                        _progress = Clamp01((double)pos.Ticks / (double)dur.Ticks);
                        _wave.SetProgress(_progress);
                    }
                }
                _player.Volume = EffectiveVolume;
                _player.Play();
                _isPlaying = true;
                _seeking = false;
                _endStable = 0;
                _timer.Start();
            }
            catch
            {
                _isPlaying = false;
                _mediaFailed = true;
                try { _timer.Stop(); } catch { }
                ShowStatus(StatusPlaybackFailed);
            }
            UpdateTimeText();
            RefreshInteractivity();
            UpdatePlayButtonVisual();
        }

        private void PausePlayback()
        {
            if (_disposed) return;
            MediaPlayer p = _player;
            if (p != null)
            {
                try { p.Pause(); } catch { }
            }
            _isPlaying = false;
            _endStable = 0;
            try { _timer.Stop(); } catch { }
            if (_mediaReady && !_mediaFailed && !_seeking)
            {
                TimeSpan dur = EffectiveDuration;
                TimeSpan pos = SafeGetPosition();
                if (pos >= TimeSpan.Zero)
                {
                    if (dur > TimeSpan.Zero && pos > dur) pos = dur;
                    _position = pos;
                    if (dur.Ticks > 0)
                    {
                        _progress = Clamp01((double)pos.Ticks / (double)dur.Ticks);
                        _wave.SetProgress(_progress);
                    }
                    UpdateTimeText();
                }
            }
            UpdatePlayButtonVisual();
        }

        private void HandleEnded()
        {
            MediaPlayer p = _player;
            if (p == null || _disposed) return;
            _isPlaying = false;
            _seeking = false;
            _endStable = 0;
            try { _timer.Stop(); } catch { }
            try { p.Stop(); } catch { }
            if (_wave.IsMouseCaptured)
            {
                try { _wave.ReleaseMouseCapture(); } catch { }
            }
            SafeSetPosition(TimeSpan.Zero);
            _position = TimeSpan.Zero;
            _progress = 0.0;
            _wave.SetProgress(0.0);
            UpdateTimeText();
            UpdatePlayButtonVisual();
        }

        private void OnTimerTick(object sender, EventArgs e)
        {
            if (_disposed) return;
            if (!_isPlaying || _player == null || _mediaFailed || !_mediaReady) return;
            if (_seeking) return;
            TimeSpan dur = EffectiveDuration;
            if (dur <= TimeSpan.Zero) return;
            TimeSpan pos = SafeGetPosition();
            if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;
            if (pos > dur) pos = dur;
            _position = pos;
            _progress = Clamp01((double)pos.Ticks / (double)dur.Ticks);
            _wave.SetProgress(_progress);
            UpdateTimeText();

            if (pos >= dur - TimeSpan.FromMilliseconds(20))
            {
                _endStable++;
                if (_endStable >= 2)
                {
                    HandleEnded();
                }
            }
            else
            {
                _endStable = 0;
            }
        }

        private TimeSpan SafeGetPosition()
        {
            MediaPlayer p = _player;
            if (p == null) return TimeSpan.Zero;
            try { return p.Position; }
            catch { return TimeSpan.Zero; }
        }

        private bool SafeSetPosition(TimeSpan position)
        {
            MediaPlayer p = _player;
            if (p == null) return false;
            try { p.Position = position; return true; }
            catch { return false; }
        }

        // ================================================================
        // MediaPlayer 事件
        // ================================================================

        private void OnMediaOpened(MediaPlayer mp)
        {
            if (mp == null || mp != _player || _disposed || _mediaFailed) return;
            _mediaReady = true;
            TimeSpan d = TimeSpan.Zero;
            try
            {
                if (mp.NaturalDuration.HasTimeSpan) d = mp.NaturalDuration.TimeSpan;
            }
            catch { d = TimeSpan.Zero; }
            if (d > TimeSpan.Zero) _mediaDuration = d;
            try { mp.Volume = EffectiveVolume; } catch { }
            UpdateTimeText();
            RefreshInteractivity();
            UpdatePlayButtonVisual();
        }

        private void OnMediaEnded(MediaPlayer mp)
        {
            if (mp != _player || _disposed) return;
            HandleEnded();
        }

        private void OnMediaFailed(MediaPlayer mp)
        {
            if (mp != _player || _disposed) return;
            _mediaFailed = true;
            _mediaReady = false;
            _mediaDuration = TimeSpan.Zero;
            _isPlaying = false;
            CancelSeek();
            _endStable = 0;
            try { _timer.Stop(); } catch { }
            _position = TimeSpan.Zero;
            _progress = 0.0;
            _wave.SetProgress(0.0);
            RefreshInteractivity();
            UpdateTimeText();
            ShowStatus(StatusPlaybackFailed);
            UpdatePlayButtonVisual();
        }

        // ================================================================
        // 界面状态刷新
        // ================================================================

        private void SetTitleUi(string displayTitle, bool isPlaceholder)
        {
            _titleText.Text = displayTitle;
            _titleText.Foreground = isPlaceholder ? AuxBrush : TextBrush;
            _titleText.FontWeight = isPlaceholder ? FontWeights.Normal : FontWeights.SemiBold;
            _titleText.ToolTip = isPlaceholder ? null : displayTitle;
        }

        private void ShowStatus(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                HideStatus();
                return;
            }
            _statusText.Text = text;
            _statusText.Visibility = Visibility.Visible;
        }

        private void HideStatus()
        {
            _statusText.Text = "";
            _statusText.Visibility = Visibility.Collapsed;
        }

        private void RefreshInteractivity()
        {
            bool interactive = _hasTrack && !_mediaFailed && _mediaReady && EffectiveDuration > TimeSpan.Zero;
            if (_wave.Interactive != interactive)
            {
                _wave.Interactive = interactive;
                _wave.Cursor = interactive ? Cursors.Hand : Cursors.Arrow;
            }
            if (!interactive) _wave.Hovering = false;
            _wave.InvalidateVisual();
        }

        private void RefreshPlayFill()
        {
            if (_playCircle == null) return;
            bool playable = _hasTrack && !_mediaFailed;
            if (!playable)
            {
                _playCircle.Fill = PlayNormalBrush;
                return;
            }
            if (_playPressed) _playCircle.Fill = PlayPressedBrush;
            else if (_playHover) _playCircle.Fill = PlayHoverBrush;
            else _playCircle.Fill = PlayNormalBrush;
        }

        private void UpdatePlayButtonVisual()
        {
            if (_playButton == null || _titleText == null) return;
            bool playable = _hasTrack && !_mediaFailed;
            bool playing = _isPlaying && playable;
            _playButton.IsEnabled = playable;
            _playButton.Cursor = playable ? Cursors.Hand : Cursors.Arrow;
            _playButton.Opacity = playable ? 1.0 : 0.35;
            _iconPlay.Visibility = playing ? Visibility.Collapsed : Visibility.Visible;
            _iconPause.Visibility = playing ? Visibility.Visible : Visibility.Collapsed;
            if (!playable)
            {
                _playHover = false;
                _playPressed = false;
            }
            RefreshPlayFill();
            string tip;
            if (!_hasTrack) tip = "尚未载入音频";
            else if (_mediaFailed) tip = "无法播放此音频";
            else tip = playing ? "暂停" : "播放";
            _playButton.ToolTip = tip;
        }

        private void UpdateTimeText()
        {
            string cur = FormatTime(_position);
            string tot = FormatTime(EffectiveDuration);
            if (cur != _lastCurrentText)
            {
                _lastCurrentText = cur;
                if (_timeCurrentRun != null) _timeCurrentRun.Text = cur;
            }
            if (tot != _lastTotalText)
            {
                _lastTotalText = tot;
                if (_timeTotalRun != null) _timeTotalRun.Text = " / " + tot;
            }
        }

        // ================================================================
        // 音量
        // ================================================================

        private void OnSpeakerClick(object sender, RoutedEventArgs e)
        {
            if (_disposed) return;
            if (_muted || _volume <= 0.001)
            {
                _muted = false;
                if (_volume <= 0.001)
                {
                    _volume = _lastNonZeroVolume > 0.001 ? _lastNonZeroVolume : 0.75;
                    if (_volume > 1.0) _volume = 1.0;
                }
            }
            else
            {
                _lastNonZeroVolume = _volume;
                _muted = true;
            }
            ApplyVolume();
        }

        private void OnVolumeChanged(double value)
        {
            if (_disposed) return;
            value = Clamp01(value);
            _volume = value;
            if (value > 0.001)
            {
                _lastNonZeroVolume = value;
                _muted = false;
            }
            ApplyVolume();
        }

        private void ApplyVolume()
        {
            if (_volumeBar != null) _volumeBar.SetValue(_volume);
            MediaPlayer p = _player;
            if (p != null)
            {
                try { p.Volume = EffectiveVolume; } catch { }
            }
            UpdateSpeakerVisual();
        }

        private void UpdateSpeakerVisual()
        {
            bool audible = !_muted && _volume > 0.001;
            _speakerWave1.Visibility = audible ? Visibility.Visible : Visibility.Collapsed;
            _speakerWave2.Visibility = (audible && _volume >= 0.45) ? Visibility.Visible : Visibility.Collapsed;
            _speakerSlash.Visibility = audible ? Visibility.Collapsed : Visibility.Visible;

            int percent = (int)Math.Round(_volume * 100.0);
            if (percent < 0) percent = 0;
            if (percent > 100) percent = 100;
            if (_muted) _volumeBar.ToolTip = string.Format(CultureInfo.InvariantCulture, "音量 {0}%（已静音）", percent);
            else _volumeBar.ToolTip = string.Format(CultureInfo.InvariantCulture, "音量 {0}%", percent);
            _speakerButton.ToolTip = audible ? "静音" : "取消静音";
        }

        private void SetSpeakerIconBrush(Brush brush)
        {
            _speakerBody.Fill = brush;
            _speakerBody.Stroke = brush;
            _speakerWave1.Stroke = brush;
            _speakerWave2.Stroke = brush;
            _speakerSlash.Stroke = brush;
        }

        // ================================================================
        // 波形交互（点击 / 拖动跳转）
        // ================================================================

        private void OnWaveMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_disposed || !_wave.Interactive) return;
            _seeking = true;
            _seekPreview = RatioFromWaveX(e.GetPosition(_wave).X);
            UpdateSeekPreview(_seekPreview);
            try { _wave.CaptureMouse(); } catch { }
            e.Handled = true;
        }

        private void OnWaveMouseMove(object sender, MouseEventArgs e)
        {
            if (_disposed) return;
            double ratio = RatioFromWaveX(e.GetPosition(_wave).X);
            _wave.Hovering = true;
            _wave.HoverRatio = ratio;
            if (_seeking)
            {
                _seekPreview = ratio;
                UpdateSeekPreview(ratio);
                e.Handled = true;
            }
            _wave.InvalidateVisual();
        }

        private void OnWaveMouseLeave(object sender, MouseEventArgs e)
        {
            _wave.Hovering = false;
            _wave.InvalidateVisual();
        }

        private void OnWaveMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_seeking) return;
            double ratio = RatioFromWaveX(e.GetPosition(_wave).X);
            FinishSeek(ratio);
            e.Handled = true;
        }

        private void OnWaveLostCapture(object sender, MouseEventArgs e)
        {
            if (_seeking)
            {
                FinishSeek(_seekPreview);
            }
        }

        private double RatioFromWaveX(double x)
        {
            double w = _wave.ActualWidth;
            if (w <= 0.0) return 0.0;
            return Clamp01(x / w);
        }

        private void UpdateSeekPreview(double ratio)
        {
            TimeSpan dur = EffectiveDuration;
            _position = TimeSpan.FromTicks((long)((double)dur.Ticks * ratio));
            _progress = ratio;
            _wave.SetProgress(ratio);
            UpdateTimeText();
        }

        private void FinishSeek(double ratio)
        {
            _seeking = false;
            if (_wave.IsMouseCaptured)
            {
                try { _wave.ReleaseMouseCapture(); } catch { }
            }
            if (_disposed) return;
            ApplySeek(ratio);
        }

        private void ApplySeek(double ratio)
        {
            ratio = Clamp01(ratio);
            if (!_hasTrack || _mediaFailed || !_mediaReady) return;
            TimeSpan dur = EffectiveDuration;
            if (dur <= TimeSpan.Zero || _player == null) return;
            TimeSpan target = TimeSpan.FromTicks((long)((double)dur.Ticks * ratio));
            if (SafeSetPosition(target))
            {
                _position = target;
                _progress = ratio;
            }
            else
            {
                // 定位失败时回读真实位置，避免界面进度与播放器脱节。
                TimeSpan actual = SafeGetPosition();
                if (actual < TimeSpan.Zero) actual = TimeSpan.Zero;
                if (actual > dur) actual = dur;
                _position = actual;
                _progress = Clamp01((double)actual.Ticks / (double)dur.Ticks);
            }
            _endStable = 0;
            _wave.SetProgress(_progress);
            UpdateTimeText();
        }

        private void CancelSeek()
        {
            _seeking = false;
            _seekPreview = 0.0;
            if (_wave != null && _wave.IsMouseCaptured)
            {
                try { _wave.ReleaseMouseCapture(); } catch { }
            }
        }

        // ================================================================
        // 波形后台解析
        // ================================================================

        private void StartWaveformJob(string fullPath, int version)
        {
            WaveCancelFlag flag = new WaveCancelFlag();
            _waveCancel = flag;
            Thread worker = new Thread(delegate()
            {
                WaveResult result = null;
                try
                {
                    WavFormat format = null;
                    double[] peaks = null;
                    using (FileStream fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan))
                    {
                        format = ParseWav(fs);
                        if (format != null && format.Decodable && format.TotalFrames > 0)
                        {
                            peaks = ExtractPeaks(fs, format, flag, WaveformPeaks);
                        }
                    }
                    if (flag.Cancelled) return;
                    result = new WaveResult();
                    result.Format = format;
                    result.Peaks = peaks;
                }
                catch
                {
                    result = null;
                }
                if (result == null || flag.Cancelled) return;
                PostToUi(delegate
                {
                    if (_disposed || version != _loadVersion) return;
                    if (!ReferenceEquals(_waveCancel, flag)) return;
                    ApplyWaveResult(result);
                });
            });
            worker.IsBackground = true;
            worker.Name = "Sora.AudioStrip.Waveform";
            worker.Priority = ThreadPriority.BelowNormal;
            try { worker.Start(); }
            catch { _waveCancel = null; }
        }

        private void CancelWaveform()
        {
            WaveCancelFlag flag = _waveCancel;
            _waveCancel = null;
            if (flag != null) flag.Cancelled = true;
        }

        private void PostToUi(Action action)
        {
            if (action == null) return;
            try
            {
                Dispatcher dispatcher = Dispatcher;
                if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
                dispatcher.BeginInvoke(DispatcherPriority.Normal, action);
            }
            catch { }
        }

        private void ApplyWaveResult(WaveResult result)
        {
            if (result == null || _disposed) return;
            WavFormat info = result.Format;
            if (info != null && info.SampleRate > 0 && info.TotalFrames > 0)
            {
                double seconds = (double)info.TotalFrames / (double)info.SampleRate;
                if (seconds > 0.0 && seconds < 2592000.0)
                {
                    _wavDuration = TimeSpan.FromSeconds(seconds);
                }
            }
            if (result.Peaks != null && result.Peaks.Length > 0)
            {
                _wave.SetPeaks(result.Peaks);
                _wave.SetProgress(_progress);
            }
            UpdateTimeText();
            RefreshInteractivity();
        }

        private void ReleasePlayer()
        {
            MediaPlayer p = _player;
            _player = null;
            if (p == null) return;
            try { p.Stop(); } catch { }
            try { p.Close(); } catch { }
        }

        private void HandleFatalLoadError(string title)
        {
            _loadVersion++;
            CancelWaveform();
            CancelSeek();
            ReleasePlayer();
            try { _timer.Stop(); } catch { }
            _hasTrack = false;
            _mediaReady = false;
            _mediaFailed = false;
            _isPlaying = false;
            _mediaDuration = TimeSpan.Zero;
            _wavDuration = TimeSpan.Zero;
            _position = TimeSpan.Zero;
            _progress = 0.0;
            _endStable = 0;
            _wave.Hovering = false;
            _wave.Interactive = false;
            _wave.Cursor = Cursors.Arrow;
            _wave.SetPeaks(null);
            _wave.SetProgress(0.0);
            string t = title == null ? "" : title.Trim();
            if (t.Length == 0)
            {
                SetTitleUi(EmptyTitle, true);
            }
            else
            {
                SetTitleUi(t.Replace('\r', ' ').Replace('\n', ' '), false);
            }
            ShowStatus(StatusLoadFailed);
            UpdateTimeText();
            UpdatePlayButtonVisual();
        }

        // ================================================================
        // 通用工具
        // ================================================================

        private static string FormatTime(TimeSpan value)
        {
            if (value < TimeSpan.Zero) value = TimeSpan.Zero;
            long totalSeconds = (long)Math.Floor(value.TotalSeconds);
            long hours = totalSeconds / 3600;
            long minutes = (totalSeconds % 3600) / 60;
            long seconds = totalSeconds % 60;
            if (hours > 0)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", hours, minutes, seconds);
            }
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", minutes, seconds);
        }

        private static double Clamp01(double value)
        {
            if (value < 0.0) return 0.0;
            if (value > 1.0) return 1.0;
            return value;
        }

        private static SolidColorBrush MakeBrush(byte r, byte g, byte b)
        {
            SolidColorBrush brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private static SolidColorBrush MakeBrush(byte a, byte r, byte g, byte b)
        {
            SolidColorBrush brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        private static LinearGradientBrush MakeGradient(byte r1, byte g1, byte b1, byte r2, byte g2, byte b2)
        {
            LinearGradientBrush brush = new LinearGradientBrush();
            brush.StartPoint = new Point(0, 0);
            brush.EndPoint = new Point(1, 1);
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(r1, g1, b1), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(r2, g2, b2), 1.0));
            brush.Freeze();
            return brush;
        }

        private static Geometry FreezeGeometry(string data)
        {
            Geometry geometry = Geometry.Parse(data);
            if (geometry != null && geometry.CanFreeze) geometry.Freeze();
            return geometry;
        }

        private static ControlTemplate CreateFlatButtonTemplate()
        {
            const string xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type Button}'>" +
                "<Grid><ContentPresenter HorizontalAlignment='Stretch' VerticalAlignment='Stretch'/>" +
                "<Border x:Name='Focus' CornerRadius='24' BorderThickness='1'/></Grid>" +
                "<ControlTemplate.Triggers><Trigger Property='IsKeyboardFocused' Value='True'>" +
                "<Setter TargetName='Focus' Property='BorderBrush' Value='#B8AEFF'/></Trigger></ControlTemplate.Triggers>" +
                "</ControlTemplate>";
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        // ================================================================
        // WAV 解析（支持非标准块、RF64 与 extensible）
        // ================================================================

        private sealed class WavFormat
        {
            public int FormatTag;
            public int Channels;
            public int SampleRate;
            public int BitsPerSample;
            public int BytesPerSample;
            public int FrameSize;
            public long DataOffset;
            public long DataLength;
            public long TotalFrames;
            public bool Float;
            public bool Decodable;
        }

        private sealed class WaveResult
        {
            public WavFormat Format;
            public double[] Peaks;
        }

        private sealed class WaveCancelFlag
        {
            public volatile bool Cancelled;
        }

        private static bool ReadFully(Stream stream, byte[] buffer, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = stream.Read(buffer, got, count - got);
                if (n <= 0) return false;
                got += n;
            }
            return true;
        }

        private static int ReadU16(byte[] buffer, int offset)
        {
            return buffer[offset] | (buffer[offset + 1] << 8);
        }

        private static long ReadU32(byte[] buffer, int offset)
        {
            uint value = (uint)(buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24));
            return (long)value;
        }

        private static long ReadU64(byte[] buffer, int offset)
        {
            long low = ReadU32(buffer, offset);
            long high = ReadU32(buffer, offset + 4);
            return low | (high << 32);
        }

        private static long AdvanceChunk(long payload, long size)
        {
            long next = payload + size;
            if ((size & 1L) != 0) next++;
            return next;
        }

        /// <summary>
        /// 扫描 RIFF/RF64 块，跳过 LIST/JUNK/bext/fact 等非标准块，允许 fmt 与 data 任意顺序。
        /// 解析失败返回 null，不抛异常。
        /// </summary>
        private static WavFormat ParseWav(FileStream fs)
        {
            if (fs == null) return null;
            long fileLength;
            try { fileLength = fs.Length; }
            catch { return null; }
            if (fileLength < 12) return null;

            byte[] riff = new byte[12];
            try { fs.Position = 0; } catch { return null; }
            if (!ReadFully(fs, riff, 12)) return null;

            bool isRiff = riff[0] == (byte)'R' && riff[1] == (byte)'I' && riff[2] == (byte)'F' && riff[3] == (byte)'F';
            bool isRf64 = riff[0] == (byte)'R' && riff[1] == (byte)'F' && riff[2] == (byte)'6' && riff[3] == (byte)'4';
            if (!isRiff && !isRf64) return null;
            if (riff[8] != (byte)'W' || riff[9] != (byte)'A' || riff[10] != (byte)'V' || riff[11] != (byte)'E') return null;

            bool haveFmt = false;
            bool haveData = false;
            int formatTag = 0, channels = 0, sampleRate = 0, blockAlign = 0, bits = 0;
            long dataOffset = 0, dataLength = 0, ds64DataLength = -1;

            long pos = 12;
            int guard = 0;
            byte[] chunk = new byte[8];
            byte[] fmtBuffer = new byte[64];
            byte[] ds64Buffer = new byte[28];

            while (pos >= 12 && pos + 8 <= fileLength && guard++ < 65536)
            {
                try { fs.Position = pos; } catch { break; }
                if (!ReadFully(fs, chunk, 8)) break;

                long size = ReadU32(chunk, 4);
                long payload = pos + 8;
                long avail = fileLength - payload;
                if (avail < 0) break;

                bool isFmt = chunk[0] == (byte)'f' && chunk[1] == (byte)'m' && chunk[2] == (byte)'t' && chunk[3] == (byte)' ';
                bool isData = chunk[0] == (byte)'d' && chunk[1] == (byte)'a' && chunk[2] == (byte)'t' && chunk[3] == (byte)'a';
                bool isDs64 = chunk[0] == (byte)'d' && chunk[1] == (byte)'s' && chunk[2] == (byte)'6' && chunk[3] == (byte)'4';
                long next;

                if (isDs64 && !haveData)
                {
                    if (size >= 28 && avail >= 28 && ReadFully(fs, ds64Buffer, 28))
                    {
                        long dl = ReadU64(ds64Buffer, 8);
                        if (dl >= 0) ds64DataLength = dl;
                    }
                    next = AdvanceChunk(payload, size);
                }
                else if (isFmt && !haveFmt)
                {
                    if (size >= 16 && avail >= 16)
                    {
                        int toRead = (int)Math.Min(size, avail);
                        if (toRead > fmtBuffer.Length) toRead = fmtBuffer.Length;
                        if (toRead >= 16 && ReadFully(fs, fmtBuffer, toRead))
                        {
                            formatTag = ReadU16(fmtBuffer, 0);
                            channels = ReadU16(fmtBuffer, 2);
                            sampleRate = (int)ReadU32(fmtBuffer, 4);
                            blockAlign = ReadU16(fmtBuffer, 12);
                            bits = ReadU16(fmtBuffer, 14);
                            if (formatTag == 0xFFFE && toRead >= 40)
                            {
                                formatTag = ReadU16(fmtBuffer, 24);
                            }
                            haveFmt = true;
                        }
                    }
                    next = AdvanceChunk(payload, size);
                }
                else if (isData && !haveData)
                {
                    long actual = size;
                    if (isRf64 && size == 0xFFFFFFFFL && ds64DataLength >= 0) actual = ds64DataLength;
                    if (actual > avail) actual = avail;
                    if (actual < 0) actual = 0;
                    dataOffset = payload;
                    dataLength = actual;
                    haveData = true;
                    next = AdvanceChunk(payload, size);
                }
                else
                {
                    next = AdvanceChunk(payload, size);
                }

                if (next <= pos) break;
                pos = next;
            }

            if (!haveFmt || !haveData) return null;

            WavFormat wav = new WavFormat();
            wav.FormatTag = formatTag;
            wav.Channels = channels;
            wav.SampleRate = sampleRate;
            wav.BitsPerSample = bits;
            wav.DataOffset = dataOffset;
            wav.DataLength = dataLength;

            int bytesPerSample = bits > 0 ? (bits + 7) / 8 : 0;
            if (blockAlign > 0 && channels > 0 && blockAlign % channels == 0)
            {
                int fromAlign = blockAlign / channels;
                if (fromAlign >= 1 && fromAlign <= 8) bytesPerSample = fromAlign;
            }
            wav.BytesPerSample = bytesPerSample;
            if (channels > 0 && bytesPerSample > 0)
            {
                wav.FrameSize = channels * bytesPerSample;
                wav.TotalFrames = dataLength / wav.FrameSize;
            }

            bool validRate = sampleRate >= 1000 && sampleRate <= 768000;
            bool validChannels = channels >= 1 && channels <= 32;
            bool pcm = formatTag == 1 && bytesPerSample >= 1 && bytesPerSample <= 4;
            bool flt = formatTag == 3 && bytesPerSample == 4 && bits == 32;
            wav.Float = flt;
            wav.Decodable = validRate && validChannels && (pcm || flt) && wav.TotalFrames > 0;
            return wav;
        }

        /// <summary>
        /// 以 64KB 缓冲区流式读取数据块，只保留每桶最大绝对值（峰值），内存占用为常量级。
        /// 支持 8/16/24/32 位 PCM 与 32 位浮点，全部归一化到 [0,1]。
        /// </summary>
        private static double[] ExtractPeaks(FileStream fs, WavFormat fmt, WaveCancelFlag cancel, int maxPeaks)
        {
            if (fs == null || fmt == null || fmt.FrameSize <= 0 || fmt.TotalFrames <= 0) return null;
            long totalFrames = fmt.TotalFrames;
            int peakCount = maxPeaks < 1 ? 1 : maxPeaks;
            if (totalFrames < peakCount) peakCount = (int)totalFrames;
            if (peakCount < 1) return null;

            double[] peaks = new double[peakCount];

            int frameSize = fmt.FrameSize;
            int channels = fmt.Channels;
            int bps = fmt.BytesPerSample;
            bool isFloat = fmt.Float;

            int bufferFrames = 65536 / frameSize;
            if (bufferFrames < 1) bufferFrames = 1;
            if ((long)bufferFrames > totalFrames) bufferFrames = (int)totalFrames;
            if (bufferFrames < 1) bufferFrames = 1;
            byte[] buffer = new byte[bufferFrames * frameSize];

            try { fs.Position = fmt.DataOffset; } catch { return null; }

            double bucketScale = (double)peakCount / (double)totalFrames;
            double bucketPos = 0.0;
            int currentBucket = 0;
            double currentMax = 0.0;

            long framesRead = 0;
            while (framesRead < totalFrames)
            {
                if (cancel != null && cancel.Cancelled) return null;

                long want = totalFrames - framesRead;
                if (want > bufferFrames) want = bufferFrames;
                int wantBytes = (int)(want * frameSize);
                int got = 0;
                while (got < wantBytes)
                {
                    int n = fs.Read(buffer, got, wantBytes - got);
                    if (n <= 0) break;
                    got += n;
                }
                int gotFrames = got / frameSize;
                if (gotFrames <= 0) break;

                int offset = 0;
                for (int f = 0; f < gotFrames; f++)
                {
                    double framePeak = 0.0;
                    if (isFloat)
                    {
                        for (int c = 0; c < channels; c++)
                        {
                            float sv = BitConverter.ToSingle(buffer, offset + c * bps);
                            if (float.IsNaN(sv) || float.IsInfinity(sv)) continue;
                            double av = sv < 0f ? -(double)sv : (double)sv;
                            if (av > framePeak) framePeak = av;
                        }
                    }
                    else if (bps == 1)
                    {
                        for (int c = 0; c < channels; c++)
                        {
                            int sv = buffer[offset + c] - 128;
                            double av = (sv < 0 ? -sv : sv) / 128.0;
                            if (av > framePeak) framePeak = av;
                        }
                    }
                    else if (bps == 2)
                    {
                        for (int c = 0; c < channels; c++)
                        {
                            int o = offset + c * 2;
                            int sv = unchecked((short)(buffer[o] | (buffer[o + 1] << 8)));
                            double av = (sv < 0 ? -(double)sv : (double)sv) / 32768.0;
                            if (av > framePeak) framePeak = av;
                        }
                    }
                    else if (bps == 3)
                    {
                        for (int c = 0; c < channels; c++)
                        {
                            int o = offset + c * 3;
                            int sv = buffer[o] | (buffer[o + 1] << 8) | (buffer[o + 2] << 16);
                            if ((sv & 0x800000) != 0) sv |= unchecked((int)0xFF000000);
                            double av = (sv < 0 ? -(double)sv : (double)sv) / 8388608.0;
                            if (av > framePeak) framePeak = av;
                        }
                    }
                    else
                    {
                        for (int c = 0; c < channels; c++)
                        {
                            int o = offset + c * 4;
                            int sv = unchecked(buffer[o] | (buffer[o + 1] << 8) | (buffer[o + 2] << 16) | (buffer[o + 3] << 24));
                            double av = (sv < 0 ? -(double)sv : (double)sv) / 2147483648.0;
                            if (av > framePeak) framePeak = av;
                        }
                    }
                    offset += frameSize;

                    int bucket = (int)bucketPos;
                    if (bucket < 0) bucket = 0;
                    if (bucket >= peakCount) bucket = peakCount - 1;
                    if (bucket != currentBucket)
                    {
                        double stored = currentMax > 1.0 ? 1.0 : currentMax;
                        if (stored > peaks[currentBucket]) peaks[currentBucket] = stored;
                        currentBucket = bucket;
                        currentMax = 0.0;
                    }
                    if (framePeak > currentMax) currentMax = framePeak;
                    bucketPos += bucketScale;
                }

                framesRead += gotFrames;
                if (gotFrames < want) break;
            }

            if (currentBucket >= 0 && currentBucket < peakCount)
            {
                double stored = currentMax > 1.0 ? 1.0 : currentMax;
                if (stored > peaks[currentBucket]) peaks[currentBucket] = stored;
            }
            return peaks;
        }

        // ================================================================
        // 波形视图（原生绘制）
        // ================================================================

        private sealed class WaveformView : FrameworkElement
        {
            public double[] Peaks;
            public double Progress;
            public double HoverRatio;
            public bool Hovering;
            public bool Interactive;

            public WaveformView()
            {
                ClipToBounds = true;
            }

            public void SetPeaks(double[] peaks)
            {
                Peaks = peaks;
                InvalidateVisual();
            }

            public void SetProgress(double value)
            {
                value = Clamp01(value);
                if (value != Progress)
                {
                    Progress = value;
                    InvalidateVisual();
                }
            }

            protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters)
            {
                if (!Interactive) return null;
                return new PointHitTestResult(this, hitTestParameters.HitPoint);
            }

            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth;
                double h = ActualHeight;
                if (w <= 0.5 || h <= 0.5) return;

                double cy = h * 0.5;
                int count = (int)(w / 4.0);
                if (count < 1) count = 1;
                double pitch = w / count;
                double barWidth = pitch * 0.55;
                if (barWidth > 2.6) barWidth = 2.6;
                if (barWidth < 1.2) barWidth = 1.2;
                double offset = (pitch - barWidth) * 0.5;
                double radius = barWidth * 0.5;

                double[] peaks = Peaks;
                if (peaks == null || peaks.Length == 0)
                {
                    // 空状态：柔和的待机波形点列
                    for (int i = 0; i < count; i++)
                    {
                        double phase = i * 0.43;
                        double s = 0.5 + 0.30 * Math.Sin(phase) + 0.20 * Math.Sin(phase * 0.47 + 1.9);
                        if (s < 0.0) s = 0.0;
                        if (s > 1.0) s = 1.0;
                        double barH = 3.0 + 4.5 * s;
                        dc.DrawRoundedRectangle(StandbyBarBrush, null,
                            new Rect(i * pitch + offset, cy - barH * 0.5, barWidth, barH), radius, radius);
                    }
                    return;
                }

                double maxH = h - 4.0;
                if (maxH < 8.0) maxH = Math.Max(2.0, h - 2.0);
                int n = peaks.Length;
                double progressX = Progress * w;

                for (int i = 0; i < count; i++)
                {
                    int p0 = (int)((long)i * n / count);
                    int p1 = (int)((long)(i + 1) * n / count);
                    if (p1 <= p0) p1 = p0 + 1;
                    if (p1 > n) p1 = n;
                    if (p0 >= n) p0 = n - 1;
                    double amp = 0.0;
                    for (int k = p0; k < p1; k++)
                    {
                        double v = peaks[k];
                        if (v > amp) amp = v;
                    }
                    if (amp > 1.0) amp = 1.0;
                    if (amp < 0.0) amp = 0.0;
                    double barH = amp * maxH;
                    if (barH < 2.2) barH = 2.2;
                    if (barH > maxH) barH = maxH;
                    double x = i * pitch + offset;
                    bool played = (i + 0.5) * pitch <= progressX;
                    dc.DrawRoundedRectangle(played ? MintBrush : WaveIdleBrush, null,
                        new Rect(x, cy - barH * 0.5, barWidth, barH), radius, radius);
                }

                if (Interactive && Hovering)
                {
                    double hx = Clamp01(HoverRatio);
                    double lineX = Math.Floor(hx * w);
                    dc.DrawRectangle(HoverCursorBrush, null, new Rect(lineX, 1.0, 1.0, h - 2.0));
                }

                double px = Clamp01(Progress);
                double pw = 2.0;
                double left = px * w - pw * 0.5;
                if (left < 0.0) left = 0.0;
                if (left > w - pw) left = w - pw;
                dc.DrawRoundedRectangle(PlayheadBrush, null, new Rect(left, 1.0, pw, h - 2.0), 1.0, 1.0);
            }
        }

        // ================================================================
        // 音量条（原生绘制，支持点击/拖动/滚轮静音切换）
        // ================================================================

        private sealed class VolumeBar : FrameworkElement
        {
            public Action<double> Changed;
            private double _value;
            private bool _dragging;
            private const double SidePad = 6.0;

            public VolumeBar()
            {
                Focusable = false;
                Cursor = Cursors.Hand;
                SnapsToDevicePixels = true;
            }

            public void SetValue(double value)
            {
                value = Clamp01(value);
                if (Math.Abs(value - _value) > 0.0001)
                {
                    _value = value;
                    InvalidateVisual();
                }
            }

            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth;
                double h = ActualHeight;
                if (w <= 1.0 || h <= 1.0) return;
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

                double cy = h * 0.5;
                double left = SidePad;
                double right = w - SidePad;
                if (right <= left) return;

                double t = Clamp01(_value);
                double thumbX = left + (right - left) * t;
                double trackH = 4.0;
                dc.DrawRoundedRectangle(VolumeTrackBrush, null,
                    new Rect(left, cy - trackH * 0.5, right - left, trackH), trackH * 0.5, trackH * 0.5);
                if (thumbX > left + 0.2)
                {
                    dc.DrawRoundedRectangle(MintBrush, null,
                        new Rect(left, cy - trackH * 0.5, thumbX - left, trackH), trackH * 0.5, trackH * 0.5);
                }
                dc.DrawEllipse(VolumeThumbBrush, null, new Point(thumbX, cy), 5.5, 5.5);
            }

            private void UpdateFromX(double x)
            {
                double usable = ActualWidth - SidePad * 2.0;
                if (usable <= 0.0) return;
                double v = Clamp01((x - SidePad) / usable);
                SetValue(v);
                if (Changed != null) Changed(v);
            }

            protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
            {
                if (!IsEnabled) return;
                _dragging = true;
                CaptureMouse();
                UpdateFromX(e.GetPosition(this).X);
                e.Handled = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (!_dragging) return;
                if (e.LeftButton != MouseButtonState.Pressed)
                {
                    _dragging = false;
                    ReleaseMouseCapture();
                    return;
                }
                UpdateFromX(e.GetPosition(this).X);
            }

            protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
            {
                if (!_dragging) return;
                UpdateFromX(e.GetPosition(this).X);
                _dragging = false;
                ReleaseMouseCapture();
                e.Handled = true;
            }

            protected override void OnLostMouseCapture(MouseEventArgs e)
            {
                _dragging = false;
                base.OnLostMouseCapture(e);
            }

            protected override void OnMouseWheel(MouseWheelEventArgs e)
            {
                if (!IsEnabled) return;
                double next = _value + (e.Delta > 0 ? 0.05 : -0.05);
                next = Clamp01(next);
                if (Math.Abs(next - _value) > 0.0001)
                {
                    SetValue(next);
                    if (Changed != null) Changed(next);
                }
                e.Handled = true;
            }
        }
    }
}

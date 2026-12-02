using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using MediaColor = System.Windows.Media.Color;
using WpfBrush = System.Windows.Media.Brush;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace StandUpClock.UI;

internal partial class TaskCheckRow : WpfUserControl
{
    private string _taskId = "";
    private bool _isCompleted;
    private bool _animating;
    private bool _darkStyle;
    private bool _minimalShadow;
    private int _delayCommitMs;
    private MediaColor _accentColor;
    private MediaColor _uncheckedBorderColor;

    public event Action<string, bool>? Toggled;

    public TaskCheckRow()
    {
        InitializeComponent();
        RowRoot.MouseEnter += (_, _) =>
        {
            if (!_minimalShadow)
                RowRoot.Background = new SolidColorBrush(_darkStyle
                    ? MediaColor.FromArgb(24, 255, 255, 255)
                    : MediaColor.FromArgb(16, 15, 23, 42));
        };
        RowRoot.MouseLeave += (_, _) => RowRoot.Background = System.Windows.Media.Brushes.Transparent;
    }

    public void Bind(
        TaskItem item,
        int fontSize,
        bool darkStyle,
        bool minimalShadow,
        int delayCommitMs,
        string? badgeText = null,
        bool badgeUrgent = false)
    {
        _taskId = item.Id;
        _isCompleted = item.IsCompleted;
        _darkStyle = darkStyle;
        _minimalShadow = minimalShadow;
        _delayCommitMs = delayCommitMs;

        _accentColor = darkStyle
            ? MediaColor.FromRgb(96, 165, 250)
            : MediaColor.FromRgb(37, 99, 235);
        _uncheckedBorderColor = darkStyle
            ? MediaColor.FromArgb(200, 226, 232, 240)
            : MediaColor.FromArgb(190, 51, 65, 85);

        TitleText.Text = item.Title;
        TitleText.FontSize = fontSize;
        TitleText.LineHeight = Math.Round(fontSize * 1.38);

        // Scale checkbox & strikethrough proportionally for large font sizes (up to 40px)
        double boxSz = Math.Clamp(Math.Round(fontSize * 1.15), 18, 36);
        CheckContainer.Width = boxSz + 2;
        CheckContainer.Height = boxSz + 2;
        CheckContainer.Margin = new Thickness(0, Math.Max(1, Math.Round((TitleText.LineHeight - (boxSz + 2)) * 0.5)), Math.Round(boxSz * 0.52), 0);
        BoxBorder.Width = boxSz;
        BoxBorder.Height = boxSz;
        BoxBorder.CornerRadius = new CornerRadius(Math.Round(boxSz * 0.27));
        RippleRing.Width = boxSz + 2;
        RippleRing.Height = boxSz + 2;
        RippleRing.CornerRadius = new CornerRadius(Math.Round(boxSz * 0.30));
        StrikeLine.Height = Math.Max(1.6, Math.Round(fontSize * 0.095, 1));

        TitleText.Foreground = new SolidColorBrush(darkStyle
            ? MediaColor.FromRgb(245, 248, 252)
            : MediaColor.FromRgb(15, 23, 42));

        StrikeLine.Fill = new SolidColorBrush(darkStyle
            ? MediaColor.FromArgb(200, 203, 213, 225)
            : MediaColor.FromArgb(190, 71, 85, 105));

        RippleRing.BorderBrush = new SolidColorBrush(_accentColor);

        if (minimalShadow)
        {
            var shadow = new DropShadowEffect
            {
                Color = darkStyle ? Colors.Black : Colors.White,
                BlurRadius = 5,
                ShadowDepth = 1,
                Opacity = darkStyle ? 0.78 : 0.85,
            };
            shadow.Freeze();
            TitleText.Effect = shadow;
            BoxBorder.Effect = shadow;
        }
        else
        {
            TitleText.Effect = null;
            BoxBorder.Effect = null;
        }

        if (!string.IsNullOrEmpty(badgeText))
        {
            BadgeBorder.Visibility = Visibility.Visible;
            BadgeText.Text = badgeText;
            if (badgeUrgent)
            {
                BadgeBorder.Background = new SolidColorBrush(darkStyle
                    ? MediaColor.FromArgb(75, 248, 113, 113)
                    : MediaColor.FromArgb(35, 220, 38, 38));
                BadgeText.Foreground = new SolidColorBrush(darkStyle
                    ? MediaColor.FromRgb(252, 165, 165)
                    : MediaColor.FromRgb(220, 38, 38));
            }
            else
            {
                BadgeBorder.Background = new SolidColorBrush(darkStyle
                    ? MediaColor.FromArgb(45, 255, 255, 255)
                    : MediaColor.FromArgb(22, 15, 23, 42));
                BadgeText.Foreground = new SolidColorBrush(darkStyle
                    ? MediaColor.FromRgb(203, 213, 225)
                    : MediaColor.FromRgb(71, 85, 105));
            }
        }
        else
        {
            BadgeBorder.Visibility = Visibility.Collapsed;
        }

        ApplyVisualStateImmediate(_isCompleted);
    }

    private void ApplyVisualStateImmediate(bool completed)
    {
        BoxScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        BoxScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        CheckPath.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, null);
        CheckPath.BeginAnimation(OpacityProperty, null);
        StrikeScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        TitleText.BeginAnimation(OpacityProperty, null);

        BoxScale.ScaleX = 1;
        BoxScale.ScaleY = 1;

        if (completed)
        {
            BoxBorder.Background = new SolidColorBrush(_accentColor);
            BoxBorder.BorderBrush = new SolidColorBrush(_accentColor);
            CheckPath.StrokeDashOffset = 0;
            CheckPath.Opacity = 1;
            TitleText.Opacity = 0.48;
            TitleText.TextDecorations = TextDecorations.Strikethrough;
            StrikeScale.ScaleX = 0;
            StrikeLine.Visibility = Visibility.Collapsed;
        }
        else
        {
            BoxBorder.Background = new SolidColorBrush(MediaColor.FromArgb(0, 0, 0, 0));
            BoxBorder.BorderBrush = new SolidColorBrush(_uncheckedBorderColor);
            CheckPath.StrokeDashOffset = 20;
            CheckPath.Opacity = 0;
            TitleText.Opacity = 1.0;
            TitleText.TextDecorations = null;
            StrikeScale.ScaleX = 0;
            StrikeLine.Visibility = Visibility.Visible;
        }
    }

    private void OnRowClick(object sender, MouseButtonEventArgs e)
    {
        if (_animating) return;
        e.Handled = true;

        bool next = !_isCompleted;
        _isCompleted = next;
        _animating = true;

        if (next)
            PlayCheckAnimation();
        else
            PlayUncheckAnimation();

        int delay = next ? _delayCommitMs : 220;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(60, delay)) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _animating = false;
            Toggled?.Invoke(_taskId, next);
        };
        timer.Start();
    }

    private void PlayCheckAnimation()
    {
        // 1. Tactile box bounce: 1 -> 0.80 -> 1.15 -> 1.0
        var bounceX = new DoubleAnimationUsingKeyFrames();
        bounceX.KeyFrames.Add(new EasingDoubleKeyFrame(0.80, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(65)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        bounceX.KeyFrames.Add(new EasingDoubleKeyFrame(1.15, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(175)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        bounceX.KeyFrames.Add(new EasingDoubleKeyFrame(1.00, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(270)),
            new CubicEase { EasingMode = EasingMode.EaseInOut }));

        var bounceY = bounceX.Clone();
        BoxScale.BeginAnimation(ScaleTransform.ScaleXProperty, bounceX);
        BoxScale.BeginAnimation(ScaleTransform.ScaleYProperty, bounceY);

        // 2. Smooth color fill on checkbox
        var bgBrush = new SolidColorBrush(MediaColor.FromArgb(0, _accentColor.R, _accentColor.G, _accentColor.B));
        BoxBorder.Background = bgBrush;
        bgBrush.BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation(_accentColor, TimeSpan.FromMilliseconds(180))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        var bdBrush = new SolidColorBrush(_uncheckedBorderColor);
        BoxBorder.BorderBrush = bdBrush;
        bdBrush.BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation(_accentColor, TimeSpan.FromMilliseconds(180)));

        // 3. Expanding ripple ring
        RippleRing.Opacity = 0.65;
        RippleScale.ScaleX = 0.9;
        RippleScale.ScaleY = 0.9;
        var rippleEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        RippleScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.9, 1.85, TimeSpan.FromMilliseconds(320)) { EasingFunction = rippleEase });
        RippleScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.9, 1.85, TimeSpan.FromMilliseconds(320)) { EasingFunction = rippleEase });
        RippleRing.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0.65, 0.0, TimeSpan.FromMilliseconds(320)) { EasingFunction = rippleEase });

        // 4. SVG checkmark stroke draws itself smoothly
        CheckPath.Opacity = 1;
        CheckPath.StrokeDashOffset = 20;
        CheckPath.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty,
            new DoubleAnimation(20, 0, TimeSpan.FromMilliseconds(220))
            {
                BeginTime = TimeSpan.FromMilliseconds(45),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });

        // 5. Sweeping strikethrough line across text + gentle fade
        bool multiLine = TitleText.ActualHeight > TitleText.FontSize * 1.95;
        TitleText.TextDecorations = null;
        StrikeLine.Visibility = Visibility.Visible;
        StrikeScale.ScaleX = 0;

        var strikeAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(270))
        {
            BeginTime = TimeSpan.FromMilliseconds(75),
            EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut },
        };
        if (multiLine)
        {
            strikeAnim.Completed += (_, _) =>
            {
                if (_isCompleted)
                {
                    TitleText.TextDecorations = TextDecorations.Strikethrough;
                    StrikeLine.Visibility = Visibility.Collapsed;
                }
            };
        }
        StrikeScale.BeginAnimation(ScaleTransform.ScaleXProperty, strikeAnim);

        TitleText.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1.0, 0.48, TimeSpan.FromMilliseconds(280))
            {
                BeginTime = TimeSpan.FromMilliseconds(75),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
    }

    private void PlayUncheckAnimation()
    {
        // Retract strikethrough & restore opacity
        TitleText.TextDecorations = null;
        if (StrikeLine.Visibility == Visibility.Visible)
        {
            StrikeScale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(StrikeScale.ScaleX, 0, TimeSpan.FromMilliseconds(180))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        TitleText.BeginAnimation(OpacityProperty,
            new DoubleAnimation(TitleText.Opacity, 1.0, TimeSpan.FromMilliseconds(180)));

        CheckPath.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150)));

        var bgBrush = new SolidColorBrush(_accentColor);
        BoxBorder.Background = bgBrush;
        bgBrush.BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation(MediaColor.FromArgb(0, _accentColor.R, _accentColor.G, _accentColor.B),
                TimeSpan.FromMilliseconds(160)));

        var bdBrush = new SolidColorBrush(_accentColor);
        BoxBorder.BorderBrush = bdBrush;
        bdBrush.BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation(_uncheckedBorderColor, TimeSpan.FromMilliseconds(160)));
    }
}

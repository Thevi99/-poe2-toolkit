using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PoeAncientsPriceHelper.Market;

// Visible when the value is non-null / true / non-empty; Parameter="invert" flips it.
public sealed class VisibleWhenConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool on = value switch
        {
            null => false,
            bool b => b,
            string s => s.Length > 0,
            int i => i != 0,
            _ => true,
        };
        if (parameter as string == "invert") on = !on;
        return on ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

// Row flash on a live price move. Bound to MarketItemVm.FlashGeneration; only animates for rows that
// are already on screen, so newly realised rows (scrolling, first load) don't all light up at once.
public static class Flash
{
    public static readonly DependencyProperty GenerationProperty = DependencyProperty.RegisterAttached(
        "Generation", typeof(int), typeof(Flash), new PropertyMetadata(0, OnGeneration));

    public static int GetGeneration(DependencyObject d) => (int)d.GetValue(GenerationProperty);
    public static void SetGeneration(DependencyObject d, int v) => d.SetValue(GenerationProperty, v);

    private static void OnGeneration(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe || !fe.IsLoaded || (int)e.NewValue == 0) return;
        var anim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(2.4) };
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0)));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.45, KeyTime.FromPercent(0.08)));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromPercent(1),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        fe.BeginAnimation(UIElement.OpacityProperty, anim);
    }
}

// Pulsing "LIVE" dot.
public static class Pulse
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(Pulse), new PropertyMetadata(false, OnEnabled));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject d, bool v) => d.SetValue(EnabledProperty, v);

    private static void OnEnabled(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement el) return;
        if (e.NewValue is true)
            el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.25, TimeSpan.FromSeconds(0.9))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });
        else el.BeginAnimation(UIElement.OpacityProperty, null);
    }
}

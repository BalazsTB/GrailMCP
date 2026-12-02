using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

[assembly: XmlnsDefinition("urn:theme-kit", "ThemeKit")]

namespace ThemeKit;

[System.ComponentModel.DefaultBindingProperty("Value")]
public class Gauge : Control
{
    public enum Scale : long { Below = -2, Next, Alias = Next, High = 5000000000 }
    public Scale DisplayScale { get; set; }
    public System.DayOfWeek? ActiveDay { get; set; }
    public int InternalPrecision { get; private set; }

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(int), typeof(Gauge),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, null, CoerceValueToRange),
        IsValueAllowed);
    public int Value { get => (int)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    /// <summary>Keep the displayed value at or below 100.</summary>
    private static object CoerceValueToRange(DependencyObject owner, object value) => System.Math.Min(100, (int)value);
    /// <summary>Accept nonnegative readings.</summary>
    private static bool IsValueAllowed(object value) => (int)value >= 0;

    private static readonly DependencyPropertyKey ReadyPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(Ready), typeof(bool), typeof(Gauge), new PropertyMetadata(false));
    public static readonly DependencyProperty ReadyProperty = ReadyPropertyKey.DependencyProperty;
    public bool Ready => (bool)GetValue(ReadyProperty);

    public static readonly DependencyProperty DynamicProperty = DependencyProperty.Register(
        nameof(Dynamic), typeof(string), typeof(Gauge), CreateMetadata());
    public string? Dynamic { get => (string?)GetValue(DynamicProperty); set => SetValue(DynamicProperty, value); }
    private static FrameworkPropertyMetadata CreateMetadata() => new(System.Environment.MachineName);

    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        nameof(Samples), typeof(System.Collections.Generic.List<int>), typeof(Gauge),
        new FrameworkPropertyMetadata(new System.Collections.Generic.List<int>(), FrameworkPropertyMetadataOptions.NotDataBindable));
    public System.Collections.Generic.List<int> Samples
    {
        get => (System.Collections.Generic.List<int>)GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public static readonly DependencyProperty CaptionProperty = DependencyProperty.Register(
        nameof(Caption), typeof(string), typeof(Gauge), new PropertyMetadata((object?)null));
    public string? Caption { get => (string?)GetValue(CaptionProperty); set => SetValue(CaptionProperty, value); }
}

public sealed class FineGauge : Gauge
{
    static FineGauge()
    {
        ValueProperty.OverrideMetadata(typeof(FineGauge), new FrameworkPropertyMetadata(2));
        DefaultStyleKeyProperty.OverrideMetadata(typeof(FineGauge), new FrameworkPropertyMetadata(typeof(FineGauge)));
    }
}

public sealed class OtherGauge : Control
{
    public static readonly DependencyProperty ValueProperty = Gauge.ValueProperty.AddOwner(
        typeof(OtherGauge), new FrameworkPropertyMetadata(3));
    public int Value { get => (int)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
}

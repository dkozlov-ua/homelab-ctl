using Avalonia;
using HomelabCtl.App.ViewModels;

namespace HomelabCtl.App.Views;

/// <summary>
/// Colours a control by a <see cref="Tone"/>: <c>views:Toned.Tone="{Binding StateTone}"</c> gives it the class
/// <c>good</c>, <c>warning</c>, <c>bad</c> or <c>neutral</c>, which App.axaml's styles map to the palette (and its
/// light and dark variants).
/// </summary>
public static class Toned
{
    public static readonly AttachedProperty<Tone> ToneProperty =
        AvaloniaProperty.RegisterAttached<StyledElement, Tone>("Tone", typeof(Toned));

    private static readonly string[] Classes = ["neutral", "good", "warning", "bad"];

    static Toned() => ToneProperty.Changed.AddClassHandler<StyledElement>((element, _) => Apply(element));

    public static Tone GetTone(StyledElement element) => element.GetValue(ToneProperty);

    public static void SetTone(StyledElement element, Tone value) => element.SetValue(ToneProperty, value);

    private static void Apply(StyledElement element)
    {
        var wanted = Classes[(int)GetTone(element)];
        foreach (var name in Classes) element.Classes.Set(name, name == wanted);
    }
}

using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using GHelper.Linux.I18n;

namespace GHelper.Linux.UI;

/// <summary>
/// XAML label text: Text="{i18n:Label key}" shows Labels.Get(key) and follows
/// language changes. For fixed text only: a language change overwrites any value
/// the code sets on the same property. Targets are held weakly, so closed windows are freed.
/// </summary>
public sealed class LabelExtension(string key) : MarkupExtension
{
    private static readonly ConditionalWeakTable<AvaloniaObject, List<(AvaloniaProperty Property, string Key)>> Targets = new();

    static LabelExtension() => Labels.LanguageChanged += () => Dispatcher.UIThread.Post(Update);

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        if (serviceProvider.GetService(typeof(IProvideValueTarget)) is IProvideValueTarget
            { TargetObject: AvaloniaObject target, TargetProperty: AvaloniaProperty property })
            Targets.GetOrCreateValue(target).Add((property, key));
        return Labels.Get(key);
    }

    private static void Update()
    {
        foreach (var (target, labels) in Targets)
            foreach (var (property, key) in labels)
                target.SetValue(property, Labels.Get(key));
    }
}

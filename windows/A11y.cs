using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;

namespace Clothesline;

/// 共享的 WPF UI Automation 辅助方法和轻量自定义 Peer（不引入第三方包）。
internal static partial class A11y
{
    public static void SetName(DependencyObject element, string name)
        => AutomationProperties.SetName(element, name);

    public static void SetLabeledBy(DependencyObject element, UIElement label)
        => AutomationProperties.SetLabeledBy(element, label);

    public static void SetHeadingLevel(DependencyObject element, AutomationHeadingLevel level)
        => AutomationProperties.SetHeadingLevel(element, level);

    public static void SetLiveSetting(DependencyObject element, AutomationLiveSetting setting)
        => AutomationProperties.SetLiveSetting(element, setting);

    public static void RaiseLiveRegionChanged(UIElement element)
    {
        var peer = UIElementAutomationPeer.FromElement(element)
            ?? UIElementAutomationPeer.CreatePeerForElement(element);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    public static string SourceLabel(LibrarySource source) => source switch
    {
        LibrarySource.Capture => "截图",
        LibrarySource.Screenshot => "截图",
        LibrarySource.Clipboard => "剪贴板",
        LibrarySource.Drop => "拖入",
        LibrarySource.File => "文件",
        _ => "",
    };

    public static string FormatGalleryCardName(LibraryItem item, bool? favoriteOverride = null)
    {
        var time = item.Taken.ToString("HH:mm", CultureInfo.InvariantCulture);
        var source = SourceLabel(item.Source);
        var name = string.IsNullOrEmpty(source) ? time : $"{time}，{source}";
        return (favoriteOverride ?? item.Favorite) ? name + "，已收藏" : name;
    }

    public static string FormatPeggedCardName(string path, bool favorite)
    {
        var time = ExtractTimeLabel(path);
        var name = string.IsNullOrEmpty(time) ? "截图" : $"截图，{time}";
        return favorite ? name + "，已收藏" : name;
    }

    private static string ExtractTimeLabel(string path)
    {
        var match = FileTimestampRegex().Match(path);
        if (match.Success && DateTime.TryParseExact(
            match.Groups[1].Value + match.Groups[2].Value,
            "yyyyMMddHHmmss",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var taken))
        {
            return taken.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
        try
        {
            if (File.Exists(path))
                return File.GetLastWriteTime(path).ToString("HH:mm", CultureInfo.InvariantCulture);
        }
        catch
        {
            // 忽略文件系统访问异常，退回到通用名称。
        }
        return "";
    }

    [GeneratedRegex(@"_(\d{8})_(\d{6})(?:_\d+)?\.png$", RegexOptions.IgnoreCase)]
    private static partial Regex FileTimestampRegex();
}

/// 从 UIA 控件树与内容树中隐藏纯装饰性元素（阴影、描边、徽章、夹子等）。
internal sealed class DecorativePeer(FrameworkElement owner) : FrameworkElementAutomationPeer(owner)
{
    protected override bool IsControlElementCore() => false;
    protected override bool IsContentElementCore() => false;
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;
    protected override List<AutomationPeer> GetChildrenCore() => new();
}

/// 暴露 Button/Invoke 语义的轻量自定义 Peer。
internal sealed class ActionPeer(
    FrameworkElement owner,
    Action invoke,
    Func<string>? getName = null,
    AutomationControlType controlType = AutomationControlType.Button)
    : FrameworkElementAutomationPeer(owner), IInvokeProvider
{
    protected override AutomationControlType GetAutomationControlTypeCore() => controlType;
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;

    protected override string GetNameCore()
    {
        var name = getName?.Invoke();
        return !string.IsNullOrEmpty(name) ? name : base.GetNameCore();
    }

    public override object? GetPattern(PatternInterface patternInterface)
        => patternInterface == PatternInterface.Invoke ? this : base.GetPattern(patternInterface);

    void IInvokeProvider.Invoke() => invoke();
}

/// 暴露 Button/Toggle 语义的轻量自定义 Peer（如收藏星标）。
internal sealed class TogglePeer(
    FrameworkElement owner,
    Func<bool> isOn,
    Action toggle,
    Func<string>? getName = null)
    : FrameworkElementAutomationPeer(owner), IToggleProvider
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;

    protected override string GetNameCore()
    {
        var name = getName?.Invoke();
        return !string.IsNullOrEmpty(name) ? name : base.GetNameCore();
    }

    public override object? GetPattern(PatternInterface patternInterface)
        => patternInterface == PatternInterface.Toggle ? this : base.GetPattern(patternInterface);

    ToggleState IToggleProvider.ToggleState => isOn() ? ToggleState.On : ToggleState.Off;

    void IToggleProvider.Toggle() => toggle();

    public void NotifyToggleStateChanged(bool oldValue, bool newValue)
    {
        if (oldValue == newValue) return;
        RaisePropertyChangedEvent(
            TogglePatternIdentifiers.ToggleStateProperty,
            oldValue ? ToggleState.On : ToggleState.Off,
            newValue ? ToggleState.On : ToggleState.Off);
    }
}

/// 暴露 SelectionItem + Invoke 语义的轻量自定义 Peer（导航项、筛选行、图库卡片）。
internal sealed class SelectableItemPeer(
    FrameworkElement owner,
    Func<bool> isSelected,
    Action select,
    Func<string>? getName = null,
    AutomationControlType controlType = AutomationControlType.ListItem)
    : FrameworkElementAutomationPeer(owner), ISelectionItemProvider, IInvokeProvider
{
    protected override AutomationControlType GetAutomationControlTypeCore() => controlType;
    protected override bool IsControlElementCore() => true;
    protected override bool IsContentElementCore() => true;

    protected override string GetNameCore()
    {
        var name = getName?.Invoke();
        return !string.IsNullOrEmpty(name) ? name : base.GetNameCore();
    }

    public override object? GetPattern(PatternInterface patternInterface)
        => patternInterface is PatternInterface.SelectionItem or PatternInterface.Invoke
            ? this
            : base.GetPattern(patternInterface);

    bool ISelectionItemProvider.IsSelected => isSelected();
    IRawElementProviderSimple? ISelectionItemProvider.SelectionContainer => null;
    void ISelectionItemProvider.Select() => select();
    void ISelectionItemProvider.AddToSelection() => select();
    void ISelectionItemProvider.RemoveFromSelection() { }
    void IInvokeProvider.Invoke() => select();

    public void NotifySelectedChanged(bool oldValue, bool newValue)
    {
        if (oldValue == newValue) return;
        RaisePropertyChangedEvent(SelectionItemPatternIdentifiers.IsSelectedProperty, oldValue, newValue);
        if (newValue) RaiseAutomationEvent(AutomationEvents.SelectionItemPatternOnElementSelected);
    }
}

/// 仅用于装饰的 Border（不进入 UIA 控件树）。
internal sealed class DecorativeBorder : Border
{
    protected override AutomationPeer OnCreateAutomationPeer() => new DecorativePeer(this);
}

/// 可附着自定义 AutomationPeer 的 Border（保持原生 Border 的视觉与命中行为）。
internal sealed class A11yBorder(Func<FrameworkElement, AutomationPeer> peerFactory) : Border
{
    protected override AutomationPeer OnCreateAutomationPeer() => peerFactory(this);
}

/// 可附着自定义 AutomationPeer 的 Grid（保持原生 Grid 的视觉与命中行为）。
internal sealed class A11yGrid(Func<FrameworkElement, AutomationPeer> peerFactory) : Grid
{
    protected override AutomationPeer OnCreateAutomationPeer() => peerFactory(this);
}

/// 可附着自定义 AutomationPeer 的 TextBlock（用于链接式操作文本）。
internal sealed class A11yTextBlock(Func<FrameworkElement, AutomationPeer> peerFactory) : TextBlock
{
    protected override AutomationPeer OnCreateAutomationPeer() => peerFactory(this);
}

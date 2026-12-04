using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Bastion.Shell;

/// <summary>
/// V13-SECTION-HEADER: the fixed heading of a sidebar section (Application, Credentials), drawn above the section's
/// TreeView instead of as its first row, so scrolling the rows never scrolls the heading away (as on the Mac, where
/// the header sits outside the section's scroll area). A click, Enter or Space folds or opens the section; Left and
/// Right close and open it. To UI Automation it stays a TreeItem with ExpandCollapse and Invoke, as the old heading row
/// was, so tests and screen readers find it by the same name.
/// </summary>
public sealed partial class SectionHeader : Grid
{
    private readonly FontIcon _chevron;
    private readonly TextBlock _title;
    private bool _expanded = true;

    /// <summary>The user folded (false) or opened (true) the section.</summary>
    public event Action<bool>? Toggled;

    /// <summary>Down on the heading: move to the section's first row; returns true when focus moved.</summary>
    public Func<bool>? FocusFirstRow { get; set; }

    public SectionHeader()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent); // hit-testable
        ColumnSpacing = Ui.Double("Space8");
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _chevron = new FontIcon { FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["SymbolFontFamily"], FontSize = 10, VerticalAlignment = VerticalAlignment.Center };
        _title = new TextBlock { Style = Ui.Style("SectionHeaderTextStyle"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetHeadingLevel(_title, AutomationHeadingLevel.Level2);
        AutomationProperties.SetAccessibilityView(_chevron, AccessibilityView.Raw);
        AutomationProperties.SetAccessibilityView(_title, AccessibilityView.Raw);
        SetColumn(_title, 1);
        Children.Add(_chevron);
        Children.Add(_title);
        Tapped += (_, e) => { if (!IsOnAction(e.OriginalSource as DependencyObject)) { e.Handled = true; Toggle(); } };
        KeyDown += OnKeyDown;
        UpdateChevron();
    }

    /// <summary>The section's name (heading text and UIA name).</summary>
    public string Title
    {
        get => _title.Text;
        set { _title.Text = value; AutomationProperties.SetName(this, value); }
    }

    /// <summary>An action at the end of the heading (the Credentials "+"); null for none.</summary>
    public FrameworkElement? Action
    {
        get => Children.Count > 2 ? Children[2] as FrameworkElement : null;
        set
        {
            // The same element already in place: leave it, so its focus and open flyout survive a refresh (Show).
            if (ReferenceEquals(Action, value)) return;
            if (Children.Count > 2) Children.RemoveAt(2);
            if (value is null) return;
            SetColumn(value, 2);
            Children.Add(value);
        }
    }

    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            _expanded = value;
            UpdateChevron();
            if (FrameworkElementAutomationPeer.FromElement(this) is HeaderPeer peer)
                peer.RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty,
                    value ? ExpandCollapseState.Collapsed : ExpandCollapseState.Expanded, peer.ExpandCollapseState);
        }
    }

    /// <summary>Fold or open, as the user did: updates the chevron and raises <see cref="Toggled"/>.</summary>
    public void Toggle() => SetExpanded(!_expanded);

    internal void SetExpanded(bool open)
    {
        if (open == _expanded) return;
        IsExpanded = open;
        Toggled?.Invoke(open);
    }

    private void UpdateChevron() => _chevron.Glyph = _expanded ? "" : ""; // ChevronDown / ChevronRight

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Keys on the action ("+") are the button's: Left/Right there must not fold the section.
        if (IsOnAction(e.OriginalSource as DependencyObject)) return;
        switch (e.Key)
        {
            case VirtualKey.Enter or VirtualKey.Space: Toggle(); e.Handled = true; break;
            case VirtualKey.Left when _expanded: SetExpanded(false); e.Handled = true; break;
            case VirtualKey.Right when !_expanded: SetExpanded(true); e.Handled = true; break;
            case VirtualKey.Down when _expanded && FocusFirstRow?.Invoke() == true: e.Handled = true; break;
        }
    }

    // A tap on the action button acts on the button, not on the fold.
    private bool IsOnAction(DependencyObject? d)
    {
        for (; d is not null && !ReferenceEquals(d, this); d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d))
            if (ReferenceEquals(d, Action)) return true;
        return false;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new HeaderPeer(this);

    private sealed partial class HeaderPeer(SectionHeader owner) : FrameworkElementAutomationPeer(owner), IExpandCollapseProvider, IInvokeProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TreeItem;
        protected override string GetClassNameCore() => "SectionHeader";
        protected override string GetNameCore() => owner.Title;
        protected override AutomationHeadingLevel GetHeadingLevelCore() => AutomationHeadingLevel.Level2;
        protected override object? GetPatternCore(PatternInterface pattern) =>
            pattern is PatternInterface.ExpandCollapse or PatternInterface.Invoke ? this : base.GetPatternCore(pattern);
        public ExpandCollapseState ExpandCollapseState => owner._expanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
        public void Expand() => owner.SetExpanded(true);
        public void Collapse() => owner.SetExpanded(false);
        public void Invoke() => owner.Toggle();
    }
}

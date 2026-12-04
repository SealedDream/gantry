using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

/// <summary>
/// A card's layout grid that UI Automation can see. A Border or a plain Grid has no automation peer, so a manager sheet
/// (PageCard) was invisible to UIA: the layout test could not measure it against the caption buttons
/// (V13-SHEET-INSET follow-up). This one is a Group element with the card's automation id.
/// </summary>
public sealed partial class CardGroup : Grid
{
    protected override AutomationPeer OnCreateAutomationPeer() => new CardGroupPeer(this);

    private sealed partial class CardGroupPeer(CardGroup owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        protected override string GetClassNameCore() => nameof(CardGroup);

        protected override bool IsControlElementCore() => true;

        protected override string GetNameCore() =>
            AutomationProperties.GetName(Owner) is { Length: > 0 } name ? name : "Card";
    }
}

using System.Windows.Controls;

namespace Vantage.App.Settings;

public partial class UpdatesCard : UserControl
{
    public UpdatesCard() => InitializeComponent();

    /// <summary>Open or fold the card; folded by default.</summary>
    public bool IsExpanded
    {
        get => Expander.IsExpanded;
        set => Expander.IsExpanded = value;
    }
}

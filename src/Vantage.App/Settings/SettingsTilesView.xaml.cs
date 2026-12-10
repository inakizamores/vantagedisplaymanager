using System.Windows.Controls;

namespace Vantage.App.Settings;

public partial class SettingsTilesView : UserControl
{
    public SettingsTilesView() => InitializeComponent();

    public UpdatesCard UpdatesCard => Updates;
}

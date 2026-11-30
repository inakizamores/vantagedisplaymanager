using System.Windows;
using Vantage.Core.Models;
using Vantage.Core.Services;

namespace Vantage.App;

/// <summary>Picks which profiles go into the archive, and into which folder.</summary>
public partial class ArchiveWindow : Window
{
    public sealed class Row(VantageProfile profile, bool selected)
    {
        public VantageProfile Profile { get; } = profile;
        public string Name => Profile.Name;
        public bool Selected { get; set; } = selected;
    }

    private readonly List<Row> _rows;

    /// <param name="profiles">Every active profile.</param>
    /// <param name="preselected">The one profile to tick, or null to tick them all.</param>
    /// <param name="existingFolders">Offered in the dropdown, so adding to a folder needs no retyping.</param>
    public ArchiveWindow(IReadOnlyList<VantageProfile> profiles, Guid? preselected, IEnumerable<string> existingFolders)
    {
        InitializeComponent();

        _rows = profiles.Select(p => new Row(p, preselected is null || p.Id == preselected)).ToList();
        Rows.ItemsSource = _rows;
        FolderBox.ItemsSource = existingFolders.ToList();
        FolderBox.Text = ProfileArchive.SuggestFolderName(_rows.Where(r => r.Selected).Select(r => r.Profile));
    }

    public string FolderName { get; private set; } = "";

    public IReadOnlyList<VantageProfile> Selection { get; private set; } = [];

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        NativeChrome.Apply(this);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnArchive(object sender, RoutedEventArgs e)
    {
        if (ProfileArchive.NormalizeFolderName(FolderBox.Text) is not { } folder)
        {
            ShowError("Give the folder a name Windows can use.");
            return;
        }

        Selection = _rows.Where(r => r.Selected).Select(r => r.Profile).ToList();
        if (Selection.Count == 0)
        {
            ShowError("Pick at least one profile.");
            return;
        }

        FolderName = folder;
        DialogResult = true;
        Close();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}

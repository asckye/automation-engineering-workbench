using System.Windows.Controls;

namespace TiaOpenness.Gui.Views;

/// <summary>
/// Page 8, the component libraries (ADR 0057). The shell shows the empty state until the page view model lists packages and cards.
/// </summary>
public partial class LibrariesView : UserControl
{
    public LibrariesView() => InitializeComponent();
}

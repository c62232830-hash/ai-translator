using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Translator.App.Views;

public partial class AboutView : UserControl
{
    private UniformGrid? _techGrid;

    public AboutView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateColumns();
    }

    private void TechGrid_Loaded(object sender, RoutedEventArgs e)
    {
        _techGrid = sender as UniformGrid;
        UpdateColumns();
    }

    // Technology cards stretch to the page width: 3 columns on wide windows, 2 on medium, 1 on narrow.
    private void UpdateColumns()
    {
        if (_techGrid != null) _techGrid.Columns = ActualWidth < 640 ? 1 : ActualWidth < 980 ? 2 : 3;
    }
}
using System.Windows.Controls;
using Translator.App.ViewModels;

namespace Translator.App.Views;

public partial class HistoryView : UserControl
{
    public HistoryView()
    {
        InitializeComponent();
    }

    /// <summary>Infinite scroll: load the next page when the user gets close to the bottom.</summary>
    private void List_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (DataContext is not HistoryViewModel vm || e.OriginalSource is not ScrollViewer sv) return;
        if (sv.ScrollableHeight > 0 && sv.VerticalOffset >= sv.ScrollableHeight - 300)
            vm.LoadMoreCommand.Execute(null);
    }
}

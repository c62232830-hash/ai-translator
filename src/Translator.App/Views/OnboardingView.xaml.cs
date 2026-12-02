using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace Translator.App.Views;

public partial class OnboardingView : UserControl
{
    public OnboardingView()
    {
        InitializeComponent();
        // Replay the entrance animation each time the dialog is opened.
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) Card.RaiseEvent(new RoutedEventArgs(LoadedEvent));
        };
        DataContextChanged += (_, _) => UpdateGlyph();
        TagUpdated();
    }

    private void TagUpdated()
    {
        var dpd = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TagProperty, typeof(UserControl));
        dpd.AddValueChanged(this, (_, _) => UpdateGlyph());
    }

    private void UpdateGlyph()
    {
        bool ready = Equals(Tag, "ready");
        HeaderGlyph.Text = ready ? "" : "";
        HeaderGlyph.Foreground = ready ? (System.Windows.Media.Brush)FindResource("SuccessBrush") : (System.Windows.Media.Brush)FindResource("TextPrimaryBrush");
    }
}

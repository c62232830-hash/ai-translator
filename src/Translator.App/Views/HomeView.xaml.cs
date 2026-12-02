using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Translator.App.ViewModels;

namespace Translator.App.Views;

public partial class HomeView : UserControl
{
    private const double StackThreshold = 860;
    private HomeViewModel? _vm;

    public HomeView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Relayout();
        DataContextChanged += OnDataContextChanged;
        Unloaded += (_, _) => { if (_vm != null) _vm.Session.PropertyChanged -= OnSessionChanged; };
        Loaded += (_, _) => { if (_vm != null) { _vm.Session.PropertyChanged -= OnSessionChanged; _vm.Session.PropertyChanged += OnSessionChanged; } UpdateSpeech(); };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm != null) _vm.Session.PropertyChanged -= OnSessionChanged;
        _vm = DataContext as HomeViewModel;
        if (_vm != null) _vm.Session.PropertyChanged += OnSessionChanged;
        UpdateSpeech();
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SessionViewModel.IsSpeech) or nameof(SessionViewModel.State)) UpdateSpeech();
        if (e.PropertyName == nameof(SessionViewModel.LastTranslation))
        {
            // subtle highlight of the new text
            LastText.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(350)));
        }
    }

    private void UpdateSpeech()
    {
        if (_vm == null) return;
        bool running = _vm.Session.IsRunning;
        bool speech = _vm.Session.IsSpeech && running;
        SpeechDot.Fill = speech ? (Brush)FindResource("SuccessBrush") : running ? (Brush)FindResource("TextSecondaryBrush") : (Brush)FindResource("TextTertiaryBrush");
        SpeechText.Text = !running ? "выключено" : speech ? "речь" : "тишина";
    }

    private void Relayout()
    {
        bool stack = ActualWidth < StackThreshold;
        if (stack)
        {
            MainCol.Width = new GridLength(1, GridUnitType.Star);
            SideCol.Width = new GridLength(0);
            Grid.SetColumn(Side, 0);
            Grid.SetRow(Side, 1);
            Side.Margin = new Thickness(0, 16, 0, 0);
            Hero.Margin = new Thickness(0);
        }
        else
        {
            MainCol.Width = new GridLength(3, GridUnitType.Star);
            SideCol.Width = new GridLength(2, GridUnitType.Star);
            Grid.SetColumn(Side, 1);
            Grid.SetRow(Side, 0);
            Side.Margin = new Thickness(0);
            Hero.Margin = new Thickness(0, 0, 16, 0);
        }
    }

    private void Recognition_Click(object sender, MouseButtonEventArgs e) => _vm?.OpenModelsCommand.Execute(null);
    private void Translation_Click(object sender, MouseButtonEventArgs e) => _vm?.OpenTranslationSettingsCommand.Execute(null);
}

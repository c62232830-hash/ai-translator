using System.Windows;
using System.Windows.Controls;

namespace Translator.App.Controls;

/// <summary>Password-style input with a reveal toggle and a bindable Value (PasswordBox.Password is not bindable).</summary>
public partial class SecretBox : UserControl
{
    private bool _syncing;

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(string), typeof(SecretBox),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged));

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
        nameof(Placeholder), typeof(string), typeof(SecretBox), new PropertyMetadata("", (d, _) => ((SecretBox)d).UpdateHint()));

    public SecretBox()
    {
        InitializeComponent();
        UpdateHint();
    }

    public string Value { get => (string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string Placeholder { get => (string)GetValue(PlaceholderProperty); set => SetValue(PlaceholderProperty, value); }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var box = (SecretBox)d;
        if (box._syncing) return;
        box._syncing = true;
        var v = e.NewValue as string ?? "";
        if (box.Pwd.Password != v) box.Pwd.Password = v;
        if (box.Plain.Text != v) box.Plain.Text = v;
        box._syncing = false;
        box.UpdateHint();
    }

    private void Pwd_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _syncing = true;
        Value = Pwd.Password;
        Plain.Text = Pwd.Password;
        _syncing = false;
        UpdateHint();
    }

    private void Plain_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing) return;
        _syncing = true;
        Value = Plain.Text;
        Pwd.Password = Plain.Text;
        _syncing = false;
        UpdateHint();
    }

    private void Reveal_Changed(object sender, RoutedEventArgs e)
    {
        bool show = Reveal.IsChecked == true;
        Plain.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Pwd.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateHint()
    {
        if (Hint == null) return;
        Hint.Text = Placeholder;
        Hint.Visibility = string.IsNullOrEmpty(Value) ? Visibility.Visible : Visibility.Collapsed;
    }
}

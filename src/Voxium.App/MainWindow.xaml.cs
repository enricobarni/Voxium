using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Voxium.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm = new MainViewModel();
        SourceInitialized += (_, _) => { DarkTitleBar.Apply(this); _vm.Attach(this); };
        Closed += (_, _) => _vm.Dispose();
        Loaded += (_, _) => App.Log("window loaded");
        ContentRendered += (_, _) => App.Log("content rendered");
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageVoices == null) return; // disparado durante InitializeComponent
        PageVoices.Visibility = NavVoices.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSounds.Visibility = NavSounds.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageFx.Visibility = NavFx.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }
}

/// <summary>Cor do avatar da voz a partir de um matiz (identidade visual própria do Voxium).</summary>
public sealed class HueBrushConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        double h = value is double d ? d : 0;
        // HSL(h, 70%, 65%) -> RGB
        double s = 0.7, l = 0.65, q = l + s - l * s, pp = 2 * l - q;
        double Hue(double tt) { tt = (tt % 1 + 1) % 1; return tt < 1 / 6.0 ? pp + (q - pp) * 6 * tt : tt < 0.5 ? q : tt < 2 / 3.0 ? pp + (q - pp) * (2 / 3.0 - tt) * 6 : pp; }
        byte B(double x) => (byte)Math.Round(x * 255);
        var k = h / 360;
        var b = new SolidColorBrush(Color.FromRgb(B(Hue(k + 1 / 3.0)), B(Hue(k)), B(Hue(k - 1 / 3.0))));
        b.Freeze();
        return b;
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class InverseBoolVisConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is true ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

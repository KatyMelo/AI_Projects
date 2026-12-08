using System.Globalization;
using System.Windows;
using WalkUpReplica.Core;

namespace WalkUpReplica.Desktop;

public partial class LocalLimitsWindow : Window
{
    public LocalSampleLimits? Limits { get; private set; }

    public LocalLimitsWindow(LocalSampleLimits limits)
    {
        InitializeComponent();
        BatchInput.Text = limits.MaxBatchSize?.ToString(CultureInfo.CurrentCulture) ?? "";
        VolumeInput.Text = limits.MaxInjectionVolumeUl?.ToString(CultureInfo.CurrentCulture) ?? "";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        int? batch = null;
        decimal? volume = null;
        if (!string.IsNullOrWhiteSpace(BatchInput.Text))
        {
            if (!int.TryParse(BatchInput.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var value) || value <= 0)
            {
                MessageBox.Show(this, "最大样品数必须是大于 0 的整数。", "输入无效", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            batch = value;
        }
        if (!string.IsNullOrWhiteSpace(VolumeInput.Text))
        {
            if (!decimal.TryParse(VolumeInput.Text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.CurrentCulture, out var value) || value <= 0)
            {
                MessageBox.Show(this, "最大进样量必须是大于 0 的数字。", "输入无效", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            volume = value;
        }
        Limits = new LocalSampleLimits(batch, volume);
        DialogResult = true;
    }
}

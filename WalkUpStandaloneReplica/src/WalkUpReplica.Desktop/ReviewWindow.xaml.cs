using System.Windows;
using WalkUpReplica.Core;

namespace WalkUpReplica.Desktop;

public partial class ReviewWindow : Window
{
    public ReviewOutcome? Outcome { get; private set; }
    public string Reviewer => ReviewerInput.Text.Trim();
    public string Evidence => EvidenceInput.Text.Trim();

    public ReviewWindow(QueuedSample sample)
    {
        InitializeComponent();
        SampleText.Text = $"样品：{sample.Sample.Name}；位置：{sample.Sample.Location}；记录 ID：{sample.Id}";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (OutcomeInput.SelectedIndex is not (0 or 1) || string.IsNullOrWhiteSpace(Reviewer) || string.IsNullOrWhiteSpace(Evidence))
        {
            MessageBox.Show(this, "请选择核对结果，并填写核对人和核对依据。", "信息不完整",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show(this, "确认保存人工核对记录？保存后无法更改，不会自动重新提交。",
                "确认核对", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        Outcome = OutcomeInput.SelectedIndex == 0 ? ReviewOutcome.RecordFound : ReviewOutcome.RecordNotFound;
        DialogResult = true;
    }
}

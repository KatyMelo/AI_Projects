using System.Text;
using System.Windows;
using WalkUpReplica.Core;

namespace WalkUpReplica.Desktop;

public partial class CdsContractWindow : Window
{
    public CdsContractWindow(CdsContractReport report)
    {
        InitializeComponent();
        var text = new StringBuilder();
        text.AppendLine("选定程序集：");
        foreach (var assembly in report.Assemblies)
        {
            text.AppendLine($"{assembly.Name}  版本 {assembly.Version}");
            text.AppendLine($"  {assembly.Path}");
            text.AppendLine($"  SHA-256: {assembly.Sha256}");
        }
        text.AppendLine();
        text.AppendLine("4.3 静态调用的部分接口（未发现不代表该版本不支持）：");
        foreach (var finding in report.Findings)
        {
            text.AppendLine($"[{(finding.Matches.Count > 0 ? "匹配" : "未发现")}] {finding.Type}.{finding.Method}");
            text.AppendLine($"  预期：{finding.ExpectedSignature}");
            foreach (var match in finding.Matches) text.AppendLine($"  来源：{match}");
            foreach (var other in finding.OtherSignatures) text.AppendLine($"  其他签名：{other}");
        }
        text.AppendLine();
        text.AppendLine("匹配不检查程序集授权、依赖、接口语义、运行时、认证、仪器行为或版本兼容。");
        ReportText.Text = text.ToString();
    }
}

using System.IO;
using System.Windows;
using System.Windows.Media;
using DrainagePipeRouting.Core.Validation;

namespace DrainagePipeRouting.Wpf;

public sealed class ValidationIssueVm
{
    public string Badge { get; init; } = string.Empty;
    public Brush BadgeBrush { get; init; } = Brushes.Gray;
    public string Category { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

public partial class ValidationDialog : Window
{
    public bool Accepted { get; private set; }

    public ValidationDialog(string filePath, ValidationReport report)
    {
        InitializeComponent();
        string name = Path.GetFileName(filePath);
        if (!report.HasIssues)
        {
            SummaryText.Text = $"{name} · 校验通过：未发现不符合约定的项";
            HintText.Text = "图纸符合当前全部约定规则，可直接加入图纸列表并加载。";
            IssueList.Items.Add(new ValidationIssueVm
            {
                Badge = "通过",
                BadgeBrush = new SolidColorBrush(Color.FromRgb(0x05, 0x96, 0x69)),
                Category = "校验",
                Message = "场景结构、标注约定、几何约定、参考管线硬约束均未发现不符合项。",
            });
        }
        else
        {
            SummaryText.Text = $"{name} · 发现不符合约定的地方：错误 {report.ErrorCount} 项，警告/不符合 {report.WarningCount} 项";
            HintText.Text = "错误（红）表示场景结构缺失，算法无法正常运行；不符合/警告（橙）表示标注或参考管线不满足约定，请回 CAD 修改后重新上传。";
            foreach (var issue in report.Issues)
            {
                if (issue.Severity == IssueSeverity.Info) continue;
                IssueList.Items.Add(new ValidationIssueVm
                {
                    Badge = issue.Severity == IssueSeverity.Error ? "错误" : "不符合",
                    BadgeBrush = issue.Severity == IssueSeverity.Error
                        ? new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26))
                        : new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x06)),
                    Category = issue.Category,
                    Message = issue.Message,
                });
            }
            AddBtn.Content = report.ErrorCount > 0 ? "仍要加入并加载" : "加入图纸列表并加载";
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        Accepted = true;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Accepted = false;
        DialogResult = false;
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace PC_Backup2;

public enum DiffSide
{
    Current,
    Backup
}

/// <summary>
/// 두 문자열(현재/백업) 중 한쪽을 보여주되 실제로 다른 글자만 배경색으로 강조하는 TextBlock.
/// Side=Current 이면 "현재에만 있는" 글자를, Backup 이면 "백업에만 있는" 글자를 강조한다.
/// </summary>
public class DiffTextBlock : TextBlock
{
    public static readonly DependencyProperty CurrentTextProperty = DependencyProperty.Register(
        nameof(CurrentText), typeof(string), typeof(DiffTextBlock), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty BackupTextProperty = DependencyProperty.Register(
        nameof(BackupText), typeof(string), typeof(DiffTextBlock), new PropertyMetadata(string.Empty, OnChanged));

    public static readonly DependencyProperty SideProperty = DependencyProperty.Register(
        nameof(Side), typeof(DiffSide), typeof(DiffTextBlock), new PropertyMetadata(DiffSide.Current, OnChanged));

    public string CurrentText { get => (string)GetValue(CurrentTextProperty); set => SetValue(CurrentTextProperty, value); }
    public string BackupText { get => (string)GetValue(BackupTextProperty); set => SetValue(BackupTextProperty, value); }
    public DiffSide Side { get => (DiffSide)GetValue(SideProperty); set => SetValue(SideProperty, value); }

    public DiffTextBlock()
    {
        Loaded += (_, _) => Rebuild();
    }

    private static void OnChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) => ((DiffTextBlock)sender).Rebuild();

    // [Claude - 2026.12.17] 글자 단위 차이를 Run 으로 만들어 강조
    private void Rebuild()
    {
        Inlines.Clear();
        var highlightKey = Side == DiffSide.Current ? "DiffRemInline" : "DiffAddInline";
        var highlight = TryFindResource(highlightKey) as Brush;
        foreach (var segment in TextDiff.Compute(CurrentText, BackupText))
        {
            var own = segment.Kind == TextDiff.SegmentKind.Equal
                || (Side == DiffSide.Current && segment.Kind == TextDiff.SegmentKind.RemovedFromLeft)
                || (Side == DiffSide.Backup && segment.Kind == TextDiff.SegmentKind.AddedInRight);
            if (!own) continue;
            var run = new Run(segment.Text);
            if (segment.Kind != TextDiff.SegmentKind.Equal && highlight is not null)
            {
                run.Background = highlight;
                run.FontWeight = FontWeights.SemiBold;
            }
            Inlines.Add(run);
        }
        if (Inlines.Count == 0) Inlines.Add(new Run(string.Empty));
    }
}

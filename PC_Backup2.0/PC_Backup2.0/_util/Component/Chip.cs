using System.Windows;
using System.Windows.Controls;

namespace PC_Backup2;

public enum ChipKind
{
    Neutral,
    Success,
    Warning,
    Danger,
    Info,
    Primary
}

/// <summary>상태·종류를 알약 모양으로 보여주는 작은 라벨. 색상은 Styles.xaml 의 Kind 트리거가 정한다.</summary>
public class Chip : ContentControl
{
    public static readonly DependencyProperty KindProperty =
        DependencyProperty.Register(nameof(Kind), typeof(ChipKind), typeof(Chip), new PropertyMetadata(ChipKind.Neutral));

    public ChipKind Kind
    {
        get => (ChipKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    static Chip()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(Chip), new FrameworkPropertyMetadata(typeof(Chip)));
    }
}

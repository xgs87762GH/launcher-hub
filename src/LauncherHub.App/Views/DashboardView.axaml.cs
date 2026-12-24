using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace LauncherHub.App.Views;

public partial class DashboardView : UserControl
{
    private const double WideBreakpoint = 900;
    private const double MediumBreakpoint = 560;

    private int _metricColumns = 4;
    private bool _stacked;
    private bool _columnRetryPending;

    public DashboardView()
    {
        InitializeComponent();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty)
            ApplyLayout();
    }

    /// <summary>Metrics reflow 4 → 2 → 1 columns and the side panel stacks below 900px.</summary>
    private void ApplyLayout()
    {
        double width = Bounds.Width;
        if (width <= 0) return;

        int columns = width >= WideBreakpoint ? 4 : width >= MediumBreakpoint ? 2 : 1;
        if (columns != _metricColumns)
        {
            _metricColumns = columns;
            if (!ApplyMetricColumns(columns) && !_columnRetryPending)
            {
                _columnRetryPending = true;
                Dispatcher.UIThread.Post(() =>
                {
                    _columnRetryPending = false;
                    ApplyMetricColumns(_metricColumns);
                }, DispatcherPriority.Background);
            }
        }

        bool stacked = width < WideBreakpoint;
        if (stacked == _stacked) return;
        _stacked = stacked;
        if (stacked)
        {
            DashGrid.ColumnDefinitions = new ColumnDefinitions("*");
            Grid.SetColumn(AppsCard, 0);
            Grid.SetRow(AppsCard, 0);
            Grid.SetColumn(SidePanel, 0);
            Grid.SetRow(SidePanel, 1);
        }
        else
        {
            DashGrid.ColumnDefinitions = new ColumnDefinitions("1.5*,*");
            Grid.SetColumn(AppsCard, 0);
            Grid.SetRow(AppsCard, 0);
            Grid.SetColumn(SidePanel, 1);
            Grid.SetRow(SidePanel, 0);
        }
    }

    private bool ApplyMetricColumns(int columns)
    {
        UniformGrid? grid = MetricsList.GetVisualDescendants().OfType<UniformGrid>().FirstOrDefault();
        if (grid is null) return false;
        grid.Columns = columns;
        return true;
    }
}
